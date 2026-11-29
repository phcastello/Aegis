use crate::node_notification::{
    ConversationNotificationInput, NotificationCommand, NotificationInput, NotificationResult,
    NotificationStatus,
};
use notify_rust::{Hint, Notification, NotificationResponse};
use std::time::Duration;
use tauri::{AppHandle, Emitter};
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

pub async fn show(app: &AppHandle, command: &NotificationCommand) -> NotificationResult {
    let (title, body, conversation_id) = match command.capability.as_str() {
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
            (input.title, input.body, Some(input.conversation_id))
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
    if conversation_id.is_some() {
        notification.action(OPEN_ACTION, "Abrir conversa");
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
                if let (NotificationResponse::Default, Some(conversation_id)) =
                    (response, conversation_id)
                {
                    crate::native_notifications::open(&app);
                    let _ = app.emit(
                        "aegis-conversation-open",
                        serde_json::json!({ "conversationId": conversation_id }),
                    );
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
}
