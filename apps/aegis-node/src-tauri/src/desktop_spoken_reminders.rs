// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

use crate::{native_notifications, node_commands::NodeRuntime};
use reqwest::Method;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    fs,
    io::Write,
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
    time::Duration,
};
use tauri::{AppHandle, Emitter, Manager};
use tokio::time::Instant;
use tokio_util::sync::CancellationToken;
use uuid::Uuid;

const OPPORTUNITY: &str = "/reminders/spoken-opportunity";
const CLAIM: &str = "/reminders/spoken-claim";
const REPORT: &str = "/reminders/spoken-report";
const TEST: &str = "/reminders/spoken-test";
const OPPORTUNITY_LIFETIME: Duration = Duration::from_secs(12);
const SAMPLE_LIFETIME: Duration = Duration::from_secs(9);
const RETRY_INTERVAL: Duration = Duration::from_millis(1_800);

pub(crate) fn credential_binding(credential: &str) -> [u8; 32] {
    Sha256::digest(credential.as_bytes()).into()
}

#[derive(Serialize)]
pub(crate) struct Preference {
    enabled: bool,
    configured: bool,
}

#[derive(Deserialize, Serialize)]
struct StoredPreference {
    enabled: bool,
}

fn load_preference(path: &Path) -> Option<bool> {
    match fs::read(path) {
        Ok(bytes) => Some(
            serde_json::from_slice::<StoredPreference>(&bytes)
                .is_ok_and(|preference| preference.enabled),
        ),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => None,
        Err(_) => Some(false),
    }
}

fn save_preference(path: &Path, enabled: bool) -> std::io::Result<()> {
    let directory = path.parent().ok_or(std::io::ErrorKind::NotFound)?;
    fs::create_dir_all(directory)?;
    let mut temporary = tempfile::NamedTempFile::new_in(directory)?;
    serde_json::to_writer(&mut temporary, &StoredPreference { enabled })?;
    temporary.flush()?;
    temporary.as_file().sync_all()?;
    temporary.persist(path).map_err(|error| error.error)?;
    Ok(())
}

struct Election {
    id: Uuid,
    binding: [u8; 32],
    cancel: CancellationToken,
}

#[derive(Default)]
struct State {
    preference: Option<bool>,
    active: Option<Election>,
}

pub(crate) struct DesktopSpokenReminders {
    path: Option<PathBuf>,
    state: Mutex<State>,
}

impl DesktopSpokenReminders {
    pub(crate) fn initialize(app: &AppHandle) -> Self {
        Self::new(
            app.path()
                .app_config_dir()
                .ok()
                .map(|path| path.join("spoken-reminders.json")),
        )
    }

    fn new(path: Option<PathBuf>) -> Self {
        Self {
            state: Mutex::new(State {
                preference: path.as_deref().and_then(load_preference),
                ..State::default()
            }),
            path,
        }
    }

    pub(crate) fn preference(&self, update: Option<bool>) -> Result<Preference, &'static str> {
        let mut state = self
            .state
            .lock()
            .map_err(|_| "spoken_reminders_unavailable")?;
        if let Some(enabled) = update.filter(|enabled| Some(*enabled) != state.preference) {
            let path = self.path.as_deref().ok_or("spoken_reminders_unavailable")?;
            save_preference(path, enabled).map_err(|_| "spoken_reminders_unavailable")?;
            state.preference = Some(enabled);
            if !enabled {
                if let Some(active) = state.active.take() {
                    active.cancel.cancel();
                }
            }
        }
        Ok(Preference {
            enabled: state.preference == Some(true),
            configured: state.preference.is_some(),
        })
    }

    #[cfg(target_os = "linux")]
    pub(crate) fn enabled(&self) -> bool {
        self.preference(None)
            .is_ok_and(|preference| preference.enabled)
    }

    fn start(&self, binding: [u8; 32], shutdown: &CancellationToken) -> Option<Election> {
        let mut state = self.state.lock().ok()?;
        if state.preference != Some(true) || shutdown.is_cancelled() {
            return None;
        }
        if let Some(active) = &state.active {
            if active.binding == binding {
                return None;
            }
            active.cancel.cancel();
        }
        let id = Uuid::new_v4();
        let cancel = shutdown.child_token();
        state.active = Some(Election {
            id,
            binding,
            cancel: cancel.clone(),
        });
        Some(Election {
            id,
            binding,
            cancel,
        })
    }

    fn finish(&self, id: Uuid) {
        if let Ok(mut state) = self.state.lock() {
            if state.active.as_ref().is_some_and(|active| active.id == id) {
                state.active = None;
            }
        }
    }

    pub(crate) fn opportunity(
        self: &Arc<Self>,
        app: AppHandle,
        credential: &str,
        shutdown: &CancellationToken,
    ) {
        let Some(election) = self.start(credential_binding(credential), shutdown) else {
            return;
        };
        let deadline = Instant::now() + OPPORTUNITY_LIFETIME;
        let state = Arc::clone(self);
        tauri::async_runtime::spawn(async move {
            tokio::select! {
                biased;
                _ = election.cancel.cancelled() => {
                    crate::desktop_private_speech::cancel(election.id);
                }
                _ = election.run(&app, deadline) => {}
            }
            state.finish(election.id);
        });
    }
}

#[tauri::command]
pub fn node_spoken_reminders_preference(
    runtime: tauri::State<'_, NodeRuntime>,
    enabled: Option<bool>,
) -> Result<Preference, &'static str> {
    runtime.spoken_reminders.preference(enabled)
}

async fn report(runtime: &NodeRuntime, binding: [u8; 32], reason: &str, message_id: Option<Uuid>) {
    let _ = runtime
        .scoped_reminder_call(
            binding,
            Method::POST,
            REPORT,
            json!({"reason": reason, "messageId": message_id}),
        )
        .await;
}

#[derive(Serialize)]
pub struct SpokenTest {
    ok: bool,
    reason: Option<&'static str>,
}

/// "Testar agora": the same device checks as a real reminder, then a short test sentence through the normal playback.
#[tauri::command]
pub async fn node_spoken_reminders_test(
    app: AppHandle,
    runtime: tauri::State<'_, NodeRuntime>,
) -> Result<SpokenTest, &'static str> {
    let fail = |reason| Ok(SpokenTest { ok: false, reason: Some(reason) });
    if !runtime.spoken_reminders.enabled() {
        return fail("spoken_off");
    }
    let Some(binding) = runtime.voice_credential().await.map(|credential| credential_binding(&credential)) else {
        return fail("not_paired");
    };
    if let Err(reason) = native_notifications::desktop_reminder_check(&app, false).await {
        report(&runtime, binding, reason, None).await;
        return fail(reason);
    }
    let Ok(test) = runtime.scoped_reminder_call(binding, Method::POST, TEST, Value::Null).await else {
        return fail("server_unavailable");
    };
    if test["reason"].as_str() == Some("no_reference_phone") {
        return fail("no_reference_phone");
    }
    let Some(message_id) = test["messageId"].as_str().and_then(|id| Uuid::parse_str(id).ok()) else {
        return fail("server_unavailable");
    };
    if crate::desktop_private_speech::play_reminder(app, Uuid::new_v4(), message_id, Uuid::new_v4(), false, binding)
        .await
        .is_err()
    {
        report(&runtime, binding, "playback_failed", Some(message_id)).await;
        return fail("playback_failed");
    }
    Ok(SpokenTest { ok: true, reason: None })
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Opportunity {
    requires_private_audio: bool,
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
struct SpokenReminder {
    reminder_id: Uuid,
    revision: u32,
    generation: u32,
    conversation_id: Uuid,
    message_id: Uuid,
    requires_private_audio: bool,
}

impl SpokenReminder {
    fn valid(&self) -> bool {
        !self.reminder_id.is_nil()
            && self.revision > 0
            && self.generation > 0
            && !self.conversation_id.is_nil()
            && !self.message_id.is_nil()
    }
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct SpokenEvent {
    #[serde(flatten)]
    notice: SpokenReminder,
    spoken_at: i64,
    focused_at_completion: bool,
}

impl Election {
    async fn run(&self, app: &AppHandle, deadline: Instant) {
        let Some(runtime) = app.try_state::<NodeRuntime>() else {
            return;
        };
        let Ok(Some(notice)) = tokio::time::timeout_at(deadline, self.claim(app, &runtime)).await
        else {
            return;
        };
        if crate::desktop_private_speech::play_reminder(
            app.clone(),
            Uuid::new_v4(),
            notice.message_id,
            self.id,
            notice.requires_private_audio,
            self.binding,
        )
        .await
        .is_err()
        {
            // The claim is released so it does not hold back the next attempt.
            report(&runtime, self.binding, "playback_failed", Some(notice.message_id)).await;
            return;
        }
        let spoken_at = chrono::Utc::now().timestamp_millis();
        let focused_at_completion = app.get_webview_window("main").is_some_and(|window| {
            window.is_visible().unwrap_or(false)
                && !window.is_minimized().unwrap_or(true)
                && window.is_focused().unwrap_or(false)
        });
        if runtime
            .voice_credential()
            .await
            .is_some_and(|credential| credential_binding(&credential) == self.binding)
            && !self.cancel.is_cancelled()
        {
            let _ = app.emit(
                "aegis-desktop-reminder-spoken",
                SpokenEvent {
                    notice,
                    spoken_at,
                    focused_at_completion,
                },
            );
        }
    }

    async fn claim(&self, app: &AppHandle, runtime: &NodeRuntime) -> Option<SpokenReminder> {
        let mut reported: Option<(bool, Instant)> = None;
        loop {
            let opportunity = runtime
                .scoped_reminder_call(self.binding, Method::GET, OPPORTUNITY, Value::Null)
                .await
                .ok()?;
            let Opportunity {
                requires_private_audio,
            } = serde_json::from_value(opportunity).ok()?;
            let (payload, sampled_at) = match reported {
                Some((private_only, at)) if private_only == requires_private_audio => {
                    if at.elapsed() >= SAMPLE_LIFETIME {
                        return None;
                    }
                    (json!({"useReportedActivity": true}), at)
                }
                _ => {
                    let readiness = match native_notifications::desktop_reminder_check(
                        app,
                        requires_private_audio,
                    )
                    .await
                    {
                        Ok(readiness) => readiness,
                        Err(reason) => {
                            report(runtime, self.binding, reason, None).await;
                            return None;
                        }
                    };
                    (serde_json::to_value(readiness).ok()?, Instant::now())
                }
            };
            let claim = runtime
                .scoped_reminder_call(self.binding, Method::POST, CLAIM, payload)
                .await
                .ok()?;
            if !claim.is_null() {
                let notice: SpokenReminder = serde_json::from_value(claim).ok()?;
                return notice.valid().then_some(notice);
            }
            if sampled_at.elapsed().saturating_add(RETRY_INTERVAL) >= SAMPLE_LIFETIME {
                return None;
            }
            reported = Some((requires_private_audio, sampled_at));
            tokio::time::sleep(RETRY_INTERVAL).await;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn opt_in_defaults_off_and_explicit_settings_survive_restart() {
        let temporary = tempfile::tempdir().unwrap();
        let path = temporary.path().join("config/spoken-reminders.json");
        let reminders = DesktopSpokenReminders::new(Some(path.clone()));
        let initial = reminders.preference(None).unwrap();
        assert!(!initial.enabled && !initial.configured);
        assert!(reminders.preference(Some(true)).unwrap().enabled);
        let restarted = DesktopSpokenReminders::new(Some(path.clone()));
        assert!(restarted.preference(None).unwrap().enabled);
        assert!(!restarted.preference(Some(false)).unwrap().enabled);
        let disabled = DesktopSpokenReminders::new(Some(path))
            .preference(None)
            .unwrap();
        assert!(!disabled.enabled && disabled.configured);
    }

    #[test]
    fn duplicate_opportunities_reuse_the_worker_and_rebinding_or_disabling_cancels_it() {
        let temporary = tempfile::tempdir().unwrap();
        let reminders = DesktopSpokenReminders::new(Some(temporary.path().join("reminders.json")));
        let shutdown = CancellationToken::new();
        let first = credential_binding("first-test-pairing");
        let replacement = credential_binding("replacement-test-pairing");
        assert!(reminders.start(first, &shutdown).is_none());
        reminders.preference(Some(true)).unwrap();
        let old = reminders.start(first, &shutdown).unwrap();
        assert!(reminders.start(first, &shutdown).is_none());
        let new = reminders.start(replacement, &shutdown).unwrap();
        assert!(old.cancel.is_cancelled());
        reminders.finish(old.id);
        assert!(reminders.start(replacement, &shutdown).is_none());
        reminders.preference(Some(false)).unwrap();
        assert!(new.cancel.is_cancelled());
        assert!(reminders.start(first, &shutdown).is_none());
    }
}
