use crate::node_notification::{
    NotificationClock, NotificationCommand, NotificationExecutor, NotificationResult,
    NotificationSink, NotificationStatus,
};
use serde::{Deserialize, Serialize};
use tauri::{AppHandle, Manager};

#[derive(Deserialize, Serialize)]
pub struct SpokenReminderPreference {
    pub(crate) enabled: bool,
    pub(crate) configured: bool,
}

#[cfg(any(windows, target_os = "linux", target_os = "android"))]
#[tauri::command]
pub async fn node_spoken_reminders_preference(
    app: AppHandle,
    enabled: Option<bool>,
) -> Result<SpokenReminderPreference, &'static str> {
    #[cfg(target_os = "android")]
    {
        let payload = match enabled {
            Some(enabled) => serde_json::json!({ "enabled": enabled }).to_string(),
            None => "{}".into(),
        };
        let state = android_call(&app, "spokenReminderPreference", payload)
            .await
            .map_err(|_| "spoken_reminders_unavailable")?;
        serde_json::from_str(&state).map_err(|_| "spoken_reminders_unavailable")
    }
    #[cfg(any(windows, target_os = "linux"))]
    {
        app.state::<crate::node_commands::NodeRuntime>()
            .spoken_reminders
            .preference(enabled)
    }
}

#[tauri::command]
pub async fn node_reminder_activity() -> Option<u64> {
    #[cfg(any(windows, target_os = "linux"))]
    {
        crate::desktop_activity::idle_age_ms().await
    }
    #[cfg(not(any(windows, target_os = "linux")))]
    {
        None
    }
}

#[tauri::command]
pub async fn node_can_announce_reminder(app: AppHandle) -> bool {
    #[cfg(target_os = "android")]
    {
        crate::native_notifications::android_call(&app, "canAnnounceReminder", "{}".into())
            .await
            .is_ok_and(|value| value == "true")
    }
    #[cfg(any(windows, target_os = "linux"))]
    {
        desktop_reminder_readiness(&app, false).await.is_some()
    }
    #[cfg(not(any(windows, target_os = "linux", target_os = "android")))]
    {
        let _ = app;
        false
    }
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct ReminderReadiness {
    pub(crate) idle_milliseconds: u64,
    pub(crate) private_audio: bool,
    #[serde(default)]
    pub(crate) media_playing: bool,
    #[cfg(target_os = "linux")]
    #[serde(skip)]
    pub(crate) private_sink: Option<u64>,
}

pub(crate) const PRIVATE_RECENT_INPUT_MS: u64 = 15_000;
#[cfg(any(windows, target_os = "linux"))]
const REMINDER_ELECTION_SAMPLE_MS: u64 = 9_000;

#[tauri::command]
pub async fn node_reminder_readiness(
    app: AppHandle,
    private_only: Option<bool>,
) -> Option<ReminderReadiness> {
    let private_only = private_only.unwrap_or(false);
    #[cfg(target_os = "android")]
    {
        const MAX_RECENT_INPUT: u64 = 45_000;
        let result = android_call(&app, "reminderReadiness", "{}".into())
            .await
            .ok()?;
        let readiness = serde_json::from_str::<ReminderReadiness>(&result).ok()?;
        let maximum = if private_only {
            PRIVATE_RECENT_INPUT_MS
        } else {
            MAX_RECENT_INPUT
        };
        (readiness.idle_milliseconds <= maximum && (!private_only || readiness.private_audio))
            .then_some(readiness)
    }
    #[cfg(any(windows, target_os = "linux"))]
    {
        desktop_reminder_readiness(&app, private_only).await
    }
    #[cfg(not(any(windows, target_os = "linux", target_os = "android")))]
    {
        let _ = (app, private_only);
        None
    }
}

#[cfg(any(windows, target_os = "linux"))]
pub(crate) async fn desktop_reminder_readiness(
    app: &AppHandle,
    quiet_hours: bool,
) -> Option<ReminderReadiness> {
    let window = app.get_webview_window("main")?;
    if !window.is_visible().unwrap_or(false) || window.is_minimized().unwrap_or(true) {
        return None;
    }
    desktop_reminder_readiness_in_background(app, quiet_hours)
        .await
        .filter(|state| state.private_audio)
}

#[cfg(any(windows, target_os = "linux"))]
pub(crate) async fn desktop_reminder_readiness_in_background(
    app: &AppHandle,
    quiet_hours: bool,
) -> Option<ReminderReadiness> {
    #[cfg(target_os = "linux")]
    let _ = app;
    let idle_milliseconds = crate::desktop_activity::idle_age_ms().await?;
    let input_sampled_at = std::time::Instant::now();
    let maximum = if quiet_hours {
        PRIVATE_RECENT_INPUT_MS
    } else {
        crate::desktop_activity::RECENT_INPUT_MS
    };
    #[cfg(windows)]
    let private_route = {
        let app = app.clone();
        tauri::async_runtime::spawn_blocking(move || {
            crate::windows_notifications::reminder_output_requires_media(&app)
        })
        .await
        .ok()
        .flatten()
    };
    #[cfg(windows)]
    let requires_media = private_route == Some(true);
    #[cfg(target_os = "linux")]
    let requires_media = false;
    // A blocked or shared output still reports presence, so another device won't speak in its place.
    let media_playing = if requires_media
        || idle_milliseconds.saturating_add(REMINDER_ELECTION_SAMPLE_MS) > maximum
    {
        #[cfg(windows)]
        let playing = crate::windows_media::playing().await;
        #[cfg(target_os = "linux")]
        let playing = crate::linux_media::playing().await;
        playing
    } else {
        false
    };
    if idle_milliseconds > maximum && !media_playing {
        return None;
    }
    #[cfg(windows)]
    let mut sample = {
        let private_audio = if private_route.is_some() && (!requires_media || media_playing) {
            let (send_focus, receive_focus) = tokio::sync::oneshot::channel();
            let dispatched = app
                .run_on_main_thread(move || {
                    if !send_focus.is_closed() {
                        let _ = send_focus
                            .send(crate::windows_notifications::focus_allows_announcement());
                    }
                })
                .is_ok();
            dispatched
                && matches!(
                    tokio::time::timeout(std::time::Duration::from_secs(1), receive_focus).await,
                    Ok(Ok(true))
                )
        } else {
            false
        };
        ReminderReadiness {
            idle_milliseconds,
            private_audio,
            media_playing,
        }
    };
    #[cfg(target_os = "linux")]
    let mut sample = {
        let private_sink = if crate::linux_notifications::announcements_allowed() {
            crate::linux_notifications::private_sink_serial().await
        } else {
            None
        };
        ReminderReadiness {
            idle_milliseconds,
            private_audio: private_sink.is_some(),
            media_playing,
            private_sink,
        }
    };
    // Media, route and DND probes can take time. Preserve the original input instant across devices.
    sample.idle_milliseconds = idle_milliseconds
        .saturating_add(input_sampled_at.elapsed().as_millis() as u64)
        .min(crate::desktop_activity::MAX_REPORT_AGE_MS);
    (sample.idle_milliseconds <= maximum || sample.media_playing).then_some(sample)
}

#[tauri::command]
pub async fn node_play_private_reminder(
    app: AppHandle,
    turn_id: uuid::Uuid,
    assistant_message_id: uuid::Uuid,
    speech_request_id: uuid::Uuid,
) -> Result<bool, &'static str> {
    #[cfg(any(windows, target_os = "linux"))]
    {
        crate::desktop_private_speech::play(app, turn_id, assistant_message_id, speech_request_id)
            .await
            .map(|()| true)
    }
    #[cfg(not(any(windows, target_os = "linux")))]
    {
        let _ = (app, turn_id, assistant_message_id, speech_request_id);
        Err("unsupported")
    }
}

#[tauri::command]
pub fn node_cancel_private_reminder(speech_request_id: uuid::Uuid) -> bool {
    #[cfg(any(windows, target_os = "linux"))]
    {
        crate::desktop_private_speech::cancel(speech_request_id)
    }
    #[cfg(not(any(windows, target_os = "linux")))]
    {
        let _ = speech_request_id;
        false
    }
}

#[cfg(target_os = "android")]
pub struct AndroidBridge(pub tauri::plugin::PluginHandle<tauri::Wry>);
#[cfg(feature = "android-framework-fixture")]
pub fn fixture_panic_diagnostics() {
    std::panic::set_hook(Box::new(|panic| {
        let file = panic
            .location()
            .map(|location| location.file())
            .unwrap_or("");
        let phase = if file.ends_with("platform_impl/android/ndk_glue.rs") {
            "tao_activity_jni"
        } else if file.ends_with("node_commands.rs") {
            "runtime_state"
        } else if file.ends_with("native_notifications.rs") {
            "native_bridge"
        } else if file.contains("tauri-plugin-notification") {
            "notification_plugin_init"
        } else if file.contains("/wry-") {
            "wry_webview"
        } else {
            "tauri_runtime"
        };
        let message = panic
            .payload()
            .downcast_ref::<String>()
            .map(String::as_str)
            .or_else(|| panic.payload().downcast_ref::<&str>().copied())
            .unwrap_or("");
        let error_type = if message.contains("JavaException") {
            "JavaException"
        } else {
            "NativePanic"
        };
        // Test-only hook. Never emit the panic message, source location or stack.
        eprintln!("AegisNodeNativeTest phase={phase} errorType={error_type}");
    }));
}
#[cfg(target_os = "android")]
pub fn plugin() -> tauri::plugin::TauriPlugin<tauri::Wry> {
    tauri::plugin::Builder::new("node-notifications")
        .setup(|app, api| {
            let handle =
                api.register_android_plugin("com.aegis.node", "NodeNotificationsPlugin")?;
            app.manage(AndroidBridge(handle));
            Ok(())
        })
        .build()
}
struct NativeSink(AppHandle);
impl NotificationSink for NativeSink {
    fn connected(&self) {
        #[cfg(windows)]
        crate::windows_notifications::request_sync();
        #[cfg(target_os = "android")]
        {
            let handle = self.0.clone();
            tauri::async_runtime::spawn(async move {
                handle
                    .state::<crate::node_commands::NodeRuntime>()
                    .sync_push()
                    .await;
            });
        }
    }
    fn show<'a>(
        &'a self,
        command: &'a NotificationCommand,
    ) -> std::pin::Pin<Box<dyn std::future::Future<Output = NotificationResult> + Send + 'a>> {
        self.show_with_clock(
            command,
            NotificationClock::new(chrono::Utc::now().timestamp()),
        )
    }
    fn show_with_clock<'a>(
        &'a self,
        command: &'a NotificationCommand,
        clock: NotificationClock,
    ) -> std::pin::Pin<Box<dyn std::future::Future<Output = NotificationResult> + Send + 'a>> {
        Box::pin(async move {
            #[cfg(windows)]
            {
                let _ = clock;
                crate::windows_notifications::show(&self.0, command)
            }
            #[cfg(target_os = "linux")]
            {
                let _ = clock;
                crate::linux_notifications::show(&self.0, command).await
            }
            #[cfg(target_os = "android")]
            {
                use crate::node_notification::AndroidDiagnosticCode as Code;
                let command = command.clone();
                // Build at invocation, after the native queue, so waiting time
                // cannot extend the original command's validity.
                match android_call_build(&self.0, "showNodeNotificationLive", move || {
                    clock
                        .native_payload(&command)
                        .map_err(|_| Code::AndroidInvalidNotificationPayload)
                })
                .await
                {
                    Ok(output) => serde_json::from_str::<NotificationResult>(&output)
                        .unwrap_or_else(|_| {
                            NotificationResult::diagnostic(
                                NotificationStatus::Failed,
                                Code::AndroidPayloadParseFailed,
                            )
                        }),
                    Err(code) => NotificationResult::diagnostic(NotificationStatus::Failed, code),
                }
            }
            #[cfg(not(any(windows, target_os = "android", target_os = "linux")))]
            {
                let _ = (command, clock);
                NotificationResult::new(NotificationStatus::Unsupported)
            }
        })
    }
}
pub fn executor(app: &AppHandle) -> std::sync::Arc<NotificationExecutor> {
    std::sync::Arc::new(NotificationExecutor::new(NativeSink(app.clone())))
}
#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PrivatePushState {
    pub token: Option<String>,
    pub configured: bool,
    pub granted: bool,
}
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct NotificationSettings {
    pub granted: bool,
    pub push_configured: bool,
    pub autostart: bool,
    pub pending_actions: u32,
    pub failed_actions: u32,
    pub action_sync_state: String,
    pub action_diagnostics: Vec<serde_json::Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub action_diagnostics_available: Option<bool>,
}
// Private, fixed JNI calls only. The upstream plugin callback unwraps send() after a
// dropped receiver, so bounded/cancelable operations use this safe oneshot adapter.
#[cfg(target_os = "android")]
pub(crate) async fn android_call(
    app: &AppHandle,
    method: &'static str,
    payload: String,
) -> Result<String, crate::node_notification::AndroidDiagnosticCode> {
    android_call_build(app, method, move || Ok(payload)).await
}
#[cfg(target_os = "android")]
async fn android_call_build(
    app: &AppHandle,
    method: &'static str,
    build: impl FnOnce() -> Result<String, crate::node_notification::AndroidDiagnosticCode>
        + Send
        + 'static,
) -> Result<String, crate::node_notification::AndroidDiagnosticCode> {
    use crate::node_notification::AndroidDiagnosticCode as Code;
    let (tx, rx) = tokio::sync::oneshot::channel();
    let webview = app
        .get_webview_window("main")
        .ok_or(Code::AndroidJniUnavailable)?;
    webview
        .with_webview(move |native| {
            native.jni_handle().exec(move |env, activity, _| {
                if tx.is_closed() {
                    return;
                }
                let payload = match build() {
                    Ok(payload) => payload,
                    Err(code) => {
                        let _ = tx.send(Err(code));
                        return;
                    }
                };
                let result = (|| -> Result<String, jni::errors::Error> {
                    let text = env.new_string(payload)?;
                    let object = jni::objects::JObject::from(text);
                    let value = env
                        .call_method(
                            activity,
                            method,
                            "(Ljava/lang/String;)Ljava/lang/String;",
                            &[jni::objects::JValue::Object(&object)],
                        )?
                        .l()?;
                    let string = jni::objects::JString::from(value);
                    let output = env.get_string(&string)?.into();
                    Ok(output)
                })();
                if result.is_err() {
                    log_jni_failure(env);
                }
                let _ = tx.send(result.map_err(|_| Code::AndroidJniCallFailed));
            });
        })
        .map_err(|_| Code::AndroidJniUnavailable)?;
    tokio::time::timeout(std::time::Duration::from_secs(3), rx)
        .await
        .map_err(|_| Code::AndroidNativeTimeout)?
        .map_err(|_| Code::AndroidJniCallFailed)?
}
#[cfg(target_os = "android")]
fn log_jni_failure(env: &mut jni::JNIEnv<'_>) {
    let throwable = env.exception_occurred().ok();
    let _ = env.exception_clear();
    let error_type = throwable
        .and_then(|throwable| {
            let class = env
                .call_method(throwable, "getClass", "()Ljava/lang/Class;", &[])
                .ok()?
                .l()
                .ok()?;
            let name = env
                .call_method(class, "getSimpleName", "()Ljava/lang/String;", &[])
                .ok()?
                .l()
                .ok()?;
            let string = jni::objects::JString::from(name);
            let value: String = env.get_string(&string).ok()?.into();
            Some(value)
        })
        .filter(|name| {
            !name.is_empty()
                && name.len() <= 64
                && name.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'_')
        })
        .unwrap_or_else(|| "JniError".into());
    let _ = env.exception_clear();
    if let Ok(message) = env.new_string(format!("phase=jni_call errorType={error_type}")) {
        if let Ok(tag) = env.new_string("AegisNodeNotification") {
            let _ = env.call_static_method(
                "android/util/Log",
                "e",
                "(Ljava/lang/String;Ljava/lang/String;)I",
                &[(&tag).into(), (&message).into()],
            );
        }
    }
    let _ = env.exception_clear();
}
#[cfg(target_os = "android")]
pub async fn push_state(app: &AppHandle) -> Option<PrivatePushState> {
    serde_json::from_str(&android_call(app, "nodePushState", "{}".into()).await.ok()?).ok()
}
#[cfg(target_os = "android")]
pub async fn bind(app: &AppHandle, id: Option<&str>) -> bool {
    android_call(
        app,
        "bindNodePush",
        serde_json::json!({"nodeId":id,"origin":crate::config::configured_endpoint().ok().map(|e|e.base_url())}).to_string(),
    )
    .await
    .as_deref()
        == Ok("success")
}
#[tauri::command]
pub async fn node_notification_settings(app: AppHandle) -> NotificationSettings {
    #[cfg(target_os = "android")]
    {
        let state = push_state(&app).await.unwrap_or_default();
        let actions = android_call(&app, "nodeActionState", "{}".into())
            .await
            .ok();
        let actions = crate::node_notification::reminder_action_snapshot(actions.as_deref());
        NotificationSettings {
            granted: state.granted,
            push_configured: state.configured,
            autostart: false,
            pending_actions: actions.pending_actions,
            failed_actions: actions.failed_actions,
            action_sync_state: actions.action_sync_state,
            action_diagnostics: actions.action_diagnostics,
            action_diagnostics_available: Some(actions.available),
        }
    }
    #[cfg(windows)]
    {
        use tauri_plugin_autostart::ManagerExt;
        NotificationSettings {
            granted: crate::windows_notifications::granted(&app),
            push_configured: false,
            autostart: app.autolaunch().is_enabled().unwrap_or(false),
            pending_actions: crate::windows_notifications::pending(&app),
            failed_actions: 0,
            action_sync_state: "idle".into(),
            action_diagnostics: vec![],
            action_diagnostics_available: None,
        }
    }
    #[cfg(not(any(windows, target_os = "android")))]
    {
        let _ = app;
        NotificationSettings {
            granted: {
                #[cfg(target_os = "linux")]
                {
                    crate::linux_notifications::available().await
                }
                #[cfg(not(target_os = "linux"))]
                false
            },
            push_configured: false,
            autostart: false,
            pending_actions: 0,
            failed_actions: 0,
            action_sync_state: "idle".into(),
            action_diagnostics: vec![],
            action_diagnostics_available: None,
        }
    }
}
#[tauri::command]
pub async fn node_request_notification_permission(app: AppHandle) -> Result<(), String> {
    #[cfg(target_os = "android")]
    {
        let result: Result<serde_json::Value, _> = app
            .state::<AndroidBridge>()
            .0
            .run_mobile_plugin_async("requestPermissions", ())
            .await;
        result
            .map(|_| ())
            .map_err(|_| "Não foi possível solicitar permissão.".into())
    }
    #[cfg(not(target_os = "android"))]
    {
        let _ = app;
        Ok(())
    }
}
#[tauri::command]
pub fn node_set_autostart(app: AppHandle, enabled: bool) -> Result<(), String> {
    #[cfg(windows)]
    {
        use tauri_plugin_autostart::ManagerExt;
        let result = if enabled {
            app.autolaunch().enable()
        } else {
            app.autolaunch().disable()
        };
        result.map_err(|_| "Não foi possível configurar início automático.".into())
    }
    #[cfg(not(windows))]
    {
        let _ = (app, enabled);
        Err("Disponível somente no Windows.".into())
    }
}
#[cfg(any(windows, target_os = "linux"))]
pub fn open(app: &AppHandle) {
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.show();
        let _ = window.unminimize();
        let _ = window.set_focus();
    }
}
#[cfg(any(windows, target_os = "linux"))]
static CONVERSATION_OPEN: std::sync::Mutex<
    Option<crate::node_notification::ConversationNotificationDestination>,
> = std::sync::Mutex::new(None);

#[cfg(any(windows, target_os = "linux"))]
pub fn activate_conversation(
    app: &AppHandle,
    target: crate::node_notification::ConversationNotificationDestination,
) {
    use tauri::Emitter;
    if let Ok(mut pending) = CONVERSATION_OPEN.lock() {
        *pending = Some(target);
    }
    open(app);
    let _ = app.emit("aegis-conversation-open", target);
}

#[cfg(any(windows, target_os = "linux"))]
pub fn consume_conversation_open(
) -> Option<crate::node_notification::ConversationNotificationDestination> {
    CONVERSATION_OPEN.lock().ok()?.take()
}

#[cfg(windows)]
const TRAY_ID: &str = "aegis";

#[cfg(windows)]
pub fn set_voice_tooltip(app: &AppHandle, message: Option<&'static str>) {
    // Keep the audio worker independent of the desktop event loop.
    let handle = app.clone();
    let _ = app.run_on_main_thread(move || {
        if let Some(tray) = handle.tray_by_id(TRAY_ID) {
            let tooltip =
                message.map_or_else(|| "Aegis".to_owned(), |text| format!("Aegis · {text}"));
            let _ = tray.set_tooltip(Some(tooltip));
        }
    });
}

#[cfg(windows)]
pub fn tray(app: &AppHandle) -> tauri::Result<()> {
    use tauri::{
        menu::{Menu, MenuItem},
        tray::TrayIconBuilder,
    };
    let open = MenuItem::with_id(app, "open", "Abrir Aegis", true, None::<&str>)?;
    let exit = MenuItem::with_id(app, "exit", "Sair", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&open, &exit])?;
    let mut builder = TrayIconBuilder::with_id(TRAY_ID)
        .menu(&menu)
        .tooltip("Aegis")
        .on_menu_event(|app, event| match event.id.as_ref() {
            "open" => self::open(app),
            "exit" => {
                app.state::<crate::node_commands::NodeRuntime>().shutdown();
                app.exit(0);
            }
            _ => {}
        });
    if let Some(icon) = app.default_window_icon() {
        builder = builder.icon(icon.clone());
    }
    builder.build(app)?;
    Ok(())
}

#[tauri::command]
pub fn node_exit(app: AppHandle) {
    app.state::<crate::node_commands::NodeRuntime>().shutdown();
    app.exit(0);
}
