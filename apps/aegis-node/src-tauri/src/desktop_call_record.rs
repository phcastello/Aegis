// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! "Gravar chamadas" on Windows and Fedora: the same blocks, review and upload rules as the phone
//! (docs/v0.10.0/hands-free-gravar-chamadas.md). Only two things are per platform: the microphone the wake word
//! detector hears ([`Mic`], 16 kHz mono PCM16) and pausing/restoring that listening ([`Host::listening`]).
//! Clips wait for review in the private wake sample queue (kept, never scheduled) until "Enviar tudo".
use crate::{
    windows_voice_signal::{wav, BLOCK, RATE},
    windows_wake_dataset::Queue,
};
use base64::{engine::general_purpose::STANDARD, Engine};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    fs,
    path::PathBuf,
    sync::{Arc, Mutex, OnceLock},
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
use tokio_util::sync::CancellationToken;
use uuid::Uuid;

type Result<T> = std::result::Result<T, &'static str>;

// Seconds of each part of a block: the same as the phone and as TIMING in services/callRecord.ts.
const READY: usize = 5;
const REST: usize = 2;
const WAIT: usize = RATE / 2;
const LEAD: usize = 1;
const WINDOW: usize = 4;
const MAX_TARGET: u32 = 50;
const FILE: &str = "call-record.json";

/// The microphone, opened the way the wake word detector opens it on this platform.
pub(crate) trait Mic {
    /// One block of 16 kHz mono samples, `None` when nothing arrived yet, an error when the microphone is gone.
    fn read(&mut self, cancel: &CancellationToken) -> Result<Option<[i16; BLOCK]>>;
}

pub(crate) trait Host: Send + Sync + 'static {
    /// Pauses (`true`) or restores (`false`) the wake word listening. Pausing is refused while it is busy with a turn.
    fn listening(&self, lease: Uuid, paused: bool) -> bool;
    /// Opens the microphone; the error is the reason code the screen shows.
    fn open(&self) -> Result<Box<dyn Mic>>;
    /// The pairing the clips belong to; the same scope the upload queue checks.
    fn scope(&self) -> Result<[u8; 32]>;
}

#[derive(Clone, Serialize, Deserialize)]
struct Saved {
    session: Uuid,
    situation: String,
    speaker: String,
    with_call: bool,
    target: u32,
    done: u32,
}

struct Progress {
    status: &'static str,
    reason: Option<&'static str>,
    step: (&'static str, usize),
    done: u32,
}

struct Run {
    progress: Arc<Mutex<Progress>>,
    cancel: CancellationToken,
    why: Arc<Mutex<Option<&'static str>>>,
    thread: JoinHandle<()>,
}

struct Inner {
    saved: Option<Saved>,
    run: Option<Run>,
}

pub(crate) struct CallRecord {
    dir: PathBuf,
    queue: Arc<Queue>,
    host: Arc<dyn Host>,
    inner: Mutex<Inner>,
}

/// Restores the listening however the block ends.
struct Paused<'a>(&'a dyn Host, Uuid);
impl Drop for Paused<'_> {
    fn drop(&mut self) {
        self.0.listening(self.1, false);
    }
}

/// RMS level of the window in dB below full scale, floor -120, to 0.1 dB, as the phone measures it.
fn level(samples: &[i16]) -> f64 {
    let mean = samples.iter().map(|s| f64::from(*s) * f64::from(*s)).sum::<f64>() / samples.len().max(1) as f64;
    let db = 20.0 * (mean.sqrt() / 32768.0).max(1e-6).log10();
    (db.max(-120.0) * 10.0).round() / 10.0
}

fn clip_id(session: Uuid, n: u32) -> Uuid {
    let hash = Sha256::digest(format!("guided_call:{session}:{n}"));
    Uuid::from_slice(&hash[..16]).unwrap_or_default()
}

fn set_step(progress: &Mutex<Progress>, kind: &'static str, seconds: usize) {
    progress.lock().unwrap().step = (kind, seconds);
}

/// Reads `total` samples; they are kept in `into` or thrown away. The step counts down in whole seconds.
fn take(mic: &mut dyn Mic, cancel: &CancellationToken, progress: &Mutex<Progress>, kind: &'static str, total: usize, mut into: Option<&mut Vec<i16>>) -> Result<()> {
    set_step(progress, kind, total.div_ceil(RATE));
    let mut got = 0;
    while got < total {
        if cancel.is_cancelled() {
            return Err("cancelled");
        }
        let block = match mic.read(cancel) {
            Ok(Some(block)) => block,
            Ok(None) => continue,
            Err("cancelled") => return Err("cancelled"),
            Err(_) => return Err("capture_failed"),
        };
        let n = block.len().min(total - got);
        if let Some(into) = into.as_deref_mut() {
            into.extend_from_slice(&block[..n]);
        }
        got += n;
        if kind != "ask" {
            set_step(progress, kind, (total - got).div_ceil(RATE));
        }
    }
    Ok(())
}

/// One block: `READY` seconds to get ready, then per call a rest, a discarded pause, and the whole 4 s window, uncut.
/// `save(n, window, level)` keeps call `n`; an error from it stops the block. Calls before `start` are already kept.
fn record_block(mic: &mut dyn Mic, cancel: &CancellationToken, progress: &Mutex<Progress>, target: u32, start: u32,
    save: &mut dyn FnMut(u32, &[i16], f64) -> Result<()>) -> Result<()> {
    take(mic, cancel, progress, "ready", READY * RATE, None)?;
    for n in start..target {
        take(mic, cancel, progress, "rest", REST * RATE, None)?;
        take(mic, cancel, progress, "ask", WAIT, None)?;
        let mut window = Vec::with_capacity(WINDOW * RATE);
        take(mic, cancel, progress, "lead", LEAD * RATE, Some(&mut window))?;
        take(mic, cancel, progress, "call", (WINDOW - LEAD) * RATE, Some(&mut window))?;
        save(n, &window, level(&window))?;
        progress.lock().unwrap().done = n + 1;
    }
    Ok(())
}

fn persist(dir: &std::path::Path, saved: &Saved) {
    let tmp = dir.join("call-record.tmp");
    if fs::create_dir_all(dir).is_ok() && fs::write(&tmp, serde_json::to_vec(saved).unwrap_or_default()).is_ok() {
        let _ = fs::rename(tmp, dir.join(FILE));
    }
}

impl CallRecord {
    pub(crate) fn new(dir: PathBuf, queue: Arc<Queue>, host: Arc<dyn Host>) -> Self {
        let saved = fs::read(dir.join(FILE)).ok().and_then(|b| serde_json::from_slice::<Saved>(&b).ok());
        Self { dir, queue, host, inner: Mutex::new(Inner { saved, run: None }) }
    }

    fn state(&self, inner: &Inner) -> Value {
        let (collection, send, waiting, kept) = self.queue.call_summary();
        let mut out = json!({"status": "idle", "reason": null, "collection": collection, "kept": kept, "waiting": waiting, "sendStatus": send});
        let mut done = inner.saved.as_ref().map_or(0, |s| s.done);
        if let Some(run) = &inner.run {
            let p = run.progress.lock().unwrap();
            out["status"] = json!(p.status);
            out["reason"] = json!(p.reason);
            out["step"] = json!({"kind": p.step.0, "secondsLeft": p.step.1});
            done = p.done;
        }
        if let Some(s) = &inner.saved {
            out["record"] = json!({"done": done, "target": s.target, "situation": s.situation, "speaker": s.speaker, "withCall": s.with_call});
        }
        out
    }

    fn running(inner: &Inner) -> bool {
        inner.run.as_ref().is_some_and(|run| !run.thread.is_finished())
    }

    /// Stops the run (if any) and waits for the microphone and the listening to be given back, for up to 4 s.
    fn stop(inner: &Inner, why: &'static str) {
        if let Some(run) = &inner.run {
            run.why.lock().unwrap().get_or_insert(why);
            run.cancel.cancel();
            let until = Instant::now() + Duration::from_secs(4);
            while !run.thread.is_finished() && Instant::now() < until {
                thread::sleep(Duration::from_millis(10));
            }
        }
    }

    /// Stops the block when the app closes.
    pub(crate) fn shutdown(&self) {
        Self::stop(&self.inner.lock().unwrap(), "stopped");
    }

    fn start(&self, payload: &Value) -> Value {
        let mut guard = self.inner.lock().unwrap();
        let inner = &mut *guard;
        if Self::running(inner) {
            return self.state(&inner);
        }
        // A new choice starts a new block; an empty one continues the paused block.
        if let (Some(situation), Some(speaker), Some(target)) = (payload["situation"].as_str(), payload["speaker"].as_str(), payload["target"].as_u64()) {
            if !(1..=u64::from(MAX_TARGET)).contains(&target) {
                return self.state(&inner);
            }
            let saved = Saved { session: Uuid::new_v4(), situation: situation.into(), speaker: speaker.into(), with_call: payload["withCall"].as_bool().unwrap_or(true), target: target as u32, done: 0 };
            persist(&self.dir, &saved);
            inner.saved = Some(saved);
        } else if let (Some(saved), Some(run)) = (inner.saved.as_mut(), inner.run.as_ref()) {
            // Continuing: the run that was paused knows how many calls it kept.
            saved.done = saved.done.max(run.progress.lock().unwrap().done);
        }
        let Some(saved) = inner.saved.clone() else { return self.state(&inner) };
        let progress = Arc::new(Mutex::new(Progress { status: "running", reason: None, step: ("preparing", 0), done: saved.done.min(saved.target) }));
        let cancel = CancellationToken::new();
        let why = Arc::new(Mutex::new(None));
        let (host, queue, dir) = (self.host.clone(), self.queue.clone(), self.dir.clone());
        let worker = (progress.clone(), cancel.clone(), why.clone());
        let thread = thread::Builder::new().name("AegisCallRecord".into()).spawn(move || {
            let (progress, cancel, why) = worker;
            let outcome = run(&*host, &queue, &dir, &saved, &progress, &cancel);
            let mut p = progress.lock().unwrap();
            (p.status, p.reason) = match outcome {
                Ok(()) => ("finished", None),
                Err("cancelled") => ("stopped", Some(why.lock().unwrap().unwrap_or("stopped"))),
                Err(reason @ ("capture_failed" | "storage_full")) => ("stopped", Some(reason)),
                Err(reason) => ("failed", Some(reason)),
            };
            p.step = ("done", 0);
        });
        match thread {
            Ok(thread) => inner.run = Some(Run { progress, cancel, why, thread }),
            Err(_) => return self.state(&inner),
        }
        self.state(&inner)
    }

    pub(crate) fn handle(&self, method: &str, payload: &Value) -> Result<Value> {
        let id = payload["id"].as_str();
        let mut inner = self.inner.lock().unwrap();
        Ok(match method {
            "handsFreeCallRecordStart" => {
                drop(inner);
                return Ok(self.start(payload));
            }
            "handsFreeCallRecordPause" => {
                Self::stop(&inner, "paused");
                self.state(&inner)
            }
            // Forgets the block; the clips already recorded stay for review.
            "handsFreeCallRecordEnd" => {
                Self::stop(&inner, "stopped");
                let _ = fs::remove_file(self.dir.join(FILE));
                inner.saved = None;
                inner.run = None;
                self.state(&inner)
            }
            "handsFreeCallRecordList" => json!({"clips": self.queue.kept()}),
            "handsFreeCallRecordClip" => json!({"wav": id.and_then(|id| self.queue.kept_audio(id))}),
            "handsFreeCallRecordDiscard" => {
                self.queue.discard_kept(id.filter(|id| *id != "all"));
                self.state(&inner)
            }
            "handsFreeCallRecordSend" => {
                self.queue.release_kept();
                self.state(&inner)
            }
            "handsFreeCallRecordState" => self.state(&inner),
            _ => return Err("invalid_request"),
        })
    }
}

/// The body of a run. The listening is restored whatever happens.
fn run(host: &dyn Host, queue: &Queue, dir: &std::path::Path, saved: &Saved, progress: &Mutex<Progress>, cancel: &CancellationToken) -> Result<()> {
    if !queue.call_summary().0 {
        return Err("no_collection");
    }
    let scope = host.scope().map_err(|_| "no_collection")?;
    let lease = Uuid::new_v4();
    if !host.listening(lease, true) {
        return Err("busy");
    }
    let _restore = Paused(host, lease);
    let mut mic = host.open()?;
    let mut saved = saved.clone();
    record_block(&mut *mic, cancel, progress, saved.target, saved.done.min(saved.target), &mut |n, window, level| {
        let id = clip_id(saved.session, n);
        let audio = wav(window);
        let body = json!({"schemaVersion": 1, "groupId": clip_id(saved.session, 1000 + n), "activatedAt": chrono::Utc::now().to_rfc3339(), "origin": "guided_call",
            "disposition": "candidate", "appVersion": option_env!("AEGIS_SOURCE_VERSION").unwrap_or(env!("CARGO_PKG_VERSION")),
            "situation": saved.situation, "speaker": saved.speaker, "withCall": saved.with_call,
            "sha256": format!("{:x}", Sha256::digest(&audio)), "wav": STANDARD.encode(audio)});
        queue.keep(id, scope, &body, chrono::Utc::now().timestamp_millis(), level, &saved.session.to_string())?;
        saved.done = n + 1;
        persist(dir, &saved);
        Ok(())
    })
}

static INSTANCE: OnceLock<CallRecord> = OnceLock::new();

/// The one "Gravar chamadas" of the app. `method` and `payload` come from `hands_free::call_record_control`, already checked.
pub(crate) fn operate(app: &tauri::AppHandle, method: &str, payload: &Value) -> Result<Value> {
    use tauri::Manager;
    if INSTANCE.get().is_none() {
        let dir = app.path().app_local_data_dir().map_err(|_| "native_failure")?.join("hands-free");
        let queue = app.state::<Control>().wake_queue();
        let _ = INSTANCE.set(CallRecord::new(dir, queue, Arc::new(Desktop(app.clone()))));
    }
    INSTANCE.get().ok_or("native_failure")?.handle(method, payload)
}

/// Called when the app closes, before the listening itself is shut down.
pub(crate) fn shutdown() {
    if let Some(call) = INSTANCE.get() {
        call.shutdown();
    }
}

#[cfg(target_os = "linux")]
type Control = crate::linux_hands_free::LinuxHandsFree;
#[cfg(windows)]
type Control = crate::windows_hands_free::WindowsHandsFree;

struct Desktop(tauri::AppHandle);

impl Host for Desktop {
    fn listening(&self, lease: Uuid, paused: bool) -> bool {
        use tauri::Manager;
        let control = self.0.state::<Control>();
        if paused {
            control.operate("manualAcquire", None, None, Some(lease.to_string())).is_ok_and(|reply| reply["acquired"] == true)
        } else {
            let _ = control.operate("manualRelease", None, None, Some(lease.to_string()));
            true
        }
    }
    fn open(&self) -> Result<Box<dyn Mic>> {
        #[cfg(windows)]
        let reason = "no_permission";
        #[cfg(target_os = "linux")]
        let reason = "capture_failed";
        #[cfg(windows)]
        let input = crate::windows_voice_audio::Input::open();
        #[cfg(target_os = "linux")]
        let input = crate::linux_voice_audio::Input::open();
        input.map(|input| Box::new(input) as Box<dyn Mic>).map_err(|_| reason)
    }
    fn scope(&self) -> Result<[u8; 32]> {
        crate::windows_voice_backend::Backend::open(&self.0, &reqwest::Client::new(), &CancellationToken::new()).map(|backend| backend.scope_key())
    }
}

#[cfg(windows)]
impl Mic for crate::windows_voice_audio::Input {
    fn read(&mut self, cancel: &CancellationToken) -> Result<Option<[i16; BLOCK]>> {
        crate::windows_voice_audio::Input::read(self, cancel).map(Some)
    }
}
#[cfg(target_os = "linux")]
impl Mic for crate::linux_voice_audio::Input {
    fn read(&mut self, cancel: &CancellationToken) -> Result<Option<[i16; BLOCK]>> {
        crate::linux_voice_audio::Input::read(self, cancel)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    /// A microphone that counts samples: sample `i` is `i as i16`, so a clip shows exactly which part of the block it holds.
    struct Counter { next: usize, fail_after: Option<usize>, pace: Duration }
    impl Counter {
        fn new() -> Self { Self { next: 0, fail_after: None, pace: Duration::ZERO } }
    }
    impl Mic for Counter {
        fn read(&mut self, _: &CancellationToken) -> Result<Option<[i16; BLOCK]>> {
            if self.fail_after.is_some_and(|limit| self.next >= limit) { return Err("microphone_disconnected"); }
            thread::sleep(self.pace);
            let block = std::array::from_fn(|i| (self.next + i) as i16);
            self.next += BLOCK;
            Ok(Some(block))
        }
    }

    fn progress() -> Mutex<Progress> { Mutex::new(Progress { status: "running", reason: None, step: ("preparing", 0), done: 0 }) }

    #[test]
    fn timing_is_the_one_of_the_phone_and_of_the_screen() {
        let screen = include_str!("../../src/services/callRecord.ts");
        assert!(screen.contains(&format!("{{ ready: {READY}, rest: {REST}, wait: 0.5, window: {WINDOW} }}")));
        assert_eq!((READY, REST, WAIT, LEAD, WINDOW, MAX_TARGET), (5, 2, 8000, 1, 4, 50));
    }

    #[test]
    fn every_call_keeps_the_whole_four_second_window_uncut_after_the_same_timing() {
        let mut saved = Vec::new();
        record_block(&mut Counter::new(), &CancellationToken::new(), &progress(), 3, 0, &mut |n, window, _| { saved.push((n, window.to_vec())); Ok(()) }).unwrap();
        assert_eq!(saved.len(), 3);
        for (n, window) in &saved {
            assert_eq!(window.len(), 64_000, "4 s at 16 kHz, no trimming");
            // 5 s ready, then per call 2 s rest + 0.5 s thrown away, and the window starts right there.
            let first = (READY * RATE + *n as usize * (REST * RATE + WAIT + WINDOW * RATE) + REST * RATE + WAIT) as i16;
            assert_eq!((window[0], window[63_999]), (first, first.wrapping_add(63_999u16 as i16)), "call {n}");
        }
    }

    #[test]
    fn a_lost_microphone_stops_the_block_and_keeps_what_was_recorded() {
        let mut mic = Counter::new();
        mic.fail_after = Some((READY + 2 * 7) * RATE); // the third call is cut short
        let mut kept = 0;
        let outcome = record_block(&mut mic, &CancellationToken::new(), &progress(), 5, 0, &mut |_, _, _| { kept += 1; Ok(()) });
        assert_eq!((outcome, kept), (Err("capture_failed"), 2));
    }

    #[test]
    fn a_full_store_stops_the_block() {
        let outcome = record_block(&mut Counter::new(), &CancellationToken::new(), &progress(), 5, 0, &mut |_, _, _| Err("storage_full"));
        assert_eq!(outcome, Err("storage_full"));
    }

    #[test]
    fn the_level_of_silence_is_far_below_the_quiet_line_and_speech_is_above_it() {
        assert_eq!(level(&[0; 64_000]), -120.0);
        assert!(level(&[20; 64_000]) < -55.0 && level(&[3000; 64_000]) > -55.0);
        assert_eq!(level(&[i16::MAX; 64_000]), 0.0);
    }

    struct FakeHost { events: Mutex<Vec<&'static str>>, busy: bool, fail_after: Option<usize>, pace: Duration, opens: AtomicUsize }
    impl FakeHost {
        fn new() -> Arc<Self> { Arc::new(Self { events: Mutex::new(Vec::new()), busy: false, fail_after: None, pace: Duration::ZERO, opens: AtomicUsize::new(0) }) }
    }
    impl Host for FakeHost {
        fn listening(&self, _: Uuid, paused: bool) -> bool {
            if paused && self.busy { return false; }
            self.events.lock().unwrap().push(if paused { "pause" } else { "resume" });
            true
        }
        fn open(&self) -> Result<Box<dyn Mic>> {
            self.events.lock().unwrap().push("open");
            self.opens.fetch_add(1, Ordering::SeqCst);
            let mut mic = Counter::new();
            mic.fail_after = self.fail_after;
            mic.pace = self.pace;
            Ok(Box::new(mic))
        }
        fn scope(&self) -> Result<[u8; 32]> { Ok([7; 32]) }
    }

    struct Rig { _dir: tempfile::TempDir, call: CallRecord, queue: Arc<Queue>, host: Arc<FakeHost> }
    fn rig(host: Arc<FakeHost>, consent: bool) -> Rig {
        let dir = tempfile::tempdir().unwrap();
        let (queue, _) = Queue::new(dir.path());
        if consent { queue.configure(Some([7; 32])).unwrap(); }
        let call = CallRecord::new(dir.path().to_path_buf(), queue.clone(), host.clone());
        Rig { _dir: dir, call, queue, host }
    }
    fn start(rig: &Rig, target: u32) -> Value {
        rig.call.handle("handsFreeCallRecordStart", &json!({"situation": "shower", "speaker": "woman", "withCall": true, "target": target})).unwrap()
    }
    fn settle(rig: &Rig) -> Value {
        for _ in 0..1000 {
            let state = rig.call.handle("handsFreeCallRecordState", &json!({})).unwrap();
            if state["status"] != "running" { return state; }
            thread::sleep(Duration::from_millis(10));
        }
        panic!("the block did not end");
    }

    #[test]
    fn without_collection_nothing_is_recorded_and_the_listening_is_left_alone() {
        let rig = rig(FakeHost::new(), false);
        start(&rig, 2);
        let state = settle(&rig);
        assert_eq!((state["status"].as_str(), state["reason"].as_str(), state["collection"].as_bool()), (Some("failed"), Some("no_collection"), Some(false)));
        assert!(rig.host.events.lock().unwrap().is_empty());
    }

    #[test]
    fn a_finished_block_waits_for_review_and_only_send_all_queues_it_for_upload() {
        let rig = rig(FakeHost::new(), true);
        start(&rig, 2);
        let state = settle(&rig);
        assert_eq!((state["status"].as_str(), state["kept"].as_u64(), state["waiting"].as_u64()), (Some("finished"), Some(2), Some(0)));
        assert_eq!(state["record"]["done"], 2);
        assert_eq!(*rig.host.events.lock().unwrap(), ["pause", "open", "resume"], "listening paused for the block and restored after");
        let listed = rig.call.handle("handsFreeCallRecordList", &json!({})).unwrap();
        let clips = listed["clips"].as_array().unwrap();
        assert_eq!(clips.len(), 2);
        assert_eq!((clips[0]["situation"].as_str(), clips[0]["speaker"].as_str(), clips[0]["withCall"].as_bool()), (Some("shower"), Some("woman"), Some(true)));
        let id = clips[0]["id"].as_str().unwrap();
        let played = rig.call.handle("handsFreeCallRecordClip", &json!({"id": id})).unwrap();
        assert_eq!(&STANDARD.decode(played["wav"].as_str().unwrap()).unwrap()[..4], b"RIFF");
        let sent = rig.call.handle("handsFreeCallRecordSend", &json!({})).unwrap();
        assert_eq!((sent["kept"].as_u64(), sent["waiting"].as_u64(), sent["sendStatus"].as_str()), (Some(0), Some(2), Some("waiting")));
    }

    #[test]
    fn the_uploaded_body_is_a_guided_call_with_its_labels_and_no_extra_fields() {
        let rig = rig(FakeHost::new(), true);
        start(&rig, 1);
        settle(&rig);
        let body = rig.queue.bodies().remove(0);
        let mut keys: Vec<_> = body.as_object().unwrap().keys().cloned().collect();
        keys.sort();
        assert_eq!(keys, ["activatedAt", "appVersion", "disposition", "groupId", "origin", "schemaVersion", "sha256", "situation", "speaker", "wav", "withCall"]);
        assert_eq!((body["origin"].as_str(), body["withCall"].as_bool()), (Some("guided_call"), Some(true)));
    }

    #[test]
    fn pause_then_continue_neither_repeats_nor_duplicates_a_call() {
        let mut host = FakeHost::new();
        Arc::get_mut(&mut host).unwrap().pace = Duration::from_millis(1);
        let rig = rig(host, true);
        start(&rig, 3);
        // Let one call through, then pause.
        for _ in 0..1000 {
            if rig.queue.call_summary().3 >= 1 { break; }
            thread::sleep(Duration::from_millis(1));
        }
        let paused = rig.call.handle("handsFreeCallRecordPause", &json!({})).unwrap();
        assert_eq!((paused["status"].as_str(), paused["reason"].as_str()), (Some("stopped"), Some("paused")));
        let done = paused["record"]["done"].as_u64().unwrap();
        assert!((1..3).contains(&done), "paused in the middle of the block, done={done}");
        // "Continuar" sends no choice.
        let continued = rig.call.handle("handsFreeCallRecordStart", &json!({})).unwrap();
        assert_eq!(continued["record"]["done"].as_u64(), Some(done), "continuing starts after the calls already kept");
        let state = settle(&rig);
        assert_eq!((state["status"].as_str(), state["kept"].as_u64(), state["record"]["done"].as_u64()), (Some("finished"), Some(3), Some(3)));
        assert_eq!(rig.queue.kept().len(), 3);
        assert_eq!(rig.host.events.lock().unwrap().iter().filter(|e| **e == "resume").count(), 2, "restored after each run");
    }

    #[test]
    fn a_lost_microphone_restores_the_listening_and_keeps_the_calls() {
        let mut host = FakeHost::new();
        Arc::get_mut(&mut host).unwrap().fail_after = Some((READY + 2 * 7) * RATE + RATE);
        let rig = rig(host, true);
        start(&rig, 5);
        let state = settle(&rig);
        assert_eq!((state["status"].as_str(), state["reason"].as_str(), state["kept"].as_u64()), (Some("stopped"), Some("capture_failed"), Some(2)));
        assert_eq!(rig.host.events.lock().unwrap().last(), Some(&"resume"));
    }

    #[test]
    fn a_busy_listening_is_not_taken_over() {
        let mut host = FakeHost::new();
        Arc::get_mut(&mut host).unwrap().busy = true;
        let rig = rig(host, true);
        start(&rig, 1);
        let state = settle(&rig);
        assert_eq!((state["status"].as_str(), state["reason"].as_str()), (Some("failed"), Some("busy")));
        assert_eq!(rig.host.opens.load(Ordering::SeqCst), 0);
    }

    #[test]
    fn a_new_block_after_a_finished_one_starts_from_its_first_call() {
        let rig = rig(FakeHost::new(), true);
        start(&rig, 2);
        settle(&rig);
        start(&rig, 2);
        let state = settle(&rig);
        assert_eq!((state["status"].as_str(), state["kept"].as_u64(), state["record"]["done"].as_u64()), (Some("finished"), Some(4), Some(2)));
    }

    #[test]
    fn end_forgets_the_block_but_keeps_the_calls_and_discard_deletes_one_or_all() {
        let rig = rig(FakeHost::new(), true);
        start(&rig, 3);
        settle(&rig);
        let ended = rig.call.handle("handsFreeCallRecordEnd", &json!({})).unwrap();
        assert_eq!((ended["status"].as_str(), ended["kept"].as_u64()), (Some("idle"), Some(3)));
        assert!(ended.get("record").is_none() && !rig._dir.path().join(FILE).exists());
        let first = rig.queue.kept()[0]["id"].as_str().unwrap().to_string();
        assert_eq!(rig.call.handle("handsFreeCallRecordDiscard", &json!({"id": first})).unwrap()["kept"], 2);
        assert_eq!(rig.call.handle("handsFreeCallRecordDiscard", &json!({"id": "all"})).unwrap()["kept"], 0);
    }

    #[test]
    fn kept_calls_survive_a_restart_and_are_not_uploaded_by_the_recovery() {
        let dir = tempfile::tempdir().unwrap();
        let (queue, _) = Queue::new(dir.path());
        queue.configure(Some([7; 32])).unwrap();
        queue.keep(Uuid::new_v4(), [7; 32], &json!({"situation": "far", "speaker": "me", "withCall": false, "wav": "UklGRg=="}), 5, -60.0, "b").unwrap();
        drop(queue);
        let (queue, _) = Queue::new(dir.path());
        let summary = queue.call_summary();
        assert_eq!((summary.0, summary.2, summary.3), (true, 0, 1), "still kept, nothing waiting to upload");
        assert_eq!(queue.kept()[0]["level"], -60.0);
    }

    #[test]
    fn a_block_that_was_paused_continues_after_a_restart() {
        let dir = tempfile::tempdir().unwrap();
        let (queue, _) = Queue::new(dir.path());
        persist(dir.path(), &Saved { session: Uuid::new_v4(), situation: "tv_on".into(), speaker: "me".into(), with_call: false, target: 20, done: 7 });
        let call = CallRecord::new(dir.path().to_path_buf(), queue, FakeHost::new());
        let state = call.handle("handsFreeCallRecordState", &json!({})).unwrap();
        assert_eq!((state["status"].as_str(), state["record"]["done"].as_u64(), state["record"]["withCall"].as_bool()), (Some("idle"), Some(7), Some(false)));
    }

    #[test]
    fn turning_collection_off_deletes_what_waits_for_review_and_the_quota_is_100_mib() {
        let dir = tempfile::tempdir().unwrap();
        let (queue, _) = Queue::new(dir.path());
        queue.configure(Some([7; 32])).unwrap();
        let big = json!({"situation": "far", "speaker": "me", "withCall": true, "wav": "x".repeat(45 * 1024 * 1024)});
        let keep = |queue: &Queue| queue.keep(Uuid::new_v4(), [7; 32], &big, 1, -30.0, "b");
        assert_eq!((keep(&queue), keep(&queue), keep(&queue)), (Ok(()), Ok(()), Err("storage_full")));
        assert_eq!(queue.call_summary().3, 2);
        queue.configure(None).unwrap();
        assert_eq!((queue.call_summary().3, queue.kept().len()), (0, 0));
        assert_eq!(keep(&queue), Err("no_collection"), "nothing is kept with collection off");
    }
}
