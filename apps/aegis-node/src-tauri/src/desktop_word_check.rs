// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! One short realtime transcription for a sound that may or may not be a word.
//! Text only crosses to the caller as a value to judge; it is never stored or logged here.
use futures_util::{SinkExt, StreamExt};
use std::{
    sync::mpsc,
    thread,
    time::Duration,
};
use tokio::{sync::mpsc::{unbounded_channel, UnboundedSender}, time::timeout};
use tokio_tungstenite::{
    connect_async,
    tungstenite::{client::IntoClientRequest, Message},
};
use tokio_util::sync::CancellationToken;

pub(crate) enum CheckEvent {
    Partial(String),
    Final(String),
    /// Error, offline, other provider or old server: the caller falls back to the old pause.
    Unavailable,
}

enum Out {
    Audio(Vec<u8>),
    // Only the Fedora listener asks for a final text.
    #[cfg_attr(windows, allow(dead_code))]
    Commit,
}

/// The server closes the stream above this many bytes (22 s of 16 kHz audio).
const MAX_BYTES: usize = 700_000;
const CONNECT: Duration = Duration::from_secs(2);
const READY: Duration = Duration::from_secs(3);

pub(crate) struct WordCheck {
    out: UnboundedSender<Out>,
    events: mpsc::Receiver<CheckEvent>,
    cancel: CancellationToken,
    sent: usize,
}

impl WordCheck {
    /// Opens in the background; audio pushed before the server is ready waits in the queue.
    pub fn open(origin: &str, credential: &str, preroll: &[i16]) -> Self {
        let scheme = if origin.starts_with("https://") { ("https://", "wss://") } else { ("http://", "ws://") };
        let url = format!(
            "{}{}/api/voice/transcriptions/realtime?transcriptionRequestId={}&partials=true",
            scheme.1,
            origin.trim_start_matches(scheme.0).trim_end_matches('/'),
            uuid::Uuid::new_v4()
        );
        let authorization = format!("AegisNode {credential}");
        let (out, queue) = unbounded_channel();
        let (send, events) = mpsc::channel();
        let cancel = CancellationToken::new();
        let token = cancel.clone();
        thread::spawn(move || {
            let runtime = tokio::runtime::Builder::new_current_thread().enable_all().build();
            let failed = match runtime {
                Ok(runtime) => runtime.block_on(run(&url, &authorization, queue, &send, &token)).is_err(),
                Err(_) => true,
            };
            if failed && !token.is_cancelled() {
                let _ = send.send(CheckEvent::Unavailable);
            }
        });
        let mut check = Self { out, events, cancel, sent: 0 };
        check.push(preroll);
        check
    }

    pub fn push(&mut self, samples: &[i16]) {
        let bytes: Vec<u8> = samples.iter().flat_map(|s| s.to_le_bytes()).collect();
        if self.sent + bytes.len() > MAX_BYTES {
            return;
        }
        self.sent += bytes.len();
        let _ = self.out.send(Out::Audio(bytes));
    }

    /// Asks for the final text of what was pushed.
    #[cfg_attr(windows, allow(dead_code))]
    pub fn commit(&self) {
        let _ = self.out.send(Out::Commit);
    }

    pub fn poll(&self) -> Option<CheckEvent> {
        self.events.try_recv().ok()
    }
}

impl Drop for WordCheck {
    fn drop(&mut self) {
        self.cancel.cancel();
    }
}

async fn run(
    url: &str,
    authorization: &str,
    mut queue: tokio::sync::mpsc::UnboundedReceiver<Out>,
    events: &mpsc::Sender<CheckEvent>,
    cancel: &CancellationToken,
) -> Result<(), ()> {
    let mut request = url.into_client_request().map_err(|_| ())?;
    let mut value: tokio_tungstenite::tungstenite::http::HeaderValue = authorization.parse().map_err(|_| ())?;
    value.set_sensitive(true);
    request.headers_mut().insert("Authorization", value);
    request.headers_mut().insert("Cache-Control", "no-store".parse().map_err(|_| ())?);
    let (mut socket, _) = tokio::select! {
        _ = cancel.cancelled() => return Ok(()),
        connected = timeout(CONNECT, connect_async(request)) => connected.map_err(|_| ())?.map_err(|_| ())?,
    };
    let mut ready = false;
    let ready_deadline = tokio::time::sleep(READY);
    tokio::pin!(ready_deadline);
    loop {
        tokio::select! {
            _ = cancel.cancelled() => {
                let _ = socket.close(None).await;
                return Ok(());
            }
            _ = &mut ready_deadline, if !ready => return Err(()),
            out = queue.recv(), if ready => match out {
                Some(Out::Audio(bytes)) => {
                    for part in bytes.chunks(6_400) {
                        socket.send(Message::Binary(part.to_vec().into())).await.map_err(|_| ())?;
                    }
                }
                Some(Out::Commit) => socket.send(Message::text(r#"{"type":"commit"}"#)).await.map_err(|_| ())?,
                None => return Ok(()),
            },
            message = socket.next() => {
                let Some(Ok(Message::Text(text))) = message else { return Err(()) };
                let Ok(event) = serde_json::from_str::<serde_json::Value>(&text) else { return Err(()) };
                let words = event["text"].as_str().unwrap_or_default().to_owned();
                match event["type"].as_str() {
                    Some("ready") => ready = true,
                    Some("partial") if ready => { let _ = events.send(CheckEvent::Partial(words)); }
                    Some("final") if ready => { let _ = events.send(CheckEvent::Final(words)); }
                    _ => return Err(()),
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;
    use tokio::net::TcpListener;

    /// A fake relay: ready, then a partial after the first audio, a final after the commit.
    fn relay(partial: &'static str, ready: bool) -> String {
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        listener.set_nonblocking(true).unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        thread::spawn(move || {
            tokio::runtime::Builder::new_current_thread().enable_all().build().unwrap().block_on(async {
                let listener = TcpListener::from_std(listener).unwrap();
                let (stream, _) = listener.accept().await.unwrap();
                let mut socket = tokio_tungstenite::accept_async(stream).await.unwrap();
                if !ready {
                    let _ = socket.send(Message::text(r#"{"type":"error"}"#)).await;
                    return;
                }
                socket.send(Message::text(r#"{"type":"ready"}"#)).await.unwrap();
                while let Some(Ok(message)) = socket.next().await {
                    match message {
                        Message::Binary(audio) => {
                            assert_eq!(audio.len() % 2, 0);
                            socket.send(Message::text(format!(r#"{{"type":"partial","text":"{partial}"}}"#))).await.unwrap();
                        }
                        Message::Text(_) => socket.send(Message::text(r#"{"type":"final","text":"fim"}"#)).await.unwrap(),
                        _ => {}
                    }
                }
            })
        });
        origin
    }

    fn next(check: &WordCheck) -> CheckEvent {
        let start = Instant::now();
        loop {
            if let Some(event) = check.poll() {
                return event;
            }
            assert!(start.elapsed() < Duration::from_secs(5), "no event");
            thread::sleep(Duration::from_millis(5));
        }
    }

    #[test]
    fn audio_goes_out_and_partial_and_final_text_come_back() {
        let origin = relay("para", true);
        let mut check = WordCheck::open(&origin, "secret", &[1; 320]);
        assert!(matches!(next(&check), CheckEvent::Partial(t) if t == "para"));
        check.push(&[2; 320]);
        check.commit();
        loop {
            if let CheckEvent::Final(text) = next(&check) {
                assert_eq!(text, "fim");
                break;
            }
        }
    }

    #[test]
    fn a_refusing_or_absent_relay_is_unavailable() {
        let check = WordCheck::open(&relay("x", false), "secret", &[1; 320]);
        assert!(matches!(next(&check), CheckEvent::Unavailable));
        // Nothing listens on port 9 of this host.
        let check = WordCheck::open("http://127.0.0.1:9", "secret", &[1; 320]);
        assert!(matches!(next(&check), CheckEvent::Unavailable));
    }

    #[test]
    fn a_closed_check_stops_its_thread_quietly() {
        let check = WordCheck::open(&relay("x", true), "secret", &[1; 320]);
        drop(check);
    }
}
