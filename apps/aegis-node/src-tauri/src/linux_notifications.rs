// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

use crate::node_notification::{
    ConversationNotificationInput, NotificationCommand, NotificationInput, NotificationResult,
    NotificationStatus,
};
use notify_rust::{Hint, Notification, NotificationResponse};
use std::time::Duration;
use tauri::AppHandle;
use tokio::sync::Semaphore;

const OPEN_ACTION: &str = "default";
const ACTION_TIMEOUT: Duration = Duration::from_secs(300);
static VISIBLE: Semaphore = Semaphore::const_new(64);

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
