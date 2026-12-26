// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! Opt-in Fedora wake word and native audio session.
use crate::{
    desktop_volume_hold::HoldEvent,
    desktop_wake_report::{
        claim_skip_outcome, turn_outcome, TurnPath, TurnRecorder, WakeAttempt, WakeHistory,
    },
    linux_voice_audio::{play_cue, Input, Output},
    linux_wakeword::{self, Detector},
    windows_voice_backend::{
        Backend, Result, SttRoute, TurnInspection, TurnObserver, VoiceTurnRequest,
    },
    windows_voice_signal::{Background, Capture, Endpoint, Waveform, BLOCK},
};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::{
    fs,
    path::{Path, PathBuf},
    sync::{Arc, Condvar, Mutex},
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
use tauri::{AppHandle, Emitter, Manager};
use tokio_util::sync::CancellationToken;
use uuid::Uuid;

const SETTINGS_FILE: &str = "linux-listener.json";
const RETRY_DELAY: Duration = Duration::from_secs(3);
const DIAGNOSTIC_NOTICE: Duration = Duration::from_secs(2);
const CAPTURE_BLOCK: Duration = Duration::from_millis(20);

#[derive(Clone, Copy, Default, Deserialize, Serialize)]
struct Settings {
    enabled: bool,
    diagnostic: bool,
}

struct State {
    settings: Settings,
    status: &'static str,
    generation: u64,
    lease: Option<Uuid>,
    importing: bool,
    worker: Option<CancellationToken>,
    exiting: bool,
}

struct Shared {
    app: AppHandle,
    dir: PathBuf,
    wake_history: WakeHistory,
    state: Mutex<State>,
    changed: Condvar,
}

pub(crate) struct LinuxHandsFree {
    shared: Arc<Shared>,
    thread: Mutex<Option<JoinHandle<()>>>,
}

fn message(status: &str) -> &'static str {
    match status {
        "disabled" => "Escuta desligada.",
        "starting" => "Preparando a escuta.",
        "listening" => "Aguardando a palavra Aegis.",
        "capturing" => "Escutando o pedido.",
        "processing" => "Preparando a resposta.",
        "speaking" => "Reproduzindo a resposta.",
        "volume_held" => "Volume zerado. Aumente para me ouvir.",
        "continuation" => "Aguardando sua continuação.",
        "manual_audio" => "Áudio em uso pelo chat.",
        "pairing_required" => "Pareie e habilite este computador para usar a escuta.",
        "model_missing" => "Importe o modelo de ativação.",
        "microphone_unavailable" | "microphone_disconnected" | "device_unavailable" => {
            "Verifique o microfone padrão nas configurações de áudio do Fedora."
        }
        "speaker_unavailable" => "Verifique a saída de áudio padrão do Fedora.",
        "backend_unavailable" | "backend_response" | "election_timeout" => {
            "O servidor de voz não respondeu a tempo ou está indisponível."
        }
        "diagnostic_wake" => "Palavra de ativação detectada.",
        _ => "Falha ao preparar a escuta. Verifique o modelo e os dispositivos de áudio.",
    }
}

impl Shared {
    fn publish(&self, status: &'static str) -> u64 {
        let generation = {
            let mut state = self.state.lock().unwrap();
            if state.status == status {
                return state.generation;
            }
            state.status = status;
            state.generation += 1;
            state.generation
        };
        let _ = self.app.emit_to(
            "main",
            "aegis-linux-voice-state",
            json!({"status": status, "message": message(status), "generation": generation}),
        );
        generation
    }

    fn view(&self) -> Value {
        let installed = linux_wakeword::installed(&self.dir);
        let state = self.state.lock().unwrap();
        json!({
            "enabled": state.settings.enabled,
            "diagnostic": state.settings.diagnostic,
            "assistantSelected": true,
            "permissionGranted": !matches!(state.status, "microphone_unavailable" | "microphone_disconnected" | "device_unavailable"),
            "captureConfirmed": matches!(state.status, "listening" | "capturing" | "continuation"),
            "modelReady": installed,
            "modelName": installed.then_some("Aegis Open v2"),
            "status": state.status,
            "message": message(state.status),
            "generation": state.generation,
        })
    }
}

impl LinuxHandsFree {
    pub fn start(app: &AppHandle) -> std::result::Result<Self, Box<dyn std::error::Error>> {
        let dir = app.path().app_local_data_dir()?.join("hands-free");
        let settings = fs::read(dir.join(SETTINGS_FILE))
            .ok()
            .and_then(|data| serde_json::from_slice::<Settings>(&data).ok())
            .unwrap_or_default();
        let shared = Arc::new(Shared {
            app: app.clone(),
            dir,
            wake_history: WakeHistory::default(),
            state: Mutex::new(State {
                settings,
                status: if settings.enabled {
                    "starting"
                } else {
                    "disabled"
                },
                generation: 0,
                lease: None,
                importing: false,
                worker: None,
                exiting: false,
            }),
            changed: Condvar::new(),
        });
        let worker = shared.clone();
        let thread = thread::Builder::new()
            .name("AegisLinuxVoice".into())
            .spawn(move || worker_loop(worker))?;
        Ok(Self {
            shared,
            thread: Mutex::new(Some(thread)),
        })
    }

    pub fn shutdown(&self) {
        {
            let mut state = self.shared.state.lock().unwrap();
            state.exiting = true;
            if let Some(worker) = &state.worker {
                worker.cancel();
            }
            self.shared.changed.notify_all();
        }
        // Re-exec after an RPM update bypasses destructors. Wait for PipeWire children to close.
        if let Some(thread) = self.thread.lock().unwrap().take() {
            let _ = thread.join();
        }
    }

    pub(crate) fn export_wake_report(&self) -> Value {
        self.shared
            .wake_history
            .export("linux", &self.shared.app.package_info().version.to_string())
    }

    pub fn operate(
        &self,
        operation: &str,
        enabled: Option<bool>,
        diagnostic: Option<bool>,
        lease: Option<String>,
    ) -> Result<Value> {
        let shared = &self.shared;
        match operation {
            "state" => {}
            "configure" => {
                let mut state = shared.state.lock().unwrap();
                if state.importing {
                    return Err("audio_busy");
                }
                let settings = Settings {
                    enabled: enabled.ok_or("invalid_request")?,
                    diagnostic: diagnostic.unwrap_or(false),
                };
                if settings.enabled && !linux_wakeword::installed(&shared.dir) {
                    return Err("model_missing");
                }
                persist(&shared.dir, settings)?;
                state.settings = settings;
                if let Some(worker) = &state.worker {
                    worker.cancel();
                }
                shared.changed.notify_all();
            }
            "import" => {
                {
                    let mut state = shared.state.lock().unwrap();
                    if state.settings.enabled || state.importing || state.worker.is_some() {
                        return Err("audio_busy");
                    }
                    state.importing = true;
                }
                let result = linux_wakeword::import(&shared.app, &shared.dir);
                shared.state.lock().unwrap().importing = false;
                result?;
            }
            "cancel" => {
                if let Some(worker) = &shared.state.lock().unwrap().worker {
                    worker.cancel();
                }
            }
            "manualAcquire" | "manualRelease" => {
                let id = lease
                    .and_then(|value| Uuid::parse_str(&value).ok())
                    .filter(|id| !id.is_nil())
                    .ok_or("invalid_request")?;
                let mut state = shared.state.lock().unwrap();
                if operation == "manualRelease" {
                    if state.lease == Some(id) {
                        state.lease = None;
                        shared.changed.notify_all();
                    }
                    return Ok(json!({"released": true}));
                }
                if state.lease.is_some_and(|lease| lease != id)
                    || matches!(
                        state.status,
                        "capturing" | "processing" | "speaking" | "continuation"
                    )
                {
                    return Ok(json!({"acquired": false}));
                }
                state.lease = Some(id);
                if let Some(worker) = &state.worker {
                    worker.cancel();
                }
                shared.changed.notify_all();
                let (mut state, _) = shared
                    .changed
                    .wait_timeout_while(state, RETRY_DELAY, |state| state.worker.is_some())
                    .unwrap();
                let acquired = state.worker.is_none() && state.lease == Some(id);
                if !acquired && state.lease == Some(id) {
                    state.lease = None;
                    shared.changed.notify_all();
                }
                return Ok(json!({"acquired": acquired}));
            }
            _ => return Err("unsupported"),
        }
        Ok(shared.view())
    }
}

fn persist(dir: &Path, settings: Settings) -> Result<()> {
    fs::create_dir_all(dir).map_err(|_| "native_failure")?;
    let temporary = dir.join("linux-listener.tmp");
    let bytes = serde_json::to_vec(&settings).map_err(|_| "native_failure")?;
    fs::write(&temporary, bytes).map_err(|_| "native_failure")?;
    fs::rename(temporary, dir.join(SETTINGS_FILE)).map_err(|_| "native_failure")
}

fn worker_loop(shared: Arc<Shared>) {
    let http = reqwest::Client::builder()
        .redirect(reqwest::redirect::Policy::none())
        .connect_timeout(Duration::from_secs(5))
        .read_timeout(Duration::from_secs(120))
        .build()
        .map_err(|_| "backend_unavailable");
    loop {
        let (cancel, diagnostic) = {
            let mut state = shared.state.lock().unwrap();
            while !state.exiting && (!state.settings.enabled || state.lease.is_some()) {
                let status = if state.lease.is_some() {
                    "manual_audio"
                } else {
                    "disabled"
                };
                if state.status != status {
                    drop(state);
                    shared.publish(status);
                    state = shared.state.lock().unwrap();
                } else {
                    state = shared.changed.wait(state).unwrap();
                }
            }
            if state.exiting {
                return;
            }
            let cancel = CancellationToken::new();
            state.worker = Some(cancel.clone());
            (cancel, state.settings.diagnostic)
        };
        let outcome = http
            .as_ref()
            .map_err(|error| *error)
            .and_then(|http| cycle(&shared, http, &cancel, diagnostic));
        {
            let mut state = shared.state.lock().unwrap();
            state.worker = None;
            shared.changed.notify_all();
            if cancel.is_cancelled() || state.exiting {
                continue;
            }
        }
        let delay = match outcome {
            Ok(()) if diagnostic => Some(DIAGNOSTIC_NOTICE),
            Ok(()) => None,
            Err(error) => {
                shared.publish(error);
                Some(RETRY_DELAY)
            }
        };
        if let Some(delay) = delay {
            let state = shared.state.lock().unwrap();
            if !state.exiting && state.settings.enabled && state.lease.is_none() {
                drop(shared.changed.wait_timeout(state, delay).unwrap());
            }
        }
    }
}

fn cycle(
    shared: &Arc<Shared>,
    http: &reqwest::Client,
    cancel: &CancellationToken,
    diagnostic: bool,
) -> Result<()> {
    shared.publish("starting");
    let mut backend = if diagnostic {
        None
    } else {
        Some(Backend::open(&shared.app, http, cancel)?)
    };
    let mut detector = Detector::open(&shared.dir)?;
    let mut input = Input::open()?;
    let mut background = Background::default();
    let (confidence, read_started, read_returned, detector_started, observed) = loop {
        let read_started = Instant::now();
        let samples = loop {
            if let Some(samples) = input.read(cancel)? {
                break samples;
            }
        };
        let read_returned = Instant::now();
        shared.publish("listening");
        background.push(&samples);
        let detector_started = Instant::now();
        if let Some(score) = detector.accept(&samples)? {
            break (
                score,
                read_started,
                read_returned,
                detector_started,
                Instant::now(),
            );
        }
    };
    if diagnostic {
        shared.publish("diagnostic_wake");
        return Ok(());
    }

    let session = Uuid::new_v4();
    let backend = backend.as_mut().ok_or("backend_unavailable")?;
    let now = Instant::now();
    let detected = now
        .checked_sub(CAPTURE_BLOCK * queued_blocks(&input) as u32)
        .unwrap_or(now);
    let mut wake = WakeAttempt::new(
        detected,
        observed,
        read_started,
        read_returned,
        detector_started,
        BLOCK,
    );
    wake.mark("claim_started", Instant::now());
    let claim = backend.claim_marked(
        session,
        detected,
        confidence,
        background.snr(),
        &mut |stage, at| wake.mark(stage, at),
    );
    wake.mark("claim_finished", Instant::now());
    wake.coordinator = claim.ok().and_then(|claim| claim.coordinator);
    if !claim.is_ok_and(|claim| claim.granted) {
        shared
            .wake_history
            .record(wake, claim_skip_outcome(claim.err(), false), None);
        return claim.map(|_| ());
    }
    wake.mark("activation_authorized", Instant::now());
    if cancel.is_cancelled() {
        shared.wake_history.record(wake, "cancelled", None);
        return Err("cancelled");
    }
    wake.mark("cue_enqueued", Instant::now());
    let (cue, effects) = cue_with_effects(
        cancel,
        |submitted| play_cue(cancel, |stage, at| wake.mark(stage, at), || submitted()),
        || {
            drop(detector);
            let released = Instant::now();
            let generation = shared.publish("capturing");
            let published = Instant::now();
            let _ = shared.app.emit_to(
                "main",
                "aegis-linux-voice-conversation",
                json!({"conversationId": null}),
            );
            (generation, [released, published, Instant::now()])
        },
    );
    let generation = effects.map(|(generation, marks)| {
        for (name, at) in [
            "detector_released",
            "capture_state_published",
            "conversation_event_emitted",
        ]
        .into_iter()
        .zip(marks)
        {
            wake.mark(name, at);
        }
        generation
    });
    shared.wake_history.record_cue(wake, cue);
    cue?;
    let generation = generation.ok_or("cue_not_submitted")?;
    converse(
        shared, input, backend, cancel, session, background, generation,
    )
}

fn converse(
    shared: &Arc<Shared>,
    mut input: Input,
    backend: &mut Backend,
    cancel: &CancellationToken,
    session: Uuid,
    background: Background,
    mut generation: u64,
) -> Result<()> {
    let mut destination = None;
    let mut first = true;
    loop {
        let mut turn = TurnRecorder::new(
            &shared.wake_history,
            cancel,
            if first { "after_cue" } else { "continuation" },
        );
        let status = if first { "capturing" } else { "continuation" };
        let mut endpoint = Endpoint::new(background.noise(), if first { 6 } else { 2 })
            .prefer_near_speech(background.sustained_speech_floor());
        if first {
            let queued = queued_blocks(&input);
            turn.queued_at_cue = Some(queued);
            endpoint.after_cue(queued);
        }
        let mut waveform = Waveform::default();
        let samples = loop {
            let Some(block) = input.read(cancel)? else {
                continue;
            };
            if let Some(levels) = waveform.push(&block, true, Instant::now(), queued_blocks(&input))
            {
                let _ = shared.app.emit_to(
                    "main",
                    "aegis-linux-voice-waveform",
                    json!({"status": status, "generation": generation, "levels": levels.as_slice()}),
                );
            }
            match endpoint.push(&block) {
                Capture::More => {}
                Capture::Empty => {
                    turn.outcome = Some("empty");
                    return Ok(());
                }
                Capture::Complete(audio) => {
                    turn.mark("endpoint_detected", Instant::now());
                    break audio;
                }
            }
        };
        turn.trailing = Some(endpoint.trailing_silence_frames());
        turn.blocks_before_speech = endpoint.blocks_before_speech();
        turn.captured_blocks = samples.len() / BLOCK;
        // Stop capture while speaking so the assistant cannot trigger its own listener.
        drop(input);
        turn.mark("capture_released", Instant::now());
        shared.publish("processing");
        turn.mark("processing_published", Instant::now());
        let playback_stop = CancellationToken::new();
        let observe: TurnObserver<'_> = &|stage: &'static str, at: Instant| turn.mark(stage, at);
        let (report, facts) = backend.run_controlled_turn_marked(
            VoiceTurnRequest {
                session,
                destination,
                samples: &samples,
                legacy_interruption: None,
                replacement: None,
                inspection: &TurnInspection::new(destination),
                playback_stop: &playback_stop,
            },
            |conversation| {
                let _ = shared.app.emit_to(
                    "main",
                    "aegis-linux-voice-conversation",
                    json!({"conversationId": conversation}),
                );
            },
            |event| {
                let _ = shared
                    .app
                    .emit_to("main", "aegis-linux-voice-chat-stream", event);
            },
            || {
                let mut output = Output::open()?;
                let watcher = shared.clone();
                output.watch_volume(playback_stop.clone(), move |event| {
                    watcher.publish(match event {
                        HoldEvent::Held => "volume_held",
                        HoldEvent::Released => "speaking",
                        HoldEvent::GaveUp => "processing",
                    });
                });
                shared.publish("speaking");
                turn.mark("speaking_published", Instant::now());
                Ok(output)
            },
            Some(observe),
        );
        turn.path = Some(TurnPath {
            first_useful_frame: facts.first_useful_frame,
            first_segment_sequence: facts.first_final_sequence,
            stt_provider_route: provider_route(facts.stt_route),
        });
        let reply = match report.result {
            Ok(reply) => reply,
            Err(error) => {
                turn.outcome = Some(turn_outcome(Err(error)));
                return Err(error);
            }
        };
        turn.outcome = Some(turn_outcome(Ok(reply.ignored)));
        if reply.ignored || !reply.continuation {
            return Ok(());
        }
        destination = Some(
            report
                .conversation
                .or(destination)
                .ok_or("backend_response")?,
        );
        // The turn ends before the next capture opens its input.
        drop(turn);
        input = Input::open()?;
        generation = shared.publish("continuation");
        first = false;
    }
}

/// Runs the cue effects exactly once: from the cue's submitted callback, or after a cue
/// that failed before submitting, unless the session was cancelled.
fn cue_with_effects<T>(
    cancel: &CancellationToken,
    play: impl FnOnce(&mut dyn FnMut()) -> Result<()>,
    effects: impl FnOnce() -> T,
) -> (Result<()>, Option<T>) {
    let mut effects = Some(effects);
    let mut done = None;
    let cue = play(&mut || {
        if let Some(run) = effects.take() {
            done = Some(run());
        }
    });
    if cue.is_err() && !cancel.is_cancelled() {
        if let Some(run) = effects.take() {
            done = Some(run());
        }
    }
    (cue, done)
}

fn queued_blocks(input: &Input) -> usize {
    (input.pending() / BLOCK).min(125)
}

fn provider_route(route: SttRoute) -> &'static str {
    match route {
        SttRoute::Primary => "primary",
        SttRoute::Fallback => "fallback",
        SttRoute::Unknown => "unknown",
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    type Log = std::cell::RefCell<Vec<&'static str>>;

    #[test]
    fn cue_effects_run_once_after_pcm_submission_on_success() {
        let log = Log::new(Vec::new());
        let (cue, done) = cue_with_effects(
            &CancellationToken::new(),
            |submitted| {
                log.borrow_mut().push("pcm_submitted");
                submitted();
                log.borrow_mut().push("cue_returned");
                Ok(())
            },
            || log.borrow_mut().push("effects"),
        );
        assert_eq!(cue, Ok(()));
        assert!(done.is_some());
        assert_eq!(*log.borrow(), ["pcm_submitted", "effects", "cue_returned"]);
    }

    #[test]
    fn cue_failure_before_submission_runs_effects_once_after_the_error() {
        let log = Log::new(Vec::new());
        let (cue, done) = cue_with_effects(
            &CancellationToken::new(),
            |_submitted| {
                log.borrow_mut().push("cue_failed");
                Err("output_unavailable")
            },
            || log.borrow_mut().push("effects"),
        );
        assert_eq!(cue, Err("output_unavailable"));
        assert!(done.is_some());
        assert_eq!(*log.borrow(), ["cue_failed", "effects"]);
    }

    #[test]
    fn cancelled_cue_failure_before_submission_runs_no_effects() {
        let log = Log::new(Vec::new());
        let cancel = CancellationToken::new();
        cancel.cancel();
        let (cue, done) = cue_with_effects(
            &cancel,
            |_submitted| {
                log.borrow_mut().push("cue_failed");
                Err("write_failed")
            },
            || log.borrow_mut().push("effects"),
        );
        assert_eq!(cue, Err("write_failed"));
        assert!(done.is_none());
        assert_eq!(*log.borrow(), ["cue_failed"]);
    }

    #[test]
    fn cue_failure_after_submission_runs_effects_once_during_the_cue() {
        let log = Log::new(Vec::new());
        let (cue, done) = cue_with_effects(
            &CancellationToken::new(),
            |submitted| {
                log.borrow_mut().push("pcm_submitted");
                submitted();
                log.borrow_mut().push("cue_failed");
                Err("write_failed")
            },
            || log.borrow_mut().push("effects"),
        );
        assert_eq!(cue, Err("write_failed"));
        assert!(done.is_some());
        assert_eq!(
            *log.borrow(),
            ["pcm_submitted", "effects", "cue_failed"]
        );
    }
}
