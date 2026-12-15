//! Bounded per-attempt diagnostics shared by Windows and Fedora.
use chrono::{SecondsFormat, Utc};
use reqwest::header::HeaderMap;
use serde::Serialize;
use serde_json::{json, Value};
use std::{
    collections::{BTreeMap, VecDeque},
    sync::Mutex,
    time::{Duration, Instant},
};
use tokio_util::sync::CancellationToken;

const RETAINED_ATTEMPTS: usize = 24;
const RETAINED_TURNS: usize = 24;
const MAX_TURN_MARKS: usize = 32;
/// Spans between two turn marks: (exported name, start mark, end mark). Names
/// that also exist on Android keep the Android meaning; the others differ on purpose.
const TURN_SPANS: &[(&str, &str, &str)] = &[
    (
        "stt_request_to_response",
        "stt_request_started",
        "stt_response_received",
    ),
    (
        "capture_released_to_stt_request",
        "capture_released",
        "stt_request_started",
    ),
    (
        "stt_response_to_chat_request",
        "stt_response_received",
        "chat_request_started",
    ),
    (
        "chat_headers",
        "chat_request_started",
        "chat_headers_received",
    ),
    (
        "first_final_segment",
        "chat_request_started",
        "first_final_segment_received",
    ),
    (
        "first_segment_to_tts_request",
        "first_final_segment_received",
        "tts_request_started",
    ),
    ("tts_first_byte", "tts_request_started", "tts_first_byte"),
    (
        "tts_first_pcm_available",
        "tts_request_started",
        "tts_first_pcm_available",
    ),
    (
        "tts_first_useful_pcm_available",
        "tts_request_started",
        "tts_first_useful_pcm_available",
    ),
    (
        "tts_first_useful_pcm_delivered",
        "tts_request_started",
        "first_useful_pcm_written",
    ),
    ("output_open", "output_open_started", "output_opened"),
    (
        "endpoint_to_capture_released",
        "endpoint_detected",
        "capture_released",
    ),
    (
        "endpoint_to_first_useful_pcm_delivered",
        "endpoint_detected",
        "first_useful_pcm_written",
    ),
];

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct CoordinatorTiming {
    server_election_ms: u64,
    outside_server_election_ms: u64,
    #[serde(skip_serializing_if = "Option::is_none")]
    server_authentication_ms: Option<u64>,
}

impl CoordinatorTiming {
    pub(crate) fn from_headers(headers: &HeaderMap, round_trip: Duration) -> Option<Self> {
        let read = |name: &'static str| {
            let values = headers.get_all(name);
            let mut values = values.iter();
            let value = values.next()?.to_str().ok()?;
            if values.next().is_some() || !value.bytes().all(|b| b.is_ascii_digit()) {
                return None;
            }
            value.parse::<u64>().ok()
        };
        let server_election_ms = read("x-aegis-election-wait-ms")?;
        let outside_server_election_ms =
            (round_trip.as_millis() as u64).checked_sub(server_election_ms)?;
        Some(Self {
            server_election_ms,
            outside_server_election_ms,
            server_authentication_ms: read("x-aegis-node-auth-ms")
                .filter(|&ms| ms <= outside_server_election_ms),
        })
    }
}

pub(crate) struct WakeAttempt {
    origin: Instant,
    observed_at: String,
    read_samples: usize,
    marks: Vec<(&'static str, Instant)>,
    pub(crate) coordinator: Option<CoordinatorTiming>,
}

impl WakeAttempt {
    pub(crate) fn new(
        decision: Instant,
        observed: Instant,
        read_started: Instant,
        read_returned: Instant,
        detector_started: Instant,
        read_samples: usize,
    ) -> Self {
        let mut attempt = Self {
            origin: decision,
            observed_at: Utc::now().to_rfc3339_opts(SecondsFormat::Millis, true),
            read_samples,
            marks: Vec::with_capacity(16),
            coordinator: None,
        };
        attempt.mark("candidate_read_started", read_started);
        attempt.mark("candidate_read_returned", read_returned);
        attempt.mark("detector_started", detector_started);
        attempt.mark("primary_candidate_observed", observed);
        attempt
    }

    pub(crate) fn mark(&mut self, name: &'static str, at: Instant) {
        self.marks.push((name, at));
    }

    fn report(
        &self,
        version: &str,
        outcome: &'static str,
        cue_result: Option<&'static str>,
    ) -> Value {
        let mut offsets = BTreeMap::new();
        for &(name, at) in &self.marks {
            let offset = if at >= self.origin {
                at.duration_since(self.origin).as_millis() as i64
            } else {
                -(self.origin.duration_since(at).as_millis() as i64)
            };
            offsets.entry(name).or_insert(offset);
        }
        let mut report = json!({
            "appVersion": version,
            "candidateObservedAt": self.observed_at,
            "candidateReadSamples": self.read_samples,
            "candidateOffsetSamples": self.read_samples,
            "offsetBasis": "desktop_detector_observation_minus_pending_capture_blocks",
            "offsetsMs": offsets,
            "outcome": outcome,
        });
        if let Some(timing) = self.coordinator {
            report["coordinator"] = json!(timing);
        }
        if let Some(result) = cue_result {
            report["cueResult"] = json!(result);
        }
        report
    }
}

/// Empty captures are counted here instead of entering the turn ring.
#[derive(Clone, Copy, Default)]
struct EmptyTurns {
    after_cue: u64,
    continuation: u64,
}

#[derive(Default)]
pub(crate) struct WakeHistory(
    Mutex<VecDeque<WakeEntry>>,
    Mutex<VecDeque<Value>>,
    Mutex<EmptyTurns>,
);

struct WakeEntry {
    attempt: WakeAttempt,
    outcome: &'static str,
    cue_result: Option<&'static str>,
}

impl WakeHistory {
    pub(crate) fn record(
        &self,
        attempt: WakeAttempt,
        outcome: &'static str,
        cue_result: Option<&'static str>,
    ) {
        let mut entries = self.0.lock().unwrap();
        if entries.len() == RETAINED_ATTEMPTS {
            entries.pop_front();
        }
        entries.push_back(WakeEntry {
            attempt,
            outcome,
            cue_result,
        });
    }

    fn record_turn(&self, turn: Value) {
        let mut turns = self.1.lock().unwrap();
        if turns.len() == RETAINED_TURNS {
            turns.pop_front();
        }
        turns.push_back(turn);
    }

    fn count_empty(&self, kind: &str) {
        let mut empty = self.2.lock().unwrap();
        if kind == "after_cue" {
            empty.after_cue += 1;
        } else {
            empty.continuation += 1;
        }
    }

    pub(crate) fn export(&self, platform: &str, version: &str) -> Value {
        let entries = self.0.lock().unwrap();
        let attempts: Vec<_> = entries
            .iter()
            .map(|entry| {
                entry
                    .attempt
                    .report(version, entry.outcome, entry.cue_result)
            })
            .collect();
        let turns: Vec<_> = self.1.lock().unwrap().iter().cloned().collect();
        let empty = *self.2.lock().unwrap();
        json!({
            "schema": 2,
            "platform": platform,
            "appVersion": version,
            "detector": "aegis_open_v2",
            "captureSampleRate": 16000,
            "wakeActivations": attempts,
            "turnActivations": turns,
            "turnCounters": {
                "emptyAfterCue": empty.after_cue,
                "emptyContinuation": empty.continuation,
            },
        })
    }

    pub(crate) fn record_cue(&self, attempt: WakeAttempt, result: Result<(), &'static str>) {
        let outcome = match result {
            Ok(()) => "completed",
            Err("cancelled") => "cancelled",
            Err(_) => "failed",
        };
        self.record(attempt, "activation_requested", Some(outcome));
    }
}

pub(crate) fn claim_skip_outcome(error: Option<&str>, cancelled: bool) -> &'static str {
    match (cancelled, error) {
        (true, _) | (_, Some("cancelled")) => "cancelled",
        (_, Some("election_timeout")) => "timed_out",
        (_, Some(_)) => "coordinator_unavailable",
        (_, None) => "suppressed",
    }
}

/// Outcome of one answer-path turn from its reply: `Ok(ignored)` or the backend error.
pub(crate) fn turn_outcome(reply: Result<bool, &'static str>) -> &'static str {
    match reply {
        Ok(true) => "ignored",
        Ok(false) => "played",
        Err("cancelled") => "cancelled",
        Err(_) => "failed",
    }
}

/// Closed-set facts of a turn, copied from the backend's first-occurrence facts.
#[derive(Clone, Copy)]
pub(crate) struct TurnPath {
    pub first_useful_frame: Option<u64>,
    pub first_segment_sequence: Option<usize>,
    pub stt_provider_route: &'static str,
}

/// Writes one turn record when dropped, so every exit path yields exactly one
/// record, and only this turn's marks can ever reach it. Marks are taken by
/// the answer path only; the passive wake-word loop never touches a recorder.
pub(crate) struct TurnRecorder<'a> {
    history: &'a WakeHistory,
    cancel: CancellationToken,
    kind: &'static str,
    marks: Mutex<Vec<(&'static str, Instant)>>,
    pub outcome: Option<&'static str>,
    pub trailing: Option<usize>,
    pub captured_blocks: usize,
    pub path: Option<TurnPath>,
    pub output_early_opened: bool,
    /// Blocks queued at the cue; only the first turn of a wake has them.
    pub queued_at_cue: Option<usize>,
    pub blocks_before_speech: Option<usize>,
}

impl<'a> TurnRecorder<'a> {
    pub fn new(history: &'a WakeHistory, cancel: &CancellationToken, kind: &'static str) -> Self {
        Self {
            history,
            cancel: cancel.clone(),
            kind,
            marks: Mutex::new(Vec::with_capacity(MAX_TURN_MARKS)),
            outcome: None,
            trailing: None,
            captured_blocks: 0,
            path: None,
            output_early_opened: false,
            queued_at_cue: None,
            blocks_before_speech: None,
        }
    }

    /// Keeps the first instant of each name; the cap bounds memory per turn.
    pub fn mark(&self, name: &'static str, at: Instant) {
        let mut marks = self.marks.lock().unwrap();
        if marks.len() < MAX_TURN_MARKS && marks.iter().all(|(stage, _)| *stage != name) {
            marks.push((name, at));
        }
    }
}

impl Drop for TurnRecorder<'_> {
    fn drop(&mut self) {
        let outcome = self.outcome.unwrap_or(if self.cancel.is_cancelled() {
            "cancelled"
        } else {
            "failed"
        });
        if outcome == "empty" {
            // Empty captures are counted, not retained, so they cannot crowd out played turns.
            self.history.count_empty(self.kind);
            return;
        }
        let mut marks = std::mem::take(self.marks.get_mut().unwrap());
        marks.push(("turn_finished", Instant::now()));
        let mut report = turn_report(
            self.kind,
            outcome,
            self.path,
            self.trailing,
            self.captured_blocks,
            &marks,
        );
        report["outputEarlyOpened"] = json!(self.output_early_opened);
        report["queuedBlocksAtCue"] = json!(self.queued_at_cue);
        report["blocksBeforeSpeechEstimate"] = json!(self.blocks_before_speech);
        self.history.record_turn(report);
    }
}

fn turn_durations(
    marks: &[(&str, Instant)],
    trailing: Option<usize>,
) -> BTreeMap<&'static str, u64> {
    let at = |name: &str| {
        marks
            .iter()
            .find(|(stage, _)| *stage == name)
            .map(|(_, instant)| *instant)
    };
    let mut durations = BTreeMap::new();
    for &(name, start, end) in TURN_SPANS {
        if let (Some(start), Some(end)) = (at(start), at(end)) {
            if end >= start {
                durations.insert(name, (end - start).as_millis() as u64);
            }
        }
    }
    if let Some(frames) = trailing {
        // Each capture block is 20 ms; the endpoint closed after this many silent blocks.
        let estimate = frames as u64 * 20;
        durations.insert("vad_endpoint_estimate", estimate);
        if let Some(tail) = durations
            .get("endpoint_to_first_useful_pcm_delivered")
            .copied()
        {
            durations.insert(
                "vad_frame_to_first_useful_pcm_delivered_estimate",
                estimate + tail,
            );
        }
    }
    durations
}

fn turn_report(
    kind: &'static str,
    outcome: &'static str,
    path: Option<TurnPath>,
    trailing: Option<usize>,
    captured_blocks: usize,
    marks: &[(&str, Instant)],
) -> Value {
    // Without a request the turn never reached speech-to-text, so no route was used.
    let stt_route = if marks
        .iter()
        .any(|(stage, _)| *stage == "stt_request_started")
    {
        "batch_direct"
    } else {
        "not_requested"
    };
    json!({
        "outcome": outcome,
        "kind": kind,
        "sttRoute": stt_route,
        "sttProviderRoute": path.map_or("unknown", |path| path.stt_provider_route),
        "clock": "monotonic",
        "firstUsefulPcmFrame": path.and_then(|path| path.first_useful_frame),
        "firstUsefulPcmThreshold": 64,
        "firstSegmentSequence": path.and_then(|path| path.first_segment_sequence),
        "endpointSilenceFrames": trailing,
        "capturedBlocks": captured_blocks,
        "durationsMs": turn_durations(marks, trailing),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn export_keeps_the_latest_attempts_and_omits_unobserved_phases() {
        let history = WakeHistory::default();
        let at = Instant::now();
        for count in 0..30 {
            let mut wake = WakeAttempt::new(
                at,
                at + Duration::from_millis(2),
                at - Duration::from_millis(19),
                at + Duration::from_millis(1),
                at + Duration::from_millis(1),
                count,
            );
            wake.mark("claim_finished", at + Duration::from_millis(80));
            history.record(wake, "suppressed", None);
        }
        let report = history.export("linux", "0.10.0-test");
        let rows = report["wakeActivations"].as_array().unwrap();
        assert_eq!(rows.len(), 24);
        assert_eq!(rows[0]["candidateReadSamples"], 6);
        assert_eq!(rows[23]["appVersion"], "0.10.0-test");
        assert_eq!(rows[23]["outcome"], "suppressed");
        assert_eq!(rows[23]["offsetsMs"]["candidate_read_started"], -19);
        assert_eq!(rows[23]["offsetsMs"]["claim_finished"], 80);
        assert!(rows[23].get("cueResult").is_none());
        assert!(rows[23].get("coordinator").is_none());
        assert!(rows[23]["offsetsMs"].get("cue_pcm_submitted").is_none());
    }

    #[test]
    fn server_timing_rejects_bad_headers_and_never_overstates_round_trip() {
        let mut headers = HeaderMap::new();
        let round_trip = Duration::from_millis(180);
        assert_eq!(CoordinatorTiming::from_headers(&headers, round_trip), None);
        headers.insert("x-aegis-election-wait-ms", "181".parse().unwrap());
        assert_eq!(CoordinatorTiming::from_headers(&headers, round_trip), None);
        headers.insert("x-aegis-election-wait-ms", "180".parse().unwrap());
        headers.insert("x-aegis-node-auth-ms", "3".parse().unwrap());
        let timing = CoordinatorTiming::from_headers(&headers, round_trip).unwrap();
        assert_eq!(timing.outside_server_election_ms, 0);
        assert_eq!(timing.server_authentication_ms, None);
        headers.insert("x-aegis-election-wait-ms", "2".parse().unwrap());
        let timing = CoordinatorTiming::from_headers(&headers, round_trip).unwrap();
        assert_eq!(timing.outside_server_election_ms, 178);
        assert_eq!(timing.server_authentication_ms, Some(3));
        headers.append("x-aegis-election-wait-ms", "1".parse().unwrap());
        assert_eq!(CoordinatorTiming::from_headers(&headers, round_trip), None);
    }

    fn scripted(at: Instant, marks: &[(&'static str, u64)]) -> Vec<(&'static str, Instant)> {
        marks
            .iter()
            .map(|&(name, ms)| (name, at + Duration::from_millis(ms)))
            .collect()
    }

    #[test]
    fn turn_spans_omit_missing_and_reversed_marks() {
        let at = Instant::now();
        let marks = scripted(
            at,
            &[
                ("endpoint_detected", 0),
                ("capture_released", 10),
                ("stt_request_started", 12),
                ("stt_response_received", 100),
                ("chat_request_started", 90), // before the response: reversed, omitted
                ("chat_headers_received", 150),
                ("first_final_segment_received", 120),
                ("tts_request_started", 160),
                ("first_useful_pcm_written", 200),
            ],
        );
        let durations = turn_durations(&marks, Some(70));
        let expected: BTreeMap<&str, u64> = [
            ("endpoint_to_capture_released", 10),
            ("capture_released_to_stt_request", 2),
            ("stt_request_to_response", 88),
            ("chat_headers", 60),
            ("first_final_segment", 30),
            ("first_segment_to_tts_request", 40),
            ("tts_first_useful_pcm_delivered", 40),
            ("endpoint_to_first_useful_pcm_delivered", 200),
            ("vad_endpoint_estimate", 1400),
            ("vad_frame_to_first_useful_pcm_delivered_estimate", 1600),
        ]
        .into_iter()
        .collect();
        assert_eq!(durations, expected);
        // Without a closed endpoint there is no trailing estimate at all.
        let open = turn_durations(&marks, None);
        assert!(!open.contains_key("vad_endpoint_estimate"));
        assert!(!open.contains_key("vad_frame_to_first_useful_pcm_delivered_estimate"));
    }

    #[test]
    fn turn_outcomes_map_from_reply_and_error() {
        assert_eq!(turn_outcome(Ok(true)), "ignored");
        assert_eq!(turn_outcome(Ok(false)), "played");
        assert_eq!(turn_outcome(Err("cancelled")), "cancelled");
        assert_eq!(turn_outcome(Err("backend_response")), "failed");
    }

    #[test]
    fn turn_record_is_written_once_and_the_ring_keeps_24() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        for count in 0..30 {
            let mut turn = TurnRecorder::new(&history, &cancel, "continuation");
            turn.outcome = Some("played");
            turn.captured_blocks = count;
            turn.mark("endpoint_detected", Instant::now());
            drop(turn);
        }
        let report = history.export("linux", "0.10.0-test");
        let rows = report["turnActivations"].as_array().unwrap();
        assert_eq!(rows.len(), 24);
        assert_eq!(rows[0]["capturedBlocks"], 6);
        assert_eq!(rows[23]["capturedBlocks"], 29);
    }

    #[test]
    fn cancelled_or_failed_turns_still_write_one_record() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        let turn = TurnRecorder::new(&history, &cancel, "after_cue");
        cancel.cancel();
        drop(turn);
        let live = CancellationToken::new();
        let turn = TurnRecorder::new(&history, &live, "after_cue");
        drop(turn);
        let report = history.export("linux", "0.10.0-test");
        let rows = report["turnActivations"].as_array().unwrap();
        assert_eq!(rows.len(), 2);
        assert_eq!(rows[0]["outcome"], "cancelled");
        assert_eq!(rows[1]["outcome"], "failed");
    }

    #[test]
    fn turn_record_reports_whether_the_output_opened_early() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        let mut turn = TurnRecorder::new(&history, &cancel, "after_cue");
        turn.output_early_opened = true;
        drop(turn);
        drop(TurnRecorder::new(&history, &cancel, "after_cue"));
        let report = history.export("linux", "0.10.0-test");
        let rows = report["turnActivations"].as_array().unwrap();
        assert_eq!(rows[0]["outputEarlyOpened"], true);
        assert_eq!(rows[1]["outputEarlyOpened"], false);
    }

    #[test]
    fn export_keeps_pre_existing_keys_and_adds_turns() {
        let history = WakeHistory::default();
        let report = history.export("linux", "0.10.0-test");
        let mut keys: Vec<_> = report.as_object().unwrap().keys().cloned().collect();
        keys.sort();
        assert_eq!(
            keys,
            [
                "appVersion",
                "captureSampleRate",
                "detector",
                "platform",
                "schema",
                "turnActivations",
                "turnCounters",
                "wakeActivations"
            ]
        );
        assert_eq!(report["schema"], 2);
        assert_eq!(report["platform"], "linux");
        assert_eq!(report["appVersion"], "0.10.0-test");
        assert_eq!(report["detector"], "aegis_open_v2");
        assert_eq!(report["captureSampleRate"], 16000);
        assert_eq!(report["wakeActivations"], json!([]));
        assert_eq!(report["turnActivations"], json!([]));
        assert_eq!(
            report["turnCounters"],
            json!({"emptyAfterCue": 0, "emptyContinuation": 0})
        );
    }

    #[test]
    fn empty_turns_are_counted_and_never_enter_the_ring() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        let mut played = TurnRecorder::new(&history, &cancel, "after_cue");
        played.outcome = Some("played");
        drop(played);
        let before = history.export("linux", "0.10.0-test")["turnActivations"].clone();
        for count in 0..30 {
            let kind = if count % 3 == 0 {
                "after_cue"
            } else {
                "continuation"
            };
            let mut empty = TurnRecorder::new(&history, &cancel, kind);
            empty.outcome = Some("empty");
            drop(empty);
        }
        let report = history.export("linux", "0.10.0-test");
        assert_eq!(report["turnActivations"], before);
        assert_eq!(
            report["turnCounters"],
            json!({"emptyAfterCue": 10, "emptyContinuation": 20})
        );
        let mut later = TurnRecorder::new(&history, &cancel, "continuation");
        later.outcome = Some("played");
        drop(later);
        let report = history.export("linux", "0.10.0-test");
        let rows = report["turnActivations"].as_array().unwrap();
        assert_eq!(rows.len(), 2);
        assert_eq!(rows[1]["outcome"], "played");
        assert_eq!(report["turnCounters"]["emptyAfterCue"], 10);
    }

    #[test]
    fn stt_route_is_named_only_when_a_request_was_started() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        let mut cancelled = TurnRecorder::new(&history, &cancel, "after_cue");
        cancelled.outcome = Some("cancelled");
        cancelled.mark("endpoint_detected", Instant::now());
        drop(cancelled);
        let mut sent = TurnRecorder::new(&history, &cancel, "after_cue");
        sent.outcome = Some("played");
        sent.mark("stt_request_started", Instant::now());
        drop(sent);
        let report = history.export("linux", "0.10.0-test");
        let rows = report["turnActivations"].as_array().unwrap();
        assert_eq!(rows[0]["sttRoute"], "not_requested");
        assert_eq!(rows[1]["sttRoute"], "batch_direct");
    }

    #[test]
    fn queued_blocks_and_speech_onset_are_recorded_per_turn() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        let mut first = TurnRecorder::new(&history, &cancel, "after_cue");
        first.outcome = Some("played");
        first.queued_at_cue = Some(4);
        first.blocks_before_speech = Some(250);
        drop(first);
        let mut continuation = TurnRecorder::new(&history, &cancel, "continuation");
        continuation.outcome = Some("played");
        continuation.blocks_before_speech = Some(7);
        drop(continuation);
        let report = history.export("linux", "0.10.0-test");
        let rows = report["turnActivations"].as_array().unwrap();
        assert_eq!(rows[0]["queuedBlocksAtCue"], 4);
        assert_eq!(rows[0]["blocksBeforeSpeechEstimate"], 250);
        assert!(rows[1]["queuedBlocksAtCue"].is_null());
        assert_eq!(rows[1]["blocksBeforeSpeechEstimate"], 7);
    }

    #[test]
    fn turn_records_hold_only_closed_tokens_and_numbers() {
        let history = WakeHistory::default();
        let cancel = CancellationToken::new();
        let mut turn = TurnRecorder::new(&history, &cancel, "after_cue");
        turn.outcome = Some("played");
        turn.trailing = Some(70);
        turn.captured_blocks = 90;
        turn.queued_at_cue = Some(3);
        turn.blocks_before_speech = Some(120);
        turn.path = Some(TurnPath {
            first_useful_frame: Some(4_800),
            first_segment_sequence: Some(0),
            stt_provider_route: "primary",
        });
        turn.mark("endpoint_detected", Instant::now());
        turn.mark("stt_request_started", Instant::now());
        drop(turn);
        let report = history.export("linux", "0.10.0-test");
        let row = &report["turnActivations"][0];
        // Every string value is a closed token; the record has no field for text or audio.
        for (key, value) in [
            ("outcome", "played"),
            ("kind", "after_cue"),
            ("sttRoute", "batch_direct"),
            ("sttProviderRoute", "primary"),
            ("clock", "monotonic"),
        ] {
            assert_eq!(row[key], value);
        }
        let keys: Vec<_> = row
            .as_object()
            .unwrap()
            .keys()
            .map(String::as_str)
            .collect();
        assert_eq!(
            keys,
            [
                "blocksBeforeSpeechEstimate",
                "capturedBlocks",
                "clock",
                "durationsMs",
                "endpointSilenceFrames",
                "firstSegmentSequence",
                "firstUsefulPcmFrame",
                "firstUsefulPcmThreshold",
                "kind",
                "outcome",
                "outputEarlyOpened",
                "queuedBlocksAtCue",
                "sttProviderRoute",
                "sttRoute",
            ]
        );
        assert_eq!(row["queuedBlocksAtCue"], 3);
        assert_eq!(row["blocksBeforeSpeechEstimate"], 120);
        assert_eq!(row["sttRoute"], "batch_direct");
        assert_eq!(row["endpointSilenceFrames"], 70);
        assert_eq!(row["firstUsefulPcmThreshold"], 64);
        assert_eq!(row["firstUsefulPcmFrame"], 4_800);
        // Only one mark was taken, so the sole span is the trailing estimate.
        assert_eq!(row["durationsMs"], json!({"vad_endpoint_estimate": 1400}));
    }
}
