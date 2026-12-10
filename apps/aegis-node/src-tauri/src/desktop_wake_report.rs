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

const RETAINED_ATTEMPTS: usize = 24;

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

#[derive(Default)]
pub(crate) struct WakeHistory(Mutex<VecDeque<WakeEntry>>);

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
        json!({
            "schema": 2,
            "platform": platform,
            "appVersion": version,
            "detector": "aegis_open_v2",
            "captureSampleRate": 16000,
            "wakeActivations": attempts,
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
}
