// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

use crate::node_notification::{
    ConversationNotificationInput, NotificationCommand, NotificationInput, NotificationResult,
    NotificationStatus, ReminderNotificationInput, ReminderWithdrawInput,
};
use notify_rust::{Hint, Notification, NotificationHandle, NotificationResponse, Timeout};
use serde_json::json;
use std::{
    collections::HashMap,
    sync::{Arc, Mutex, OnceLock},
    time::Duration,
};
use tauri::{AppHandle, Emitter, Manager};
use tokio::sync::Semaphore;

const OPEN_ACTION: &str = "default";
const ACTION_TIMEOUT: Duration = Duration::from_secs(300);
// A reminder waits for an answer, not five minutes. This only frees the slot if the
// shell never reports the close (the server normally withdraws it long before).
const REMINDER_WAIT: Duration = Duration::from_secs(24 * 3600);
const SEND_FAILED: &str = "Não consegui enviar. Responda na tela Lembretes.";
// The same three answers as the Android and Windows notifications: (wire action, label).
const REMINDER_BUTTONS: [(&str, &str); 3] = [
    ("done", "Feito"),
    ("acknowledge", "Vi"),
    ("snooze", "Adiar 10 min"),
];
static VISIBLE: Semaphore = Semaphore::const_new(64);
static REMINDER_SLOTS: Semaphore = Semaphore::const_new(32);
static OPEN: Mutex<Option<String>> = Mutex::new(None);
static PRESENTED: OnceLock<Mutex<Presentations<Arc<NotificationHandle>>>> = OnceLock::new();

/// Reminder buttons need a notification server that reports the `actions` capability.
pub(crate) fn has_actions(capabilities: &[String]) -> bool {
    capabilities.iter().any(|name| name == "actions")
}

/// Asked at startup for the capability list; without a server or without actions the
/// reminder capabilities are not announced and Fedora behaves as before.
pub(crate) fn reminder_actions_supported() -> bool {
    let (send, receive) = std::sync::mpsc::channel();
    std::thread::spawn(move || {
        let _ = send.send(notify_rust::get_capabilities());
    });
    receive
        .recv_timeout(Duration::from_secs(2))
        .is_ok_and(|found| found.is_ok_and(|names| has_actions(&names)))
}

pub fn consume_open() -> Option<String> {
    OPEN.lock().ok()?.take()
}

struct Shown<H> {
    serial: u64,
    revision: u64,
    generation: u64,
    handle: H,
}

/// One notification per reminder, replaced on each return and closed on withdrawal.
pub(crate) struct Presentations<H> {
    shown: HashMap<uuid::Uuid, Shown<H>>,
    withdrawn: HashMap<uuid::Uuid, u64>,
    serial: u64,
}

impl<H> Presentations<H> {
    pub(crate) fn new() -> Self {
        Self {
            shown: HashMap::new(),
            withdrawn: HashMap::new(),
            serial: 0,
        }
    }
    /// `Err` for a copy that was withdrawn or is older than the one on screen.
    /// `Ok` hands back the copy to close before the new one appears.
    pub(crate) fn admit(
        &mut self,
        id: uuid::Uuid,
        revision: u64,
        generation: u64,
    ) -> Result<Option<H>, ()> {
        if self.withdrawn.get(&id).is_some_and(|g| *g >= generation) {
            return Err(());
        }
        if self
            .shown
            .get(&id)
            .is_some_and(|s| (s.generation, s.revision) > (generation, revision))
        {
            return Err(());
        }
        Ok(self.shown.remove(&id).map(|s| s.handle))
    }
    /// Called once the notification is on screen, when a withdrawal or a newer copy may have
    /// arrived meanwhile. `Err` hands the new copy back to be closed; `Ok` gives its serial and
    /// any copy it displaced (two concurrent returns) to close.
    pub(crate) fn record(
        &mut self,
        id: uuid::Uuid,
        revision: u64,
        generation: u64,
        handle: H,
    ) -> Result<(u64, Option<H>), H> {
        let newer = self
            .shown
            .get(&id)
            .is_some_and(|s| (s.generation, s.revision) > (generation, revision));
        if newer || self.withdrawn.get(&id).is_some_and(|g| *g >= generation) {
            return Err(handle);
        }
        self.serial += 1;
        let displaced = self.shown.insert(
            id,
            Shown {
                serial: self.serial,
                revision,
                generation,
                handle,
            },
        );
        Ok((self.serial, displaced.map(|s| s.handle)))
    }
    /// Only the copy that was answered or closed leaves; a newer one stays.
    pub(crate) fn release(&mut self, id: uuid::Uuid, serial: u64) {
        if self.shown.get(&id).is_some_and(|s| s.serial == serial) {
            self.shown.remove(&id);
        }
    }
    pub(crate) fn withdraw(&mut self, id: uuid::Uuid, generation: u64) -> Option<H> {
        // shortcut: forgets the oldest marks after 256 reminders, when a late old copy could reappear.
        if self.withdrawn.len() >= 256 {
            self.withdrawn.clear();
        }
        let mark = self.withdrawn.entry(id).or_default();
        *mark = (*mark).max(generation);
        if self.shown.get(&id).is_some_and(|s| s.generation <= generation) {
            return self.shown.remove(&id).map(|s| s.handle);
        }
        None
    }
}

#[derive(Debug, PartialEq, Eq)]
pub(crate) enum Answer {
    Open,
    Send(&'static str),
    Ignore,
}

pub(crate) fn answer(response: &NotificationResponse) -> Answer {
    match response {
        NotificationResponse::Default => Answer::Open,
        NotificationResponse::Action(name) => REMINDER_BUTTONS
            .iter()
            .find(|(action, _)| action == name)
            .map_or(Answer::Ignore, |(action, _)| Answer::Send(action)),
        _ => Answer::Ignore,
    }
}

/// The call the Windows notification makes, with the snooze fixed at ten minutes.
pub(crate) fn action_request(
    id: uuid::Uuid,
    revision: u64,
    generation: u64,
    action: &str,
    action_id: uuid::Uuid,
) -> (String, serde_json::Value) {
    (
        format!("/reminders/{id}/actions"),
        json!({"actionId":action_id,"expectedRevision":revision,"generation":generation,"action":action,"snoozeMinutes":10}),
    )
}

fn presented() -> std::sync::MutexGuard<'static, Presentations<Arc<NotificationHandle>>> {
    PRESENTED
        .get_or_init(|| Mutex::new(Presentations::new()))
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

async fn show_reminder(app: &AppHandle, command: &NotificationCommand) -> NotificationResult {
    let Ok(input) = serde_json::from_value::<ReminderNotificationInput>(command.input.clone())
    else {
        return NotificationResult::new(NotificationStatus::Failed);
    };
    let Ok(permit) = REMINDER_SLOTS.try_acquire() else {
        return NotificationResult::new(NotificationStatus::Failed);
    };
    let (id, revision, generation) = (input.reminder_id, input.revision, input.generation);
    let replaced = presented().admit(id, revision, generation);
    match replaced {
        Err(()) => return NotificationResult::new(NotificationStatus::Expired),
        Ok(Some(old)) => old.close_async().await,
        Ok(None) => {}
    }
    let mut notification = Notification::new();
    notification
        .appname("Aegis")
        .summary(&input.title)
        .body(&plain_body(&input.body))
        .hint(Hint::DesktopEntry("Aegis".into()))
        .timeout(Timeout::Never)
        .action(OPEN_ACTION, "Abrir na Aegis");
    for (action, label) in REMINDER_BUTTONS {
        notification.action(action, label);
    }
    let Ok(handle) = notification.show_async().await else {
        return NotificationResult::new(NotificationStatus::Failed);
    };
    let handle = Arc::new(handle);
    let recorded = presented().record(id, revision, generation, handle.clone());
    let serial = match recorded {
        // Withdrawn or superseded while it was being shown.
        Err(stale) => {
            stale.close_async().await;
            return NotificationResult::new(NotificationStatus::Expired);
        }
        Ok((serial, displaced)) => {
            if let Some(old) = displaced {
                old.close_async().await;
            }
            serial
        }
    };
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        let _permit = permit;
        let mut response = None;
        let _ = tokio::time::timeout(
            REMINDER_WAIT,
            handle.wait_for_action_async(|found| response = Some(found.clone())),
        )
        .await;
        presented().release(id, serial);
        match response.as_ref().map(answer) {
            Some(Answer::Open) => open_reminder(&app, id),
            Some(Answer::Send(action)) => send_answer(&app, id, revision, generation, action).await,
            _ => {}
        }
    });
    NotificationResult::new(NotificationStatus::Success)
}

fn open_reminder(app: &AppHandle, id: uuid::Uuid) {
    if let Ok(mut pending) = OPEN.lock() {
        *pending = Some(id.to_string());
    }
    crate::native_notifications::open(app);
    let _ = app.emit("aegis-reminder-open", json!({"reminderId":id}));
}

async fn send_answer(
    app: &AppHandle,
    id: uuid::Uuid,
    revision: u64,
    generation: u64,
    action: &str,
) {
    let runtime = app.state::<crate::node_commands::NodeRuntime>();
    let (path, body) = action_request(id, revision, generation, action, uuid::Uuid::new_v4());
    let sent = match runtime.scope_id().await {
        Ok(Some(scope)) => runtime.domain_action_call(path, body, &scope).await,
        _ => Err((String::new(), true)),
    };
    // A rejection by the server (already answered elsewhere) needs no notice; only a send that did not happen does.
    if matches!(sent, Err((_, true))) {
        let _ = Notification::new()
            .appname("Aegis")
            .summary("Aegis")
            .body(SEND_FAILED)
            .hint(Hint::DesktopEntry("Aegis".into()))
            .show_async()
            .await;
    }
}

async fn withdraw_reminder(command: &NotificationCommand) -> NotificationResult {
    let Ok(input) = serde_json::from_value::<ReminderWithdrawInput>(command.input.clone()) else {
        return NotificationResult::new(NotificationStatus::Failed);
    };
    let old = presented().withdraw(input.reminder_id, input.generation);
    if let Some(old) = old {
        old.close_async().await;
    }
    NotificationResult::new(NotificationStatus::Success)
}

pub async fn available() -> bool {
    matches!(
        tokio::time::timeout(
            Duration::from_secs(2),
            tokio::task::spawn_blocking(notify_rust::get_server_information),
        )
        .await,
        Ok(Ok(Ok(_)))
    )
}

pub async fn can_announce_reminder() -> bool {
    announcements_allowed() && audible_default_sink().await
}

pub(crate) async fn audible_default_sink() -> bool {
    audible_sink("@DEFAULT_AUDIO_SINK@").await
}

pub(crate) fn announcements_allowed() -> bool {
    use gtk::gio::{prelude::SettingsExt, Settings, SettingsBackend, SettingsSchemaSource};

    const BANNERS: &str = "show-banners";
    // The GNOME banner preference is not a reliable privacy signal in other shells.
    let desktop = std::env::var("XDG_CURRENT_DESKTOP").unwrap_or_default();
    if !desktop
        .split(':')
        .any(|name| name.eq_ignore_ascii_case("gnome"))
    {
        return false;
    }
    SettingsSchemaSource::default()
        .and_then(|source| source.lookup("org.gnome.desktop.notifications", true))
        .filter(|schema| schema.has_key(BANNERS))
        .is_some_and(|schema| {
            Settings::new_full(&schema, None::<&SettingsBackend>, None).boolean(BANNERS)
        })
}

async fn pipewire_read(command: &str, arguments: &[&str], maximum: usize) -> Option<Vec<u8>> {
    let mut query = tokio::process::Command::new(command);
    query.args(arguments).env("LC_ALL", "C").kill_on_drop(true);
    let output = tokio::time::timeout(Duration::from_secs(1), query.output())
        .await
        .ok()?
        .ok()?;
    (output.status.success() && output.stdout.len() <= maximum).then_some(output.stdout)
}

async fn audible_sink(id: &str) -> bool {
    pipewire_read("/usr/bin/wpctl", &["get-volume", id], 64)
        .await
        .is_some_and(|value| volume_is_audible(&value))
}

fn inspect_node_id(value: &str) -> Option<u32> {
    let (id, kind) = value
        .lines()
        .next()?
        .strip_prefix("id ")?
        .split_once(", type ")?;
    (kind == "PipeWire:Interface:Node")
        .then_some(id.parse().ok()?)
        .filter(|id| *id != 0)
}

fn pipewire_integer(value: &serde_json::Value) -> Option<u64> {
    value
        .as_u64()
        .or_else(|| value.as_str()?.parse().ok())
        .filter(|value| *value > 0)
}

fn private_bluetooth_sink_serial(graph: &serde_json::Value, sink_id: u32) -> Option<u64> {
    let objects = graph.as_array()?;
    let has_wireplumber = objects.iter().any(|item| {
        let daemon = &item["info"]["props"]["wireplumber.daemon"];
        item["type"].as_str() == Some("PipeWire:Interface:Client")
            && (daemon.as_bool() == Some(true) || daemon.as_str() == Some("true"))
    });
    if !has_wireplumber {
        return None;
    }
    let properties = |id: u64, interface: &str| {
        objects
            .iter()
            .find(|item| {
                item["id"].as_u64() == Some(id) && item["type"].as_str() == Some(interface)
            })
            .map(|item| &item["info"]["props"])
    };
    let node = properties(u64::from(sink_id), "PipeWire:Interface:Node")?;
    if node["media.class"].as_str() != Some("Audio/Sink") {
        return None;
    }
    let device = properties(
        pipewire_integer(&node["device.id"])?,
        "PipeWire:Interface:Device",
    )?;
    (device["device.api"].as_str() == Some("bluez5")
        && matches!(
            device["device.form-factor"].as_str(),
            Some("headphone" | "headset")
        ))
    .then(|| pipewire_integer(&node["object.serial"]))
    .flatten()
}

pub(crate) async fn private_sink_serial() -> Option<u64> {
    let sink = pipewire_read(
        "/usr/bin/wpctl",
        &["inspect", "@DEFAULT_AUDIO_SINK@"],
        32_768,
    )
    .await?;
    let sink_id = inspect_node_id(std::str::from_utf8(&sink).ok()?)?;
    let graph = pipewire_read("/usr/bin/pw-dump", &[], 1024 * 1024).await?;
    let serial = private_bluetooth_sink_serial(&serde_json::from_slice(&graph).ok()?, sink_id)?;
    // A wired default sink can change physical ports without changing its node.
    // Only a separate Bluetooth sink identified as headphones can be pinned.
    audible_sink(&sink_id.to_string()).await.then_some(serial)
}

fn volume_is_audible(output: &[u8]) -> bool {
    let Ok(output) = std::str::from_utf8(output) else {
        return false;
    };
    let mut words = output.split_ascii_whitespace();
    words.next() == Some("Volume:")
        && words
            .next()
            .and_then(|word| word.parse::<f32>().ok())
            .is_some_and(|level| level.is_finite() && level > 0.0)
        && words.next().is_none()
}

pub async fn show(app: &AppHandle, command: &NotificationCommand) -> NotificationResult {
    match command.capability.as_str() {
        "reminder.notify" => return show_reminder(app, command).await,
        "reminder.withdraw" => return withdraw_reminder(command).await,
        _ => {}
    }
    let (title, body, destination) = match command.capability.as_str() {
        "notification.show" => {
            let Ok(input) = serde_json::from_value::<NotificationInput>(command.input.clone())
            else {
                return NotificationResult::new(NotificationStatus::Failed);
            };
            (input.title, input.body, None)
        }
        "conversation.notify" => {
            let Ok(input) =
                serde_json::from_value::<ConversationNotificationInput>(command.input.clone())
            else {
                return NotificationResult::new(NotificationStatus::Failed);
            };
            let destination = input.destination();
            (input.title, input.body, Some(destination))
        }
        _ => return NotificationResult::new(NotificationStatus::Unsupported),
    };

    let Ok(permit) = VISIBLE.try_acquire() else {
        return NotificationResult::new(NotificationStatus::Failed);
    };
    let mut notification = Notification::new();
    notification
        .appname("Aegis")
        .summary(&title)
        .body(&plain_body(&body))
        .hint(Hint::DesktopEntry("Aegis".into()));
    if destination.is_some() {
        notification.action(OPEN_ACTION, "Abrir na Aegis");
    }

    let Ok(handle) = notification.show_async().await else {
        return NotificationResult::new(NotificationStatus::Failed);
    };
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        // Some shells close notifications when the originating bus connection drops.
        // Retain the connection until the user acts, the shell closes it or the wait expires.
        let _permit = permit;
        let _ = tokio::time::timeout(
            ACTION_TIMEOUT,
            handle.wait_for_action_async(|response| {
                if let (NotificationResponse::Default, Some(target)) = (response, destination) {
                    crate::native_notifications::activate_conversation(&app, target);
                }
            }),
        )
        .await;
    });
    NotificationResult::new(NotificationStatus::Success)
}

fn plain_body(body: &str) -> String {
    body.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn id() -> uuid::Uuid {
        uuid::Uuid::from_u128(7)
    }

    #[test]
    fn buttons_need_a_server_that_reports_actions() {
        let names = |list: &[&str]| list.iter().map(|n| n.to_string()).collect::<Vec<_>>();
        assert!(has_actions(&names(&["body", "actions", "persistence"])));
        assert!(!has_actions(&names(&["body", "persistence"])));
        assert!(!has_actions(&[]));
    }

    #[test]
    fn the_three_buttons_and_the_body_answer_like_windows() {
        use notify_rust::CloseReason;
        assert_eq!(answer(&NotificationResponse::Default), Answer::Open);
        for name in ["done", "acknowledge", "snooze"] {
            assert_eq!(
                answer(&NotificationResponse::Action(name.into())),
                Answer::Send(REMINDER_BUTTONS.iter().find(|b| b.0 == name).unwrap().0)
            );
        }
        assert_eq!(REMINDER_BUTTONS.map(|b| b.1), ["Feito", "Vi", "Adiar 10 min"]);
        assert_eq!(answer(&NotificationResponse::Action("cancel".into())), Answer::Ignore);
        assert_eq!(
            answer(&NotificationResponse::Closed(CloseReason::Dismissed)),
            Answer::Ignore
        );
    }

    #[test]
    fn the_answer_uses_the_windows_route_and_body() {
        let action_id = uuid::Uuid::from_u128(9);
        let (path, body) = action_request(id(), 3, 2, "snooze", action_id);
        assert_eq!(path, format!("/reminders/{}/actions", id()));
        assert_eq!(
            body,
            json!({"actionId":action_id,"expectedRevision":3,"generation":2,"action":"snooze","snoozeMinutes":10})
        );
    }

    #[test]
    fn a_return_replaces_the_copy_and_only_the_replaced_copy_leaves() {
        let mut shown = Presentations::new();
        assert_eq!(shown.admit(id(), 1, 1), Ok(None));
        let (first, _) = shown.record(id(), 1, 1, "first").unwrap();
        // The return is a new generation: the old copy is handed back to be closed.
        assert_eq!(shown.admit(id(), 1, 2), Ok(Some("first")));
        let (second, _) = shown.record(id(), 1, 2, "second").unwrap();
        // The closing of the old copy must not take the new one with it.
        shown.release(id(), first);
        assert_eq!(shown.withdraw(id(), 2), Some("second"));
        shown.release(id(), second);
    }

    #[test]
    fn withdrawal_closes_older_copies_and_blocks_late_ones() {
        let mut shown = Presentations::new();
        shown.record(id(), 1, 2, "on screen").unwrap();
        assert_eq!(shown.withdraw(id(), 1), None, "an older generation leaves the newer copy");
        assert_eq!(shown.withdraw(id(), 2), Some("on screen"));
        assert_eq!(shown.admit(id(), 1, 2), Err(()), "a late copy of a withdrawn generation");
        assert_eq!(shown.admit(id(), 1, 3), Ok(None), "a newer generation shows again");
    }


    #[test]
    fn a_withdrawal_that_arrives_while_showing_closes_the_fresh_copy() {
        let mut shown = Presentations::new();
        assert_eq!(shown.admit(id(), 1, 2), Ok(None));
        // The withdrawal finds nothing on screen yet.
        assert_eq!(shown.withdraw(id(), 2), None);
        assert_eq!(shown.record(id(), 1, 2, "late"), Err("late"));
        assert_eq!(shown.admit(id(), 1, 2), Err(()));
    }

    #[test]
    fn two_concurrent_returns_leave_one_copy() {
        let mut shown = Presentations::new();
        assert_eq!(shown.admit(id(), 1, 2), Ok(None));
        assert_eq!(shown.admit(id(), 1, 2), Ok(None));
        let (first, none) = shown.record(id(), 1, 2, "a").unwrap();
        assert_eq!(none, None);
        let (_, displaced) = shown.record(id(), 1, 2, "b").unwrap();
        assert_eq!(displaced, Some("a"), "the first copy must be closed, not leaked");
        shown.release(id(), first);
        assert_eq!(shown.withdraw(id(), 2), Some("b"));
        // An older copy finishing after a newer one is on screen is closed, not shown.
        shown.record(id(), 5, 3, "new").unwrap();
        assert_eq!(shown.record(id(), 4, 3, "old"), Err("old"));
    }

    #[test]
    fn an_older_revision_never_replaces_a_newer_one() {
        let mut shown = Presentations::new();
        shown.record(id(), 5, 2, "new").unwrap();
        assert_eq!(shown.admit(id(), 4, 2), Err(()));
        assert_eq!(shown.admit(id(), 5, 1), Err(()));
        assert_eq!(shown.admit(id(), 6, 2), Ok(Some("new")));
    }

    #[test]
    fn notifications_render_their_body_as_text() {
        assert_eq!(
            plain_body("A & B <a href='https://sample.test'>link</a>"),
            "A &amp; B &lt;a href='https://sample.test'&gt;link&lt;/a&gt;"
        );
    }

    #[test]
    fn unknown_muted_and_zero_volume_sinks_remain_silent() {
        assert!(volume_is_audible(b"Volume: 0.42\n"));
        for state in [
            "Volume: 0.42 [MUTED]",
            "Volume: 0.00",
            "Volume: inf",
            "Error",
        ] {
            assert!(!volume_is_audible(state.as_bytes()));
        }
    }

    #[test]
    fn only_device_typed_bluetooth_headphones_are_private() {
        let graph = |api, form, wireplumber| {
            serde_json::json!([
                {"id":33,"type":"PipeWire:Interface:Node","info":{"props":{
                    "device.id":31,"object.serial":19,"media.class":"Audio/Sink"}}},
                {"id":31,"type":"PipeWire:Interface:Device","info":{"props":{
                    "device.api":api,"device.form-factor":form,
                    "device.description":"Headphone\ndevice.form-factor = \"headphone\""}}},
                {"id":30,"type":"PipeWire:Interface:Client","info":{"props":{"wireplumber.daemon":wireplumber}}}
            ])
        };
        assert_eq!(
            inspect_node_id("id 33, type PipeWire:Interface:Node\n"),
            Some(33)
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("bluez5", "headphone", true), 33),
            Some(19)
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("bluez5", "headset", true), 33),
            Some(19)
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("bluez5", "speaker", true), 33),
            None
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("bluez5", "", true), 33),
            None
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("alsa", "headphone", true), 33),
            None
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("bluez5", "headphone", false), 33),
            None
        );
        assert_eq!(
            private_bluetooth_sink_serial(&graph("bluez5", "headphone", true), 31),
            None
        );
    }
}
