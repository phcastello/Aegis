// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

use crate::node_identity::{HttpApi, Identity, IdentityStatus, NodeView, PairingCode};
use crate::node_vault::OsVault;
type NativeIdentity = Identity<OsVault, HttpApi>;
use crate::node_transport::{
    CredentialSource, NodeTransportManager, TransportConfig, TransportStatus,
};
use std::sync::Arc;
struct NativeSource(Arc<tokio::sync::Mutex<Result<NativeIdentity, String>>>);
impl CredentialSource for NativeSource {
    async fn credential(&self) -> Result<Option<String>, ()> {
        self.0
            .lock()
            .await
            .as_ref()
            .map_err(|_| ())?
            .transport_credential()
            .map_err(|_| ())
    }
    async fn rejected(&self, credential: &str, code: &'static str) -> Result<bool, ()> {
        self.0
            .lock()
            .await
            .as_ref()
            .map_err(|_| ())?
            .transport_rejected(credential, code)
            .map_err(|_| ())
    }
}
pub struct NodeRuntime {
    identity: Arc<tokio::sync::Mutex<Result<NativeIdentity, String>>>,
    pub transport: NodeTransportManager,
    config: Option<TransportConfig>,
    pub cancel: tokio_util::sync::CancellationToken,
    #[cfg(any(windows, target_os = "linux"))]
    pub(crate) spoken_reminders: Arc<crate::desktop_spoken_reminders::DesktopSpokenReminders>,
    foreground: std::sync::atomic::AtomicBool,
    #[cfg(target_os = "android")]
    lifecycle_target: std::sync::atomic::AtomicBool,
    lifecycle_gate: tokio::sync::Mutex<()>,
    #[cfg(target_os = "android")]
    app: tauri::AppHandle,
}
impl NodeRuntime {
    pub fn initialize(app: tauri::AppHandle) -> Self {
        let identity = (|| {
            let origin = crate::config::configured_endpoint()?.base_url();
            let vault = OsVault::initialize()?;
            let api = HttpApi::new(origin.clone())?;
            Ok(Identity::new(
                vault,
                api,
                origin,
                crate::platform::current().as_str().into(),
                env!("CARGO_PKG_VERSION").into(),
            ))
        })();
        let cancel = tokio_util::sync::CancellationToken::new();
        #[cfg(any(windows, target_os = "linux"))]
        let spoken_reminders = Arc::new(
            crate::desktop_spoken_reminders::DesktopSpokenReminders::initialize(&app),
        );
        let mut config = crate::config::configured_endpoint()
            .ok()
            .and_then(|endpoint| {
                TransportConfig::new(
                    &endpoint.base_url(),
                    env!("CARGO_PKG_VERSION"),
                    cfg!(debug_assertions) || cfg!(feature = "android-framework-fixture"),
                )
                .ok()
            });
        if let Some(config) = config.as_mut() {
            config.notifications = Some(crate::native_notifications::executor(&app));
            #[cfg(target_os = "android")]
            {
                use tauri::Emitter;
                let app = app.clone();
                config.reminder_opportunity = Some(Arc::new(move |_| {
                    let _ = app.emit("aegis-reminder-opportunity", ());
                }));
            }
            #[cfg(any(windows, target_os = "linux"))]
            {
                let app = app.clone();
                let spoken_reminders = Arc::clone(&spoken_reminders);
                let cancel = cancel.clone();
                config.reminder_opportunity = Some(Arc::new(move |credential| {
                    spoken_reminders.opportunity(app.clone(), credential, &cancel);
                }));
            }
            #[cfg(any(windows, target_os = "linux"))]
            {
                use tauri::Emitter;
                let app = app.clone();
                config.conversation_sync = Some(Arc::new(move |event| {
                    let _ = app.emit("aegis-conversation-sync", event);
                }));
            }
        }
        Self {
            identity: Arc::new(tokio::sync::Mutex::new(identity)),
            transport: NodeTransportManager::default(),
            config,
            cancel,
            #[cfg(any(windows, target_os = "linux"))]
            spoken_reminders,
            foreground: std::sync::atomic::AtomicBool::new(true),
            #[cfg(target_os = "android")]
            lifecycle_target: std::sync::atomic::AtomicBool::new(true),
            lifecycle_gate: tokio::sync::Mutex::new(()),
            #[cfg(target_os = "android")]
            app,
        }
    }
    #[cfg(any(windows, target_os = "linux"))]
    pub(crate) async fn scoped_reminder_call(
        &self,
        binding: [u8; 32],
        method: reqwest::Method,
        path: &str,
        payload: serde_json::Value,
    ) -> Result<serde_json::Value, String> {
        self.identity
            .lock()
            .await
            .as_ref()
            .map_err(Clone::clone)?
            .scoped_reminder_call(binding, method, path, payload)
            .await
    }
    pub(crate) async fn domain_call(
        &self,
        method: reqwest::Method,
        path: String,
        payload: serde_json::Value,
    ) -> Result<serde_json::Value, String> {
        let guard = self.identity.lock().await;
        guard
            .as_ref()
            .map_err(Clone::clone)?
            .domain_call(method, path, payload)
            .await
    }
    pub(crate) async fn domain_call_coded(
        &self,
        method: reqwest::Method,
        path: String,
        payload: serde_json::Value,
    ) -> Result<serde_json::Value, (String, String)> {
        let guard = self.identity.lock().await;
        guard
            .as_ref()
            .map_err(|e| (e.clone(), String::new()))?
            .domain_call_coded(method, path, payload)
            .await
    }
    pub(crate) async fn domain_action_call(
        &self,
        path: String,
        payload: serde_json::Value,
        expected_scope: &str,
    ) -> Result<serde_json::Value, (String, bool)> {
        let guard = self.identity.lock().await;
        let identity = guard.as_ref().map_err(|e| (e.clone(), false))?;
        if identity
            .cached_node()
            .map_err(|e| (e, false))?
            .as_ref()
            .map(|n| n.id.as_str())
            != Some(expected_scope)
        {
            return Err((
                "A identidade mudou. Confira o lembrete antes de tentar novamente.".into(),
                false,
            ));
        }
        identity
            .domain_call_kind(reqwest::Method::POST, path, payload)
            .await
    }
    pub(crate) async fn scope_id(&self) -> Result<Option<String>, String> {
        let guard = self.identity.lock().await;
        Ok(guard
            .as_ref()
            .map_err(Clone::clone)?
            .cached_node()?
            .map(|node| node.id))
    }
    pub(crate) async fn has_identity(&self) -> bool {
        self.identity
            .lock()
            .await
            .as_ref()
            .ok()
            .and_then(|i| i.transport_credential().ok().flatten())
            .is_some()
    }
    /// A native voice session pins an enabled, paired identity and rechecks it
    /// before delivering each authenticated request or streaming audio.
    #[cfg(any(windows, target_os = "linux"))]
    pub(crate) async fn voice_credential(&self) -> Option<String> {
        self.voice_credential_timed().await.0
    }
    /// Also reports how long the identity lock was awaited, for wake diagnostics.
    #[cfg(any(windows, target_os = "linux"))]
    pub(crate) async fn voice_credential_timed(&self) -> (Option<String>, std::time::Duration) {
        let waited = std::time::Instant::now();
        let guard = self.identity.lock().await;
        let wait = waited.elapsed();
        let credential = guard
            .as_ref()
            .ok()
            .and_then(|identity| identity.voice_credential().ok().flatten());
        (credential, wait)
    }
    pub fn shutdown(&self) {
        self.cancel.cancel();
        self.transport.shutdown();
    }
    pub async fn start(&self) {
        #[cfg(target_os = "android")]
        if !self.foreground.load(std::sync::atomic::Ordering::SeqCst)
            || !self
                .lifecycle_target
                .load(std::sync::atomic::Ordering::SeqCst)
        {
            return;
        }
        if let Some(config) = &self.config {
            self.transport.start(
                Arc::new(NativeSource(self.identity.clone())),
                config.clone(),
            );
        }
    }
    pub async fn initialize_transport(&self) {
        // Resume any pending Stage 03 checkpoint before enabling the native loop.
        if let Ok(identity) = self.identity.lock().await.as_ref() {
            let _ = identity.status().await;
        }
        self.start().await;
        #[cfg(target_os = "android")]
        self.sync_push().await;
    }
    #[cfg(target_os = "android")]
    pub fn signal_lifecycle(&self, foreground: bool) {
        self.lifecycle_target
            .store(foreground, std::sync::atomic::Ordering::SeqCst);
    }
    pub async fn lifecycle(&self, foreground: bool) {
        let _gate = self.lifecycle_gate.lock().await;
        #[cfg(target_os = "android")]
        if self
            .lifecycle_target
            .load(std::sync::atomic::Ordering::SeqCst)
            != foreground
        {
            return;
        }
        let previous = self
            .foreground
            .swap(foreground, std::sync::atomic::Ordering::SeqCst);
        if !foreground && cfg!(target_os = "android") {
            self.transport.stop().await;
        } else if foreground {
            self.start().await;
            if self.transport.state().transport_state != "online" && !previous {
                self.transport.reconnect();
            }
            #[cfg(target_os = "android")]
            self.sync_push().await;
        }
    }
    #[cfg(target_os = "android")]
    pub async fn sync_push(&self) {
        let guard = self.identity.lock().await;
        let Ok(identity) = guard.as_ref() else { return };
        let Ok(cached) = identity.cached_node() else {
            return;
        };
        let node = cached
            .as_ref()
            .filter(|n| n.enabled && n.revoked_at.is_none());
        if !crate::native_notifications::bind(&self.app, node.map(|n| n.id.as_str())).await {
            return;
        }
    }
    #[cfg(target_os = "android")]
    async fn reconcile_identity_binding(&self, before: Option<String>, after: Option<String>) {
        use crate::node_identity::NativeBindingTransition;
        use std::sync::atomic::Ordering::SeqCst;
        let transition = NativeBindingTransition::between(before.as_deref(), after.as_deref());
        if !transition.changed {
            return;
        }
        self.sync_push().await;
        if transition.should_start_transport(self.foreground.load(SeqCst)) {
            self.start().await;
            // start is idempotent; only wake a disconnected foreground channel.
            // Recheck lifecycle after the await so background never starts a retry.
            if transition.should_reconnect_transport(
                self.foreground.load(SeqCst),
                self.transport.state().transport_state == "online",
            ) {
                self.transport.reconnect();
            }
        }
    }
}
#[tauri::command]
pub async fn node_status(runtime: tauri::State<'_, NodeRuntime>) -> Result<IdentityStatus, String> {
    let guard = runtime.identity.lock().await;
    let identity = guard.as_ref().map_err(Clone::clone)?;
    #[cfg(target_os = "android")]
    let before = identity.cached_operational_node_id()?;
    let result = identity.status().await;
    #[cfg(target_os = "android")]
    let after = identity.cached_operational_node_id()?;
    drop(guard); // sync_push acquires the same identity lock before calling JNI.
    #[cfg(target_os = "android")]
    runtime.reconcile_identity_binding(before, after).await;
    result
}
#[tauri::command]
pub async fn node_pair(
    runtime: tauri::State<'_, NodeRuntime>,
    name: String,
    code: String,
) -> Result<IdentityStatus, String> {
    let guard = runtime.identity.lock().await;
    let result = guard.as_ref().map_err(Clone::clone)?.pair(name, code).await;
    drop(guard);
    runtime.start().await;
    #[cfg(target_os = "android")]
    runtime.sync_push().await;
    runtime.transport.reconnect();
    result
}
#[tauri::command]
pub async fn node_list(runtime: tauri::State<'_, NodeRuntime>) -> Result<Vec<NodeView>, String> {
    let guard = runtime.identity.lock().await;
    guard.as_ref().map_err(Clone::clone)?.list().await
}
#[tauri::command]
pub async fn node_rename(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
    name: String,
) -> Result<NodeView, String> {
    let guard = runtime.identity.lock().await;
    guard
        .as_ref()
        .map_err(Clone::clone)?
        .modify(id, "rename", Some(name))
        .await
}
#[tauri::command]
pub async fn node_set_enabled(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
    enabled: bool,
) -> Result<NodeView, String> {
    let guard = runtime.identity.lock().await;
    let identity = guard.as_ref().map_err(Clone::clone)?;
    #[cfg(target_os = "android")]
    let before = identity.cached_operational_node_id()?;
    let result = identity
        .modify(id, if enabled { "enable" } else { "disable" }, None)
        .await;
    #[cfg(target_os = "android")]
    let after = identity.cached_operational_node_id()?;
    drop(guard);
    #[cfg(target_os = "android")]
    runtime.reconcile_identity_binding(before, after).await;
    result
}
#[tauri::command]
pub async fn node_resolve_target(
    runtime: tauri::State<'_, NodeRuntime>,
    request: crate::node_capabilities::TargetRequest,
) -> Result<crate::node_capabilities::TargetResult, String> {
    let guard = runtime.identity.lock().await;
    guard.as_ref().map_err(Clone::clone)?.resolve(request).await
}
#[tauri::command]
pub async fn node_set_target_priority(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
    priority: i32,
) -> Result<NodeView, String> {
    let guard = runtime.identity.lock().await;
    guard
        .as_ref()
        .map_err(Clone::clone)?
        .set_priority(id, priority)
        .await
}
#[tauri::command]
pub async fn node_revoke(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
) -> Result<NodeView, String> {
    let guard = runtime.identity.lock().await;
    let identity = guard.as_ref().map_err(Clone::clone)?;
    #[cfg(target_os = "android")]
    let before = identity.cached_operational_node_id()?;
    let result = identity.modify(id, "revoke", None).await;
    #[cfg(target_os = "android")]
    let after = identity.cached_operational_node_id()?;
    drop(guard);
    #[cfg(target_os = "android")]
    runtime.reconcile_identity_binding(before, after).await;
    result
}
#[tauri::command]
pub async fn node_create_pairing_code(
    runtime: tauri::State<'_, NodeRuntime>,
) -> Result<PairingCode, String> {
    let guard = runtime.identity.lock().await;
    guard.as_ref().map_err(Clone::clone)?.create_code().await
}

#[tauri::command]
pub fn node_transport_status(runtime: tauri::State<'_, NodeRuntime>) -> TransportStatus {
    runtime.transport.state()
}
#[tauri::command]
pub fn node_transport_reconnect(runtime: tauri::State<'_, NodeRuntime>) {
    runtime.transport.reconnect();
}

#[tauri::command]
pub async fn node_test_notification(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
) -> Result<serde_json::Value, String> {
    let guard = runtime.identity.lock().await;
    guard
        .as_ref()
        .map_err(Clone::clone)?
        .test_notification(id)
        .await
}

#[tauri::command]
pub async fn node_set_reminders(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
    receive_reminders: bool,
) -> Result<serde_json::Value, String> {
    let id = uuid::Uuid::parse_str(&id).map_err(|_| "Dispositivo invÃ¡lido.")?;
    runtime
        .domain_call(
            reqwest::Method::PUT,
            format!("/{id}/reminders"),
            serde_json::json!({"receiveReminders":receive_reminders}),
        )
        .await
}
#[tauri::command]
pub async fn node_remove(
    runtime: tauri::State<'_, NodeRuntime>,
    id: String,
) -> Result<serde_json::Value, String> {
    let id = uuid::Uuid::parse_str(&id).map_err(|_| "Dispositivo invÃ¡lido.")?;
    runtime
        .domain_call(
            reqwest::Method::DELETE,
            format!("/{id}"),
            serde_json::Value::Null,
        )
        .await
}
