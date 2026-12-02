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
    let banners_enabled = SettingsSchemaSource::default()
        .and_then(|source| source.lookup("org.gnome.desktop.notifications", true))
        .filter(|schema| schema.has_key(BANNERS))
        .is_some_and(|schema| {
            Settings::new_full(&schema, None::<&SettingsBackend>, None).boolean(BANNERS)
        });
    if !banners_enabled {
        return false;
    }

    let mut query = tokio::process::Command::new("/usr/bin/wpctl");
    query
        .args(["get-volume", "@DEFAULT_AUDIO_SINK@"])
        .env("LC_ALL", "C")
        .kill_on_drop(true);
    matches!(tokio::time::timeout(Duration::from_secs(1), query.output()).await,
        Ok(Ok(output)) if output.status.success() && volume_is_audible(&output.stdout))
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
}
