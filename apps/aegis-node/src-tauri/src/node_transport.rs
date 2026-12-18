// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! Native control plane only. Never expose credentials, URLs with secrets or library errors.
use futures_util::{SinkExt, StreamExt};
use serde::{Deserialize, Serialize};
use std::{
    future::Future,
    sync::{Arc, Mutex},
    time::Duration,
};
use tokio::{
    sync::Notify,
    task::JoinHandle,
    time::{timeout, Instant},
};
use tokio_tungstenite::{
    connect_async_with_config,
    tungstenite::{
        client::IntoClientRequest,
        protocol::{frame::coding::CloseCode, CloseFrame, WebSocketConfig},
        Error, Message,
    },
};
use tokio_util::sync::CancellationToken;

pub(crate) trait CredentialSource: Send + Sync + 'static {
    fn credential(&self) -> impl Future<Output = Result<Option<String>, ()>> + Send;
    fn rejected(
        &self,
        credential: &str,
        code: &'static str,
    ) -> impl Future<Output = Result<bool, ()>> + Send;
}
// Only fixed local classifications and numeric status codes cross the IPC boundary.
#[derive(Clone, Copy, Debug, Serialize, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct TransportDiagnostic {
    pub phase: &'static str,
    pub reason: &'static str,
    pub http_status: Option<u16>,
    pub close_code: Option<u16>,
}
#[derive(Clone, Debug, Serialize, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct TransportStatus {
    pub transport_state: &'static str,
    pub last_error: Option<&'static str>,
    pub last_diagnostic: Option<TransportDiagnostic>,
    pub conversation_changes: bool,
}
impl Default for TransportStatus {
    fn default() -> Self {
        Self {
            transport_state: "offline",
            last_error: None,
            last_diagnostic: None,
            conversation_changes: false,
        }
    }
}
#[derive(Clone, Debug, Serialize, PartialEq, Eq)]
#[serde(tag = "kind", rename_all = "snake_case")]
pub(crate) enum ConversationSyncEvent {
    Status { active: bool },
    Changed {
        #[serde(rename = "conversationId")]
        conversation_id: Option<uuid::Uuid>,
    },
}

#[derive(Clone)]
pub(crate) struct TransportConfig {
    pub url: String,
    pub version: String,
    pub capabilities: Vec<crate::node_capabilities::NodeCapability>,
    pub connect_timeout: Duration,
    pub healthy_reset: Duration,
    pub disabled_retry: Duration,
    pub notifications: Option<Arc<crate::node_notification::NotificationExecutor>>,
    pub conversation_sync: Option<Arc<dyn Fn(ConversationSyncEvent) + Send + Sync>>,
    pub reminder_opportunity: Option<Arc<dyn Fn(&str) + Send + Sync>>,
}
impl TransportConfig {
    pub fn new(origin: &str, version: &str, allow_http: bool) -> Result<Self, &'static str> {
        let endpoint = crate::config::Endpoint::parse(origin, allow_http, false)?;
        let mut url = url::Url::parse(&endpoint.base_url()).map_err(|_| "Backend inválido.")?;
        let scheme = if url.scheme() == "https" { "wss" } else { "ws" };
        url.set_scheme(scheme).map_err(|_| "Backend inválido.")?;
        url.set_path("/api/nodes/connect");
        Ok(Self {
            url: url.into(),
            version: version.into(),
            capabilities: crate::node_capabilities::CapabilityRegistry::current(),
            connect_timeout: Duration::from_secs(10),
            healthy_reset: Duration::from_secs(120),
            disabled_retry: Duration::from_secs(30),
            notifications: None,
            conversation_sync: None,
            reminder_opportunity: None,
        })
    }
}
struct Running {
    cancel: CancellationToken,
    task: JoinHandle<()>,
}
pub(crate) struct NodeTransportManager {
    running: Mutex<Option<Running>>,
    stopping: std::sync::atomic::AtomicBool,
    stop_gate: tokio::sync::Mutex<()>,
    wake: Arc<Notify>,
    status: Arc<Mutex<TransportStatus>>,
}
impl Default for NodeTransportManager {
    fn default() -> Self {
        Self {
            running: Mutex::new(None),
            stopping: std::sync::atomic::AtomicBool::new(false),
            stop_gate: tokio::sync::Mutex::new(()),
            wake: Arc::new(Notify::new()),
            status: Arc::new(Mutex::new(TransportStatus::default())),
        }
    }
}
impl NodeTransportManager {
    pub fn start<S: CredentialSource>(&self, source: Arc<S>, config: TransportConfig) -> bool {
        let mut slot = self.running.lock().unwrap();
        if self.stopping.load(std::sync::atomic::Ordering::SeqCst) {
            return false;
        }
        if slot.as_ref().is_some_and(|r| !r.task.is_finished()) {
            return false;
        }
        let cancel = CancellationToken::new();
        let task = tokio::spawn(run(
            source,
            config,
            cancel.clone(),
            self.wake.clone(),
            self.status.clone(),
        ));
        *slot = Some(Running { cancel, task });
        true
    }
    pub fn reconnect(&self) {
        self.wake.notify_one();
    }
    pub fn state(&self) -> TransportStatus {
        self.status.lock().unwrap().clone()
    }
    pub fn shutdown(&self) {
        if let Some(r) = self.running.lock().unwrap().as_ref() {
            r.cancel.cancel();
        }
    }
    pub async fn stop(&self) {
        let _serial = self.stop_gate.lock().await;
        let running = {
            let mut slot = self.running.lock().unwrap();
            self.stopping
                .store(true, std::sync::atomic::Ordering::SeqCst);
            slot.take()
        };
        if let Some(r) = running {
            r.cancel.cancel();
            let _ = r.task.await;
        }
        *self.status.lock().unwrap() = TransportStatus::default();
        self.stopping
            .store(false, std::sync::atomic::Ordering::SeqCst);
    }
}
impl Drop for NodeTransportManager {
    fn drop(&mut self) {
        if let Some(r) = self.running.get_mut().unwrap().take() {
            r.cancel.cancel();
            r.task.abort();
        }
    }
}
fn state(status: &Mutex<TransportStatus>, value: &'static str, error: Option<&'static str>) {
    let mut status = status.lock().unwrap();
    status.transport_state = value;
    status.last_error = error;
    if value == "online" {
        status.last_diagnostic = None;
    }
}
fn conversation_sync_status(config: &TransportConfig, status: &Mutex<TransportStatus>, active: bool) {
    let previous = {
        let mut status = status.lock().unwrap();
        std::mem::replace(&mut status.conversation_changes, active)
    };
    if previous != active {
        if let Some(publish) = &config.conversation_sync {
            publish(ConversationSyncEvent::Status { active });
        }
    }
}
fn diagnose(
    status: &Mutex<TransportStatus>,
    phase: &'static str,
    reason: &'static str,
    http_status: Option<u16>,
    close_code: Option<u16>,
) {
    let diagnostic = TransportDiagnostic {
        phase,
        reason,
        http_status,
        close_code,
    };
    // No library error formatting: some errors carry request headers or server prose.
    eprintln!("Node transport phase={phase} reason={reason} http_status={http_status:?} close_code={close_code:?}");
    status.lock().unwrap().last_diagnostic = Some(diagnostic);
}
fn retry(status: &Mutex<TransportStatus>, phase: &'static str, reason: &'static str) -> Outcome {
    diagnose(status, phase, reason, None, None);
    Outcome::Retry
}
fn diagnosed_close(
    status: &Mutex<TransportStatus>,
    phase: &'static str,
    frame: Option<CloseFrame>,
) -> Outcome {
    let code = frame.map(|f| u16::from(f.code));
    let reason = match code {
        Some(4001) => "node_revoked",
        Some(4003) => "node_disabled",
        Some(4006) => "protocol_mismatch",
        Some(4008) => "heartbeat_timeout",
        Some(4000) => "connection_replaced",
        _ => "server_disconnected",
    };
    diagnose(status, phase, reason, None, code);
    code.map(classify_close).unwrap_or(Outcome::Retry)
}
fn diagnose_connect(status: &Mutex<TransportStatus>, error: &Error) {
    let (reason, http) = match error {
        Error::Http(response) => ("http_status", Some(response.status().as_u16())),
        Error::Tls(_) => ("tls_failed", None),
        Error::Protocol(_) | Error::HttpFormat(_) => ("upgrade_failed", None),
        _ => ("network_connect_failed", None),
    };
    diagnose(status, "upgrade", reason, http, None);
}
#[derive(Default)]
struct Backoff(u32);
impl Backoff {
    fn next(&mut self, jitter: f64) -> Duration {
        let seconds = (1u64 << self.0.min(5)).min(30);
        self.0 = self.0.saturating_add(1);
        Duration::from_secs_f64((seconds as f64 * (0.8 + jitter.clamp(0.0, 1.0) * 0.4)).min(30.0))
    }
    fn reset_if_healthy(&mut self, elapsed: Duration, threshold: Duration) {
        if elapsed >= threshold {
            self.0 = 0;
        }
    }
}
fn jitter() -> f64 {
    let mut bytes = [0; 4];
    if getrandom::fill(&mut bytes).is_err() {
        return 0.5;
    }
    u32::from_le_bytes(bytes) as f64 / u32::MAX as f64
}
#[derive(Clone, Copy, Debug, PartialEq)]
enum Outcome {
    Retry,
    Disabled,
    Revoked,
    Incompatible,
}
fn classify_close(code: u16) -> Outcome {
    match code {
        4001 => Outcome::Revoked,
        4003 => Outcome::Disabled,
        4006 => Outcome::Incompatible,
        _ => Outcome::Retry,
    }
}
fn classify_http(error: &Error) -> Outcome {
    if let Error::Http(response) = error {
        // Trust only the defined status + bounded error code, never server-provided prose.
        let body = response.body().as_ref().filter(|b| b.len() <= 4096);
        let code = response
            .headers()
            .get("X-Aegis-Node-Error")
            .and_then(|v| v.to_str().ok())
            .map(str::to_owned)
            .or_else(|| {
                body.and_then(|b| serde_json::from_slice::<serde_json::Value>(b).ok())
                    .and_then(|v| v.get("code").and_then(|v| v.as_str()).map(str::to_owned))
            });
        return match (response.status().as_u16(), code.as_deref()) {
            (401, Some("node_revoked" | "node_authentication_required")) => Outcome::Revoked,
            (403, Some("node_disabled")) => Outcome::Disabled,
            (409, Some("protocol_mismatch")) => Outcome::Incompatible,
            _ => Outcome::Retry,
        };
    }
    Outcome::Retry
}
async fn run<S: CredentialSource>(
    source: Arc<S>,
    config: TransportConfig,
    cancel: CancellationToken,
    wake: Arc<Notify>,
    status: Arc<Mutex<TransportStatus>>,
) {
    let mut backoff = Backoff::default();
    let mut attempted = false;
    loop {
        let credential = tokio::select! {
            _ = cancel.cancelled() => break,
            value = source.credential() => value,
        };
        let secret = match credential {
            Ok(Some(secret)) => secret,
            value => {
                state(
                    &status,
                    "offline",
                    if value.is_err() {
                        Some("Armazenamento seguro indisponível.")
                    } else {
                        None
                    },
                );
                tokio::select! { _ = cancel.cancelled() => break, _ = wake.notified() => {}, _ = tokio::time::sleep(Duration::from_secs(30)) => {} }
                continue;
            }
        };
        state(
            &status,
            if attempted {
                "reconnecting"
            } else {
                "connecting"
            },
            None,
        );
        attempted = true;
        let mut online_since = None;
        let result = tokio::select! {
            _ = cancel.cancelled() => break,
            _ = wake.notified() => { conversation_sync_status(&config, &status, false); continue; },
            result = session(&config, &secret, &status, &cancel, &mut online_since) => result,
        };
        conversation_sync_status(&config, &status, false);
        if let Some(since) = online_since {
            backoff.reset_if_healthy(since.elapsed(), config.healthy_reset);
        }
        let delay = match result {
            Outcome::Revoked => {
                // Stop retries even if durable tombstone storage fails. Never loop on an old 401.
                let saved = tokio::select! {
                    _ = cancel.cancelled() => break,
                    value = source.rejected(&secret, "node_revoked") => value,
                };
                if saved == Ok(true) {
                    backoff.0 = 0;
                    attempted = false;
                    continue; // A newer pairing owns the vault; keep this sole loop for it.
                }
                state(
                    &status,
                    "offline",
                    Some(if saved.is_ok() {
                        "Identidade revogada. Pareie novamente."
                    } else {
                        "Identidade revogada; armazenamento seguro indisponível."
                    }),
                );
                break;
            }
            Outcome::Incompatible => {
                state(&status, "offline", Some("Esta versão da Aegis não é compatível com o servidor. Atualize o aplicativo."));
                break;
            }
            Outcome::Disabled => {
                state(&status, "offline", Some("Este Node está desativado."));
                config.disabled_retry.mul_f64(1.0 + jitter() * 0.2)
            }
            Outcome::Retry => {
                state(
                    &status,
                    "reconnecting",
                    Some("Conexão interrompida. Reconectando automaticamente."),
                );
                backoff.next(jitter())
            }
        };
        tokio::select! { _ = cancel.cancelled() => break, _ = wake.notified() => {}, _ = tokio::time::sleep(delay) => {} }
    }
    conversation_sync_status(&config, &status, false);
    if cancel.is_cancelled() {
        state(&status, "offline", None);
    }
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Envelope {
    protocol_version: u32,
    #[serde(rename = "type")]
    kind: String,
    message_id: String,
    sent_at: String,
    payload: Option<serde_json::Value>,
}
fn envelope(kind: &str, payload: Option<serde_json::Value>) -> (String, Message) {
    let id = uuid::Uuid::new_v4().to_string();
    let value = serde_json::json!({"protocolVersion":1,"type":kind,"messageId":id,"sentAt":chrono::Utc::now().to_rfc3339()});
    let mut value = value;
    if let Some(payload) = payload {
        value["payload"] = payload;
    }
    (id, Message::Text(value.to_string().into()))
}
fn ack(message: Message, kind: &str, id: &str) -> Result<Envelope, Outcome> {
    match message {
        Message::Close(frame) => Err(frame
            .map(|f| classify_close(u16::from(f.code)))
            .unwrap_or(Outcome::Retry)),
        Message::Text(text) => {
            let parsed: Envelope =
                serde_json::from_str(&text).map_err(|_| Outcome::Incompatible)?;
            if parsed.protocol_version != 1
                || parsed.kind != kind
                || parsed.message_id != id
                || chrono::DateTime::parse_from_rfc3339(&parsed.sent_at).is_err()
            {
                return Err(Outcome::Incompatible);
            }
            Ok(parsed)
        }
        _ => Err(Outcome::Retry),
    }
}
fn changed_conversation(payload: Option<serde_json::Value>) -> Option<Option<uuid::Uuid>> {
    let payload = payload?;
    let fields = payload.as_object()?;
    if fields.len() != 1 {
        return None;
    }
    match fields.get("conversationId")? {
        serde_json::Value::Null => Some(None),
        value => uuid::Uuid::parse_str(value.as_str()?)
            .ok()
            .filter(|id| !id.is_nil())
            .map(Some),
    }
}
async fn session(
    config: &TransportConfig,
    secret: &str,
    status: &Mutex<TransportStatus>,
    cancel: &CancellationToken,
    online_since: &mut Option<Instant>,
) -> Outcome {
    let mut request = match config.url.as_str().into_client_request() {
        Ok(r) => r,
        Err(_) => return Outcome::Incompatible,
    };
    let mut authorization = match format!("AegisNode {secret}")
        .parse::<tokio_tungstenite::tungstenite::http::HeaderValue>()
    {
        Ok(h) => h,
        Err(_) => return Outcome::Revoked,
    };
    authorization.set_sensitive(true);
    request.headers_mut().insert("Authorization", authorization);
    request
        .headers_mut()
        .insert("X-Aegis-Node-Protocol", "1".parse().unwrap());
    let limits = WebSocketConfig::default()
        .read_buffer_size(4096)
        .write_buffer_size(0)
        .max_write_buffer_size(8192)
        .max_frame_size(Some(4096))
        .max_message_size(Some(4096));
    let mut socket = match timeout(
        config.connect_timeout,
        connect_async_with_config(request, Some(limits), false),
    )
    .await
    {
        Ok(Ok((s, _))) => s,
        Ok(Err(e)) => {
            diagnose_connect(status, &e);
            return classify_http(&e);
        }
        Err(_) => return retry(status, "upgrade", "connect_timeout"),
    };
    let (id, hello) = envelope(
        "hello",
        Some(serde_json::json!({"appVersion":config.version,"capabilities":&config.capabilities})),
    );
    if !matches!(
        timeout(config.connect_timeout, socket.send(hello)).await,
        Ok(Ok(()))
    ) {
        return retry(status, "hello", "network_disconnected");
    }
    let received = match timeout(config.connect_timeout, socket.next()).await {
        Ok(Some(Ok(m))) => m,
        Err(_) => return retry(status, "hello", "hello_timeout"),
        _ => return retry(status, "hello", "network_disconnected"),
    };
    if let Message::Close(frame) = received {
        return diagnosed_close(status, "hello", frame);
    }
    let hello = match ack(received, "hello_ack", &id) {
        Ok(a) => a,
        Err(e) => {
            diagnose(status, "hello", "hello_rejected", None, None);
            return e;
        }
    };
    let server_now = chrono::DateTime::parse_from_rfc3339(&hello.sent_at).unwrap();
    let clock_started = Instant::now();
    let payload = hello.payload.unwrap_or_default();
    let interval = payload["heartbeatSeconds"].as_u64().unwrap_or(0);
    let deadline = payload["timeoutSeconds"].as_u64().unwrap_or(0);
    if interval == 0 || interval > 300 || deadline < interval * 2 || deadline > 900 {
        diagnose(status, "hello", "protocol_error", None, None);
        return Outcome::Incompatible;
    }
    *online_since = Some(Instant::now());
    state(status, "online", None);
    let conversation_changes = config.conversation_sync.is_some()
        && config.capabilities.iter().any(|capability| capability.name == "conversation.sync" && capability.version == 1)
        && payload["conversationChanges"].as_bool() == Some(true);
    conversation_sync_status(config, status, conversation_changes);
    if let Some(executor) = &config.notifications {
        executor.connected();
    }
    let mut next_heartbeat = Instant::now() + Duration::from_secs(interval);
    let mut ack_deadline = Instant::now() + Duration::from_secs(deadline);
    let mut pending: Option<String> = None;
    let mut commands = tokio::task::JoinSet::new();
    loop {
        tokio::select! {
            _ = cancel.cancelled() => {
                let close = Message::Close(Some(CloseFrame { code: CloseCode::Normal, reason: "app_shutdown".into() }));
                let _ = timeout(Duration::from_secs(1), socket.send(close)).await;
                return Outcome::Retry;
            }
            _ = tokio::time::sleep_until(ack_deadline) => return retry(status, "heartbeat", "heartbeat_timeout"),
            _ = tokio::time::sleep_until(next_heartbeat), if pending.is_none() => {
                let (id, heartbeat) = envelope("heartbeat", None);
                if !matches!(timeout(config.connect_timeout, socket.send(heartbeat)).await, Ok(Ok(()))) { return retry(status, "heartbeat", "network_disconnected"); }
                pending = Some(id);
                next_heartbeat = Instant::now() + Duration::from_secs(interval);
            }
            result = commands.join_next(), if !commands.is_empty() => {
                if let Some(Ok((id, result))) = result {
                    let (_, message) = envelope("command_result", Some({ let mut payload = serde_json::to_value(result).expect("fixed notification result"); payload["commandId"] = serde_json::json!(id); payload }));
                    if !matches!(timeout(Duration::from_secs(2), socket.send(message)).await, Ok(Ok(()))) { return retry(status, "command", "network_disconnected"); }
                    // A validated command/result exchange is useful channel traffic; avoid a redundant keepalive.
                    next_heartbeat = Instant::now() + Duration::from_secs(interval);
                    ack_deadline = Instant::now() + Duration::from_secs(deadline);
                }
            }
            received = socket.next() => {
                match received {
                    Some(Ok(Message::Ping(_))) => { if socket.flush().await.is_err() { return retry(status, "heartbeat", "network_disconnected"); } }
                    Some(Ok(Message::Pong(_))) => {},
                    Some(Ok(Message::Close(f))) => return diagnosed_close(status, "heartbeat", f),
                    Some(Ok(message)) => {
                        if let Message::Text(text) = &message {
                            let parsed: Result<Envelope, _> = serde_json::from_str(text);
                            if let Ok(command) = parsed {
                                if command.kind == "reminder_opportunity" {
                                    if !config.capabilities.iter().any(|capability|
                                        capability.name == crate::node_capabilities::REMINDER_OPPORTUNITY && capability.version == 1)
                                        || command.protocol_version != 1 || uuid::Uuid::parse_str(&command.message_id).is_err()
                                        || chrono::DateTime::parse_from_rfc3339(&command.sent_at).is_err() || command.payload.is_some() {
                                        return retry(status, "command", "protocol_error");
                                    }
                                    if let Some(publish) = &config.reminder_opportunity {
                                        publish(secret);
                                    }
                                    continue;
                                }
                                if command.kind == "conversation_changed" {
                                    if !conversation_changes || command.protocol_version != 1 || uuid::Uuid::parse_str(&command.message_id).is_err() || chrono::DateTime::parse_from_rfc3339(&command.sent_at).is_err() {
                                        return retry(status, "conversation_sync", "protocol_error");
                                    }
                                    let Some(conversation_id) = changed_conversation(command.payload) else {
                                        return retry(status, "conversation_sync", "protocol_error");
                                    };
                                    if let Some(publish) = &config.conversation_sync {
                                        publish(ConversationSyncEvent::Changed { conversation_id });
                                    }
                                    continue;
                                }
                                if command.kind == "command" {
                                if command.protocol_version != 1 || uuid::Uuid::parse_str(&command.message_id).is_err() || chrono::DateTime::parse_from_rfc3339(&command.sent_at).is_err() || commands.len() >= 4 { return retry(status,"command","protocol_error"); }
                                let input = match serde_json::from_value::<crate::node_notification::NotificationCommand>(command.payload.unwrap_or_default()) { Ok(c) => c, Err(_) => return retry(status,"command","protocol_error") };
                                let executor = config.notifications.clone();
                                let sent_at=chrono::DateTime::parse_from_rfc3339(&command.sent_at).expect("validated command timestamp");
                                let Some(now) = command_clock_seconds(&server_now, clock_started.elapsed(), &sent_at, config.connect_timeout) else {return retry(status,"command","protocol_error");};
                                commands.spawn(async move {
                                    let id = input.command_id;
                                    let status = if let Some(executor) = executor { executor.execute(&input, now).await } else { crate::node_notification::NotificationResult::new(crate::node_notification::NotificationStatus::Unsupported) };
                                    (id,status)
                                });
                                continue;
                            } }
                        }
                        let Some(id) = pending.take() else { diagnose(status, "heartbeat", "protocol_error", None, None); return Outcome::Incompatible; };
                        if let Err(e) = ack(message, "heartbeat_ack", &id) { diagnose(status, "heartbeat", "heartbeat_rejected", None, None); return e; }
                        ack_deadline = Instant::now() + Duration::from_secs(deadline);
                    }
                    _ => return retry(status, "heartbeat", "network_disconnected"),
                }
            }
        }
    }
}

// Keep both fractional components until the final conversion to whole seconds.
// The authenticated command timestamp also bounds one-way delivery lag in the
// hello-based estimate, without increasing the command's allowed lifetime.
fn command_clock_seconds(
    anchor: &chrono::DateTime<chrono::FixedOffset>,
    elapsed: Duration,
    sent_at: &chrono::DateTime<chrono::FixedOffset>,
    handshake_timeout: Duration,
) -> Option<i64> {
    let nanoseconds = anchor.timestamp() as i128 * 1_000_000_000
        + anchor.timestamp_subsec_nanos() as i128
        + elapsed.as_nanos() as i128;
    let estimated = nanoseconds
        .div_euclid(1_000_000_000)
        .clamp(i64::MIN as i128, i64::MAX as i128) as i64;
    let sent = sent_at.timestamp();
    // The hello reply arrived within this handshake budget. A command cannot
    // legitimately lead that estimate further, nor remain valid after a 300s lag.
    let maximum_lead = handshake_timeout.as_secs().min(30) as i64 + 1;
    if sent > estimated.saturating_add(maximum_lead) || sent < estimated.saturating_sub(300) {
        return None;
    }
    Some(estimated.max(sent))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
    use tokio::net::TcpListener;
    use tokio_tungstenite::{
        accept_hdr_async,
        tungstenite::handshake::server::{Request, Response},
    };
    #[test]
    fn fractional_server_clock_rounds_once_after_elapsed_time() {
        for text in [
            "2026-10-15T10:00:00.9000000Z",
            "2026-10-15T07:00:00.9000000-03:00",
        ] {
            let anchor = chrono::DateTime::parse_from_rfc3339(text).unwrap();
            assert_eq!(
                command_clock_seconds(
                    &anchor,
                    Duration::from_millis(200),
                    &anchor,
                    Duration::from_secs(10)
                )
                .unwrap(),
                anchor.timestamp() + 1
            );
            assert_eq!(
                command_clock_seconds(
                    &anchor,
                    Duration::from_millis(5200),
                    &anchor,
                    Duration::from_secs(10)
                )
                .unwrap(),
                anchor.timestamp() + 6
            );
        }
        let nanosecond =
            chrono::DateTime::parse_from_rfc3339("2026-10-15T10:00:00.999999999Z").unwrap();
        assert_eq!(
            command_clock_seconds(
                &nanosecond,
                Duration::from_nanos(1),
                &nanosecond,
                Duration::from_secs(10)
            )
            .unwrap(),
            nanosecond.timestamp() + 1
        );
        let negative = chrono::DateTime::parse_from_rfc3339("1969-12-31T23:59:59.900Z").unwrap();
        assert_eq!(
            command_clock_seconds(
                &negative,
                Duration::from_millis(200),
                &negative,
                Duration::from_secs(10)
            )
            .unwrap(),
            0
        );
    }

    #[tokio::test]
    async fn maximum_command_ttl_survives_fractional_hello_and_one_way_lag_without_relaxing_limit()
    {
        use crate::node_notification::{
            NotificationCommand, NotificationExecutor, NotificationResult, NotificationSink,
            NotificationStatus,
        };
        struct Sink;
        impl NotificationSink for Sink {
            fn show<'a>(
                &'a self,
                _: &'a NotificationCommand,
            ) -> std::pin::Pin<Box<dyn Future<Output = NotificationResult> + Send + 'a>>
            {
                Box::pin(async { NotificationResult::new(NotificationStatus::Success) })
            }
        }
        let hello = chrono::DateTime::parse_from_rfc3339("2026-10-15T10:00:00.9000000Z").unwrap();
        // Includes a one-way delay beyond the hello estimate's original anchor.
        let sent_at = hello + chrono::Duration::milliseconds(1200);
        let now = command_clock_seconds(
            &hello,
            Duration::from_millis(200),
            &sent_at,
            Duration::from_secs(10),
        )
        .unwrap();
        assert_eq!(now, sent_at.timestamp());
        let mut command = NotificationCommand {
            command_id: uuid::Uuid::new_v4(),
            capability: "notification.show".into(),
            capability_version: 1,
            expires_at: (sent_at + chrono::Duration::seconds(300)).to_rfc3339(),
            input: serde_json::json!({"title":"Aegis","body":"Fixture"}),
        };
        let executor = NotificationExecutor::new(Sink);
        assert_eq!(
            executor.execute(&command, now).await.status,
            NotificationStatus::Success
        );
        assert_eq!(
            executor.execute(&command, now).await.status,
            NotificationStatus::Duplicate
        );
        command.command_id = uuid::Uuid::new_v4();
        command.expires_at = (sent_at + chrono::Duration::seconds(301)).to_rfc3339();
        assert_eq!(
            executor.execute(&command, now).await.status,
            NotificationStatus::Failed
        );
    }

    #[test]
    fn command_clock_rejects_timestamps_outside_handshake_and_delivery_budgets() {
        let anchor = chrono::DateTime::parse_from_rfc3339("2026-10-15T10:00:00.9000000Z").unwrap();
        let budget = Duration::from_secs(10);
        assert!(command_clock_seconds(
            &anchor,
            Duration::ZERO,
            &(anchor + chrono::Duration::seconds(11)),
            budget
        )
        .is_some());
        assert!(command_clock_seconds(
            &anchor,
            Duration::ZERO,
            &(anchor + chrono::Duration::seconds(12)),
            budget
        )
        .is_none());
        assert!(command_clock_seconds(
            &anchor,
            Duration::ZERO,
            &(anchor - chrono::Duration::seconds(301)),
            budget
        )
        .is_none());
        let malformed = chrono::DateTime::parse_from_rfc3339("9999-12-31T23:59:59Z").unwrap();
        assert!(command_clock_seconds(&anchor, Duration::ZERO, &malformed, budget).is_none());
    }

    struct Source {
        revoked: AtomicBool,
        available: AtomicBool,
        rejected: AtomicUsize,
    }
    impl Source {
        fn paired() -> Arc<Self> {
            Arc::new(Self {
                revoked: AtomicBool::new(false),
                available: AtomicBool::new(true),
                rejected: AtomicUsize::new(0),
            })
        }
    }
    impl CredentialSource for Source {
        async fn credential(&self) -> Result<Option<String>, ()> {
            Ok(
                (self.available.load(Ordering::SeqCst) && !self.revoked.load(Ordering::SeqCst))
                    .then(|| "test-secret-never-public".into()),
            )
        }
        async fn rejected(&self, _: &str, _: &'static str) -> Result<bool, ()> {
            self.revoked.store(true, Ordering::SeqCst);
            self.rejected.fetch_add(1, Ordering::SeqCst);
            Ok(false)
        }
    }
    async fn until(predicate: impl Fn() -> bool) {
        timeout(Duration::from_secs(8), async {
            while !predicate() {
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
        })
        .await
        .unwrap();
    }
    fn config(port: u16) -> TransportConfig {
        let mut config =
            TransportConfig::new(&format!("http://127.0.0.1:{port}"), "0.7.0-stage.5", true)
                .unwrap();
        config.capabilities = crate::node_capabilities::CapabilityRegistry::audio(true, true);
        config.connect_timeout = Duration::from_secs(2);
        config.disabled_retry = Duration::from_millis(50);
        config
    }
    async fn fixture_at(
        port: u16,
        close_after: Option<u16>,
        connections: Arc<AtomicUsize>,
        heartbeats: Arc<AtomicUsize>,
    ) -> (u16, JoinHandle<()>) {
        let listener = TcpListener::bind(("127.0.0.1", port)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let server = tokio::spawn(async move {
            let mut peers = tokio::task::JoinSet::new();
            while let Ok((stream, _)) = listener.accept().await {
                let connections = connections.clone();
                let heartbeats = heartbeats.clone();
                peers.spawn(async move {
                    let mut socket =
                        accept_hdr_async(stream, |request: &Request, response: Response| {
                            assert_eq!(
                                request.headers()["authorization"],
                                "AegisNode test-secret-never-public"
                            );
                            assert_eq!(request.headers()["x-aegis-node-protocol"], "1");
                            assert!(request.uri().query().is_none());
                            Ok(response)
                        })
                        .await
                        .unwrap();
                    let count = connections.fetch_add(1, Ordering::SeqCst);
                    let message = socket.next().await.unwrap().unwrap();
                    let hello: serde_json::Value =
                        serde_json::from_str(message.to_text().unwrap()).unwrap();
                    assert_eq!(hello["type"], "hello");
                    assert_eq!(hello["payload"]["capabilities"], serde_json::json!([{ "name":"audio.input", "version":1 }, { "name":"audio.output", "version":1 }]));
                    assert_eq!(hello["payload"]["appVersion"], "0.7.0-stage.5");
                    let response = serde_json::json!({"protocolVersion":1,"type":"hello_ack","messageId":hello["messageId"],"sentAt":chrono::Utc::now().to_rfc3339(),"payload":{"heartbeatSeconds":1,"timeoutSeconds":3}});
                    socket
                        .send(Message::Text(response.to_string().into()))
                        .await
                        .unwrap();
                    if let Some(code) = close_after {
                        if code != 1000 || count == 0 {
                            socket
                                .send(Message::Close(Some(CloseFrame {
                                    code: CloseCode::from(code),
                                    reason: "defined_code".into(),
                                })))
                                .await
                                .unwrap();
                            return;
                        }
                    }
                    while let Some(Ok(message)) = socket.next().await {
                        if message.is_close() {
                            break;
                        }
                        let heartbeat: serde_json::Value =
                            serde_json::from_str(message.to_text().unwrap()).unwrap();
                        assert_eq!(heartbeat["type"], "heartbeat");
                        heartbeats.fetch_add(1, Ordering::SeqCst);
                        let response = serde_json::json!({"protocolVersion":1,"type":"heartbeat_ack","messageId":heartbeat["messageId"],"sentAt":chrono::Utc::now().to_rfc3339(),"payload":null});
                        if socket
                            .send(Message::Text(response.to_string().into()))
                            .await
                            .is_err()
                        {
                            break;
                        }
                    }
                });
            }
        });
        (port, server)
    }
    #[test]
    fn backoff_is_exponential_capped_with_jitter_and_resets_only_when_healthy() {
        let mut b = Backoff::default();
        assert_eq!(
            (0..7).map(|_| b.next(0.5).as_secs()).collect::<Vec<_>>(),
            [1, 2, 4, 8, 16, 30, 30]
        );
        b.reset_if_healthy(Duration::from_secs(1), Duration::from_secs(120));
        assert_eq!(b.next(0.5).as_secs(), 30);
        b.reset_if_healthy(Duration::from_secs(120), Duration::from_secs(120));
        assert_eq!(b.next(0.0), Duration::from_millis(800));
        assert!(b.next(1.0) > Duration::from_secs(2));
    }
    #[test]
    fn release_transport_never_downgrades_and_public_state_contains_no_secret() {
        assert!(TransportConfig::new("http://localhost:8000", "1.0.0", false).is_err());
        assert!(
            TransportConfig::new("https://aegis.example", "1.0.0", false)
                .unwrap()
                .url
                .starts_with("wss://")
        );
        assert!(
            TransportConfig::new("https://aegis.example?token=secret", "1.0.0", false).is_err()
        );
        assert!(!serde_json::to_string(&TransportStatus::default())
            .unwrap()
            .contains("secret"));
    }
    #[test]
    fn conversation_change_payload_is_only_an_id_or_explicit_global_invalidation() {
        let id = uuid::Uuid::new_v4();
        assert_eq!(changed_conversation(Some(serde_json::json!({"conversationId":id}))), Some(Some(id)));
        assert_eq!(changed_conversation(Some(serde_json::json!({"conversationId":null}))), Some(None));
        for payload in [
            serde_json::json!({}),
            serde_json::json!({"conversationId":uuid::Uuid::nil()}),
            serde_json::json!({"conversationId":"invalid"}),
            serde_json::json!({"conversationId":id, "privateContent":"never forwarded"}),
        ] {
            assert_eq!(changed_conversation(Some(payload)), None);
        }
    }
    #[tokio::test]
    async fn negotiated_unsolicited_events_share_the_socket_and_legacy_reconnect_disables_conversation_push() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let changed = uuid::Uuid::new_v4();
        let connections = Arc::new(AtomicUsize::new(0));
        let accepted = connections.clone();
        let server = tokio::spawn(async move {
            for connection in 0..2 {
                let (stream, _) = listener.accept().await.unwrap();
                let mut socket = tokio_tungstenite::accept_async(stream).await.unwrap();
                let hello: serde_json::Value = serde_json::from_str(
                    socket.next().await.unwrap().unwrap().to_text().unwrap(),
                ).unwrap();
                assert!(hello["payload"]["capabilities"].as_array().unwrap().iter().any(
                    |capability| capability == &serde_json::json!({"name":"conversation.sync","version":1})
                ));
                assert!(hello["payload"]["capabilities"].as_array().unwrap().iter().any(
                    |capability| capability == &serde_json::json!({"name":crate::node_capabilities::REMINDER_OPPORTUNITY,"version":1})
                ));
                let mut payload = serde_json::json!({"heartbeatSeconds":1,"timeoutSeconds":3});
                if connection == 0 {
                    payload["conversationChanges"] = serde_json::json!(true);
                }
                socket.send(Message::Text(serde_json::json!({
                    "protocolVersion":1,"type":"hello_ack","messageId":hello["messageId"],
                    "sentAt":chrono::Utc::now().to_rfc3339(),"payload":payload
                }).to_string().into())).await.unwrap();
                accepted.fetch_add(1, Ordering::SeqCst);
                if connection == 0 {
                    socket.send(Message::Text(serde_json::json!({
                        "protocolVersion":1,"type":"reminder_opportunity","messageId":uuid::Uuid::new_v4(),
                        "sentAt":chrono::Utc::now().to_rfc3339(),"payload":null
                    }).to_string().into())).await.unwrap();
                    for id in [Some(changed), None] {
                        socket.send(Message::Text(serde_json::json!({
                            "protocolVersion":1,"type":"conversation_changed","messageId":uuid::Uuid::new_v4(),
                            "sentAt":chrono::Utc::now().to_rfc3339(),"payload":{"conversationId":id}
                        }).to_string().into())).await.unwrap();
                    }
                }
                while let Some(Ok(message)) = socket.next().await {
                    if message.is_close() { break; }
                    let heartbeat: serde_json::Value = serde_json::from_str(message.to_text().unwrap()).unwrap();
                    assert_eq!(heartbeat["type"], "heartbeat");
                    socket.send(Message::Text(serde_json::json!({
                        "protocolVersion":1,"type":"heartbeat_ack","messageId":heartbeat["messageId"],
                        "sentAt":chrono::Utc::now().to_rfc3339()
                    }).to_string().into())).await.unwrap();
                    if connection == 0 {
                        socket.send(Message::Close(Some(CloseFrame {
                            code: CloseCode::Normal, reason: "fixture_reconnect".into(),
                        }))).await.unwrap();
                        break;
                    }
                }
            }
        });
        let events = Arc::new(Mutex::new(Vec::new()));
        let captured = events.clone();
        let mut options = config(port);
        options.capabilities = ["conversation.sync", crate::node_capabilities::REMINDER_OPPORTUNITY]
            .map(|name| crate::node_capabilities::NodeCapability { name: name.into(), version: 1 }).into();
        options.conversation_sync = Some(Arc::new(move |event| captured.lock().unwrap().push(event)));
        let opportunities = Arc::new(AtomicUsize::new(0));
        let received = opportunities.clone();
        options.reminder_opportunity = Some(Arc::new(move |credential| {
            assert_eq!(credential, "test-secret-never-public");
            received.fetch_add(1, Ordering::SeqCst);
        }));
        let manager = NodeTransportManager::default();
        manager.start(Source::paired(), options);
        until(|| events.lock().unwrap().len() >= 3).await;
        assert_eq!(opportunities.load(Ordering::SeqCst), 1);
        assert!(manager.state().conversation_changes);
        until(|| connections.load(Ordering::SeqCst) == 2 && manager.state().transport_state == "online").await;
        assert!(!manager.state().conversation_changes);
        assert_eq!(*events.lock().unwrap(), vec![
            ConversationSyncEvent::Status { active: true },
            ConversationSyncEvent::Changed { conversation_id: Some(changed) },
            ConversationSyncEvent::Changed { conversation_id: None },
            ConversationSyncEvent::Status { active: false },
        ]);
        manager.stop().await;
        server.await.unwrap();
    }
    #[tokio::test]
    async fn connect_authenticate_heartbeat_duplicate_start_and_shutdown() {
        let connections = Arc::new(AtomicUsize::new(0));
        let heartbeats = Arc::new(AtomicUsize::new(0));
        let (port, server) = fixture_at(0, None, connections.clone(), heartbeats.clone()).await;
        let manager = NodeTransportManager::default();
        let source = Source::paired();
        assert!(manager.start(source.clone(), config(port)));
        assert!(!manager.start(source, config(port)));
        until(|| manager.state().transport_state == "online").await;
        until(|| heartbeats.load(Ordering::SeqCst) >= 4).await;
        assert_eq!(manager.state().transport_state, "online");
        assert_eq!(connections.load(Ordering::SeqCst), 1);
        let public = serde_json::to_string(&manager.state()).unwrap();
        assert!(!public.contains("test-secret"));
        manager.stop().await;
        assert_eq!(manager.state().transport_state, "offline");
        server.abort();
    }
    #[tokio::test]
    async fn activity_resume_restarts_the_stopped_loop_before_waking_it() {
        let connections = Arc::new(AtomicUsize::new(0));
        let heartbeats = Arc::new(AtomicUsize::new(0));
        let (port, server) = fixture_at(0, None, connections.clone(), heartbeats).await;
        let manager = NodeTransportManager::default();
        let source = Source::paired();
        let options = config(port);
        assert!(manager.start(source.clone(), options.clone()));
        until(|| manager.state().transport_state == "online").await;
        manager.stop().await;
        assert_eq!(manager.state().transport_state, "offline");
        // A focus/visibility wake cannot recreate the loop stopped on Activity pause.
        manager.reconnect();
        tokio::task::yield_now().await;
        assert_eq!(manager.state().transport_state, "offline");
        assert_eq!(connections.load(Ordering::SeqCst), 1);
        // Activity resume must start the owner again before requesting reconnect.
        assert!(manager.start(source, options));
        manager.reconnect();
        until(|| {
            connections.load(Ordering::SeqCst) == 2 && manager.state().transport_state == "online"
        })
        .await;
        manager.stop().await;
        server.abort();
    }
    #[tokio::test]
    async fn changed_build_provider_reannounces_replacement_set_without_repairing() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let announced = Arc::new(Mutex::new(Vec::new()));
        let captured = announced.clone();
        let server = tokio::spawn(async move {
            for _ in 0..2 {
                let (stream, _) = listener.accept().await.unwrap();
                let mut socket =
                    accept_hdr_async(stream, |request: &Request, response: Response| {
                        assert_eq!(
                            request.headers()["authorization"],
                            "AegisNode test-secret-never-public"
                        );
                        Ok(response)
                    })
                    .await
                    .unwrap();
                let hello = socket.next().await.unwrap().unwrap();
                assert!(!hello.to_text().unwrap().contains("test-secret"));
                let parsed: serde_json::Value =
                    serde_json::from_str(hello.to_text().unwrap()).unwrap();
                assert_eq!(parsed["protocolVersion"], 1);
                assert_eq!(parsed["type"], "hello");
                let capabilities: Vec<crate::node_capabilities::NodeCapability> =
                    serde_json::from_value(parsed["payload"]["capabilities"].clone()).unwrap();
                captured.lock().unwrap().push(capabilities);
                let ack = serde_json::json!({"protocolVersion":1,"type":"hello_ack","messageId":parsed["messageId"],"sentAt":chrono::Utc::now().to_rfc3339(),"payload":{"heartbeatSeconds":1,"timeoutSeconds":3}});
                socket
                    .send(Message::Text(ack.to_string().into()))
                    .await
                    .unwrap();
                while let Some(Ok(message)) = socket.next().await {
                    if message.is_close() {
                        break;
                    }
                }
            }
        });
        let source = Source::paired();
        let manager = NodeTransportManager::default();
        for (index, (input, output)) in [(true, false), (false, true)].into_iter().enumerate() {
            let mut options = config(port);
            options.capabilities =
                crate::node_capabilities::CapabilityRegistry::audio(input, output);
            manager.start(source.clone(), options);
            until(|| manager.state().transport_state == "online").await;
            assert_eq!(
                announced.lock().unwrap()[index],
                crate::node_capabilities::CapabilityRegistry::audio(input, output)
            );
            manager.stop().await;
        }
        assert_eq!(source.rejected.load(Ordering::SeqCst), 0);
        server.await.unwrap();
    }
    #[tokio::test]
    async fn server_disconnect_reconnects_automatically() {
        let connections = Arc::new(AtomicUsize::new(0));
        let heartbeats = Arc::new(AtomicUsize::new(0));
        let (port, server) = fixture_at(0, Some(1000), connections.clone(), heartbeats).await;
        let manager = NodeTransportManager::default();
        manager.start(Source::paired(), config(port));
        until(|| {
            connections.load(Ordering::SeqCst) >= 2 && manager.state().transport_state == "online"
        })
        .await;
        manager.stop().await;
        server.abort();
    }
    #[tokio::test]
    async fn disabled_close_retries_but_revoked_and_protocol_mismatch_stop() {
        for code in [4003, 4001, 4006] {
            let connections = Arc::new(AtomicUsize::new(0));
            let (port, server) = fixture_at(
                0,
                Some(code),
                connections.clone(),
                Arc::new(AtomicUsize::new(0)),
            )
            .await;
            let source = Source::paired();
            let manager = NodeTransportManager::default();
            manager.start(source.clone(), config(port));
            if code == 4003 {
                until(|| connections.load(Ordering::SeqCst) >= 2).await;
                assert!(!source.revoked.load(Ordering::SeqCst));
            } else {
                until(|| {
                    manager
                        .running
                        .lock()
                        .unwrap()
                        .as_ref()
                        .unwrap()
                        .task
                        .is_finished()
                })
                .await;
                assert_eq!(connections.load(Ordering::SeqCst), 1);
                assert_eq!(
                    source.rejected.load(Ordering::SeqCst),
                    usize::from(code == 4001)
                );
            }
            assert!(!serde_json::to_string(&manager.state())
                .unwrap()
                .contains("test-secret"));
            manager.stop().await;
            server.abort();
        }
    }
    #[tokio::test(start_paused = true)]
    async fn unpaired_never_connects_and_shutdown_cancels_wait() {
        let source = Source::paired();
        source.available.store(false, Ordering::SeqCst);
        let manager = NodeTransportManager::default();
        manager.start(source, config(1));
        tokio::task::yield_now().await;
        tokio::time::advance(Duration::from_secs(300)).await;
        assert_eq!(manager.state().transport_state, "offline");
        manager.stop().await;
    }
    #[test]
    fn error_response_contract_is_explicit_and_does_not_expose_server_prose() {
        use tokio_tungstenite::tungstenite::http::Response;
        for (status, code, expected) in [
            (401, "node_revoked", Outcome::Revoked),
            (403, "node_disabled", Outcome::Disabled),
            (409, "protocol_mismatch", Outcome::Incompatible),
            (401, "proxy_login", Outcome::Retry),
        ] {
            let error = Error::Http(Box::new(
                Response::builder()
                    .status(status)
                    .body(Some(
                        format!("{{\"code\":\"{code}\",\"error\":\"test-secret-never-public\"}}")
                            .into_bytes(),
                    ))
                    .unwrap(),
            ));
            assert_eq!(classify_http(&error), expected);
        }
    }
    #[tokio::test]
    async fn stripped_proxy_upgrade_reports_http_400_without_server_prose_or_secret() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let server = tokio::spawn(async move {
            while let Ok((stream, _)) = listener.accept().await {
                let _ = accept_hdr_async(stream, |_: &Request, _: Response| {
                    Err(tokio_tungstenite::tungstenite::http::Response::builder()
                        .status(400)
                        .header("X-Aegis-Node-Error", "websocket_required")
                        .body(Some(
                            "test-secret-never-public arbitrary server text".into(),
                        ))
                        .unwrap())
                })
                .await;
            }
        });
        let manager = NodeTransportManager::default();
        manager.start(Source::paired(), config(port));
        until(|| manager.state().last_diagnostic.is_some()).await;
        let diagnostic = manager.state().last_diagnostic.unwrap();
        assert_eq!(diagnostic.phase, "upgrade");
        assert_eq!(diagnostic.http_status, Some(400));
        assert_eq!(diagnostic.reason, "http_status");
        assert_eq!(manager.state().transport_state, "reconnecting");
        assert!(!serde_json::to_string(&manager.state())
            .unwrap()
            .contains("test-secret"));
        manager.stop().await;
        server.abort();
    }
    #[tokio::test]
    async fn silent_server_reports_hello_timeout() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let server = tokio::spawn(async move {
            let (stream, _) = listener.accept().await.unwrap();
            let _socket = tokio_tungstenite::accept_async(stream).await.unwrap();
            std::future::pending::<()>().await;
        });
        let manager = NodeTransportManager::default();
        let mut options = config(port);
        options.connect_timeout = Duration::from_millis(100);
        manager.start(Source::paired(), options);
        until(|| manager.state().last_diagnostic.is_some()).await;
        assert_eq!(
            manager.state().last_diagnostic.unwrap().reason,
            "hello_timeout"
        );
        assert_eq!(manager.state().last_diagnostic.unwrap().phase, "hello");
        manager.stop().await;
        server.abort();
    }
    #[tokio::test]
    async fn network_loss_and_server_restart_recover_without_app_restart() {
        let connections = Arc::new(AtomicUsize::new(0));
        let heartbeats = Arc::new(AtomicUsize::new(0));
        let (port, server) = fixture_at(0, None, connections.clone(), heartbeats.clone()).await;
        let manager = NodeTransportManager::default();
        let source = Source::paired();
        manager.start(source.clone(), config(port));
        until(|| manager.state().transport_state == "online").await;
        server.abort();
        let _ = server.await;
        until(|| manager.state().transport_state == "reconnecting").await;
        let (_, restarted) = fixture_at(port, None, connections.clone(), heartbeats).await;
        until(|| {
            connections.load(Ordering::SeqCst) >= 2 && manager.state().transport_state == "online"
        })
        .await;
        assert!(!source.revoked.load(Ordering::SeqCst));
        manager.stop().await;
        restarted.abort();
    }
    #[tokio::test]
    async fn tombstone_storage_failure_stops_old_credential_retries() {
        struct FailingSource;
        impl CredentialSource for FailingSource {
            async fn credential(&self) -> Result<Option<String>, ()> {
                Ok(Some("test-secret-never-public".into()))
            }
            async fn rejected(&self, _: &str, _: &'static str) -> Result<bool, ()> {
                Err(())
            }
        }
        let connections = Arc::new(AtomicUsize::new(0));
        let (port, server) = fixture_at(
            0,
            Some(4001),
            connections.clone(),
            Arc::new(AtomicUsize::new(0)),
        )
        .await;
        let manager = NodeTransportManager::default();
        manager.start(Arc::new(FailingSource), config(port));
        until(|| {
            manager
                .running
                .lock()
                .unwrap()
                .as_ref()
                .unwrap()
                .task
                .is_finished()
        })
        .await;
        assert_eq!(connections.load(Ordering::SeqCst), 1);
        assert_eq!(manager.state().transport_state, "offline");
        assert!(!serde_json::to_string(&manager.state())
            .unwrap()
            .contains("test-secret"));
        manager.stop().await;
        server.abort();
    }
    #[tokio::test]
    async fn live_notification_results_dedupe_and_heartbeats_share_session() {
        use crate::node_notification::{
            NotificationCommand, NotificationExecutor, NotificationSink,
        };
        struct Mock(Arc<AtomicUsize>);
        impl NotificationSink for Mock {
            fn show<'a>(
                &'a self,
                _: &'a NotificationCommand,
            ) -> std::pin::Pin<
                Box<
                    dyn std::future::Future<Output = crate::node_notification::NotificationResult>
                        + Send
                        + 'a,
                >,
            > {
                Box::pin(async move {
                    self.0.fetch_add(1, Ordering::SeqCst);
                    crate::node_notification::NotificationResult::new(
                        crate::node_notification::NotificationStatus::Success,
                    )
                })
            }
        }
        let calls = Arc::new(AtomicUsize::new(0));
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let server = tokio::spawn(async move {
            let (stream, _) = listener.accept().await.unwrap();
            let mut socket = tokio_tungstenite::accept_async(stream).await.unwrap();
            let hello: serde_json::Value =
                serde_json::from_str(socket.next().await.unwrap().unwrap().to_text().unwrap())
                    .unwrap();
            socket.send(Message::Text(serde_json::json!({"protocolVersion":1,"type":"hello_ack","messageId":hello["messageId"],"sentAt":chrono::Utc::now().to_rfc3339(),"payload":{"heartbeatSeconds":1,"timeoutSeconds":3}}).to_string().into())).await.unwrap();
            let id = uuid::Uuid::new_v4();
            let expiry = (chrono::Utc::now() + chrono::Duration::seconds(60)).to_rfc3339();
            let command = serde_json::json!({"protocolVersion":1,"type":"command","messageId":uuid::Uuid::new_v4(),"sentAt":chrono::Utc::now().to_rfc3339(),"payload":{"commandId":id,"capability":"notification.show","capabilityVersion":1,"expiresAt":expiry,"input":{"title":"Aegis","body":"fixture"}}});
            for expected in ["success", "duplicate"] {
                socket
                    .send(Message::Text(command.to_string().into()))
                    .await
                    .unwrap();
                loop {
                    let m: serde_json::Value = serde_json::from_str(
                        socket.next().await.unwrap().unwrap().to_text().unwrap(),
                    )
                    .unwrap();
                    if m["type"] == "heartbeat" {
                        socket.send(Message::Text(serde_json::json!({"protocolVersion":1,"type":"heartbeat_ack","messageId":m["messageId"],"sentAt":chrono::Utc::now().to_rfc3339()}).to_string().into())).await.unwrap();
                    } else {
                        assert_eq!(m["type"], "command_result");
                        assert_eq!(m["payload"]["commandId"], id.to_string());
                        assert_eq!(m["payload"]["status"], expected);
                        break;
                    }
                }
            }
            for _ in 0..3 {
                let m: serde_json::Value =
                    serde_json::from_str(socket.next().await.unwrap().unwrap().to_text().unwrap())
                        .unwrap();
                assert_eq!(m["type"], "heartbeat");
                socket.send(Message::Text(serde_json::json!({"protocolVersion":1,"type":"heartbeat_ack","messageId":m["messageId"],"sentAt":chrono::Utc::now().to_rfc3339()}).to_string().into())).await.unwrap();
            }
            // Wait for normal manager shutdown, never an orphan sender.
            socket.next().await;
        });
        let mut options = config(port);
        options.notifications = Some(Arc::new(NotificationExecutor::new(Mock(calls.clone()))));
        let manager = NodeTransportManager::default();
        manager.start(Source::paired(), options);
        until(|| calls.load(Ordering::SeqCst) == 1 && manager.state().transport_state == "online")
            .await;
        tokio::time::sleep(Duration::from_millis(3200)).await;
        assert_eq!(manager.state().transport_state, "online");
        assert_eq!(calls.load(Ordering::SeqCst), 1);
        manager.stop().await;
        server.await.unwrap();
    }
}
