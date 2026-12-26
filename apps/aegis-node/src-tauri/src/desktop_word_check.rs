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
    /// The server accepted the session.
    Ready,
    /// The text of one commit, in order; empty when the provider heard no word.
    Text(String),
    /// Error, offline, other provider or old server: the caller falls back to the old pause.
    Unavailable,
}

enum Out {
    Audio(Vec<u8>),
    Commit,
}

/// The server closes a check above 8 s of 16 kHz audio.
const MAX_BYTES: usize = 250_000;
const CONNECT: Duration = Duration::from_secs(2);
const READY: Duration = Duration::from_secs(3);

/// Milliseconds of sound after which each commit is asked for while he still makes sound.
const COMMIT_AT_MS: [u64; 4] = [500, 900, 1_400, 2_000];
/// Never less new audio than this between two commits (the provider closes the session below 0.3 s).
const MIN_NEW_MS: u64 = 350;
/// A sound that stopped before the first commit still gets one at its end with this much audio.
const SHORT_SOUND_MS: u64 = 300;
/// Silence this short inside a sound does not end it.
const HANGOVER_MS: u64 = 200;

/// When to ask the provider for text. Pure: audio length and loudness in, a yes or no out.
#[derive(Default)]
struct CommitSchedule {
    audio_ms: u64,
    last_loud_ms: Option<u64>,
    last_commit_ms: Option<u64>,
    commits: usize,
    pending: bool,
}

impl CommitSchedule {
    /// One block of audio (the pre-roll is not counted). True when a commit is due now.
    fn block(&mut self, ms: u64, loud: bool) -> bool {
        self.audio_ms += ms;
        if loud {
            self.last_loud_ms = Some(self.audio_ms);
        }
        let still = self.last_loud_ms.is_some_and(|at| self.audio_ms - at < HANGOVER_MS);
        let new = self.audio_ms - self.last_commit_ms.unwrap_or(0);
        let due = match self.commits {
            0 if !still => self.audio_ms >= SHORT_SOUND_MS,
            0 => self.audio_ms >= COMMIT_AT_MS[0],
            n if n < COMMIT_AT_MS.len() => new >= MIN_NEW_MS && self.loud_since_commit() && (!still || self.audio_ms >= COMMIT_AT_MS[n]),
            _ => false,
        };
        due && self.take()
    }

    /// The utterance ended: ask for what the schedule has not yet.
    fn flush(&mut self) -> bool {
        (self.commits == 0 || self.loud_since_commit()) && self.take()
    }

    fn loud_since_commit(&self) -> bool {
        self.last_loud_ms.is_some_and(|at| at > self.last_commit_ms.unwrap_or(0))
    }

    fn take(&mut self) -> bool {
        if self.pending {
            return false;
        }
        self.pending = true;
        self.commits += 1;
        self.last_commit_ms = Some(self.audio_ms);
        true
    }
}

/// Loud enough to be a sound, not the room: twice the measured noise.
pub(crate) fn loud(block: &[i16], noise: f64) -> bool {
    let energy = block.iter().map(|s| f64::from(*s).powi(2)).sum::<f64>() / block.len().max(1) as f64;
    energy.sqrt() >= noise.max(8.0) * 2.0
}

pub(crate) struct WordCheck {
    out: UnboundedSender<Out>,
    events: mpsc::Receiver<CheckEvent>,
    cancel: CancellationToken,
    sent: usize,
    schedule: CommitSchedule,
}

impl WordCheck {
    /// Opens in the background; audio pushed before the server is ready waits in the queue.
    pub fn open(origin: &str, credential: &str, preroll: &[i16]) -> Self {
        let scheme = if origin.starts_with("https://") { ("https://", "wss://") } else { ("http://", "ws://") };
        let url = format!(
            "{}{}/api/voice/transcriptions/realtime?transcriptionRequestId={}&mode=check",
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
        let mut check = Self { out, events, cancel, sent: 0, schedule: CommitSchedule::default() };
        check.send_audio(preroll);
        check
    }

    fn send_audio(&mut self, samples: &[i16]) {
        let bytes: Vec<u8> = samples.iter().flat_map(|s| s.to_le_bytes()).collect();
        if self.sent + bytes.len() > MAX_BYTES {
            return;
        }
        self.sent += bytes.len();
        let _ = self.out.send(Out::Audio(bytes));
    }

    /// One block of the sound being checked. True when a commit was asked for with it.
    pub fn push(&mut self, samples: &[i16], loud: bool) -> bool {
        self.send_audio(samples);
        let due = self.schedule.block(samples.len() as u64 * 1_000 / 16_000, loud);
        if due {
            let _ = self.out.send(Out::Commit);
        }
        due
    }

    /// His utterance ended: ask for the text of what was not asked yet. True when a commit went out.
    #[cfg_attr(windows, allow(dead_code))]
    pub fn flush(&mut self) -> bool {
        let due = self.schedule.flush();
        if due {
            let _ = self.out.send(Out::Commit);
        }
        due
    }

    /// A commit is waiting for its text.
    #[cfg_attr(windows, allow(dead_code))]
    pub fn pending(&self) -> bool {
        self.schedule.pending
    }

    pub fn poll(&mut self) -> Option<CheckEvent> {
        let event = self.events.try_recv().ok()?;
        if matches!(event, CheckEvent::Text(_)) {
            self.schedule.pending = false;
        }
        Some(event)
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
                    Some("ready") => {
                        ready = true;
                        let _ = events.send(CheckEvent::Ready);
                    }
                    Some("text") if ready => { let _ = events.send(CheckEvent::Text(words)); }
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

    /// A fake relay: ready, then one text per commit, in order. Reports the request it was asked for.
    fn relay(ready: bool) -> (String, mpsc::Receiver<String>) {
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        listener.set_nonblocking(true).unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        let (asked, request) = mpsc::channel();
        thread::spawn(move || {
            tokio::runtime::Builder::new_current_thread().enable_all().build().unwrap().block_on(async {
                let listener = TcpListener::from_std(listener).unwrap();
                let (stream, _) = listener.accept().await.unwrap();
                let mut socket = tokio_tungstenite::accept_hdr_async(stream, |req: &tokio_tungstenite::tungstenite::handshake::server::Request, res| {
                    let _ = asked.send(req.uri().to_string());
                    Ok(res)
                })
                .await
                .unwrap();
                if !ready {
                    let _ = socket.send(Message::text(r#"{"type":"error","code":"realtime_unavailable"}"#)).await;
                    return;
                }
                socket.send(Message::text(r#"{"type":"ready"}"#)).await.unwrap();
                let mut commits = 0;
                while let Some(Ok(message)) = socket.next().await {
                    match message {
                        Message::Binary(audio) => assert_eq!(audio.len() % 2, 0),
                        Message::Text(_) => {
                            commits += 1;
                            let text = if commits == 1 { "" } else { "para" };
                            socket.send(Message::text(format!(r#"{{"type":"text","commit":{commits},"text":"{text}"}}"#))).await.unwrap();
                        }
                        _ => {}
                    }
                }
            })
        });
        (origin, request)
    }

    fn next(check: &mut WordCheck) -> CheckEvent {
        let start = Instant::now();
        loop {
            if let Some(event) = check.poll() {
                return event;
            }
            assert!(start.elapsed() < Duration::from_secs(5), "no event");
            thread::sleep(Duration::from_millis(5));
        }
    }

    const BLOCK: [i16; 320] = [900; 320];

    #[test]
    fn the_check_asks_for_literal_mode_and_gets_one_text_per_commit_in_order() {
        let (origin, request) = relay(true);
        let mut check = WordCheck::open(&origin, "secret", &[1; 320]);
        assert!(request.recv_timeout(Duration::from_secs(5)).unwrap().contains("mode=check"));
        assert!(matches!(next(&mut check), CheckEvent::Ready));
        let mut commits = 0;
        for _ in 0..30 {
            commits += usize::from(check.push(&BLOCK, true));
        }
        assert_eq!(commits, 1);
        assert!(check.pending());
        assert!(matches!(next(&mut check), CheckEvent::Text(t) if t.is_empty()));
        assert!(!check.pending());
        assert!(check.flush());
        assert!(matches!(next(&mut check), CheckEvent::Text(t) if t == "para"));
    }

    #[test]
    fn a_refusing_or_absent_relay_is_unavailable() {
        let (origin, _) = relay(false);
        let mut check = WordCheck::open(&origin, "secret", &[1; 320]);
        assert!(matches!(next(&mut check), CheckEvent::Unavailable));
        // Nothing listens on port 9 of this host.
        let mut check = WordCheck::open("http://127.0.0.1:9", "secret", &[1; 320]);
        assert!(matches!(next(&mut check), CheckEvent::Unavailable));
    }

    #[test]
    fn a_closed_check_stops_its_thread_quietly() {
        let (origin, _) = relay(true);
        drop(WordCheck::open(&origin, "secret", &[1; 320]));
    }

    /// Blocks of 20 ms; `loud` says whether the sound is present at each instant. Returns the times of the commits.
    fn commits(loud: impl Fn(u64) -> bool, until: u64, answer_after: u64) -> Vec<u64> {
        let (mut s, mut at, mut answered_at, mut out) = (CommitSchedule::default(), 0, 0, vec![]);
        while at < until {
            at += 20;
            if s.pending && at >= answered_at {
                s.pending = false;
            }
            if s.block(20, loud(at)) {
                out.push(at);
                answered_at = at + answer_after;
            }
        }
        out
    }

    #[test]
    fn a_long_sound_is_committed_at_500_900_1400_and_2000_ms() {
        assert_eq!(commits(|_| true, 3_000, 200), [500, 900, 1_400, 2_000]);
    }

    #[test]
    fn a_late_answer_delays_the_next_commit_and_never_overlaps_it() {
        let times = commits(|_| true, 3_000, 700);
        assert_eq!(times[..2], [500, 1_200]);
        assert!(times.windows(2).all(|w| w[1] - w[0] >= 700));
    }

    #[test]
    fn a_sound_that_ends_early_is_committed_at_its_end_with_the_silence_after_it() {
        // Loud for 200 ms: the 200 ms of silence that follow complete 400 ms of audio, then one commit.
        assert_eq!(commits(|t| t <= 200, 3_000, 200), [400]);
        // Quiet from the first block still gets its one commit with 300 ms of audio.
        assert_eq!(commits(|_| false, 3_000, 200), [300]);
    }

    #[test]
    fn the_tail_after_the_first_commit_is_asked_once_and_never_below_350_ms_of_new_audio() {
        let times = commits(|t| t <= 700, 3_000, 100);
        assert_eq!(times[0], 500);
        assert_eq!(times.len(), 2);
        assert!(times[1] - times[0] >= MIN_NEW_MS);
    }

    #[test]
    fn at_most_four_commits_and_a_flush_asks_only_for_unasked_sound() {
        let mut s = CommitSchedule::default();
        assert!(commits(|_| true, 20_000, 0).len() == 4);
        s.block(20, true);
        assert!(s.flush(), "nothing was asked yet");
        assert!(!s.flush(), "an answer is still pending");
        s.pending = false;
        assert!(!s.flush(), "no new sound since the last commit");
        s.block(20, true);
        assert!(s.flush());
    }

    #[test]
    fn loud_is_twice_the_measured_noise() {
        assert!(loud(&[900; 320], 100.0));
        assert!(!loud(&[150; 320], 100.0));
        assert!(!loud(&[], 100.0));
    }
}
