// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! Windows and Fedora hands-free: hold her speech while the output volume reads zero.
//! Portable on purpose: the system readers live next to each audio backend.
use std::time::{Duration, Instant};

pub(crate) const POLL: Duration = Duration::from_millis(250);
/// Same limit as the phone: past it the reading ends and the answer stays in the chat.
pub(crate) const GIVE_UP: Duration = Duration::from_secs(45);

/// Muted counts as zero. An unreadable level is unknown, never zero.
pub(crate) fn zero_from_level(muted: Option<bool>, level: Option<f32>) -> Option<bool> {
    match (muted, level) {
        (Some(true), _) => Some(true),
        (_, Some(level)) if level.is_finite() => Some(level < 0.005),
        _ => None,
    }
}

/// Device and app session: any readable zero holds; all unreadable stays unknown.
// Fedora reads the sink only; the Windows reader combines device and session.
#[cfg_attr(not(windows), allow(dead_code))]
pub(crate) fn any_zero(reads: &[Option<bool>]) -> Option<bool> {
    if reads.contains(&Some(true)) {
        Some(true)
    } else if reads.contains(&Some(false)) {
        Some(false)
    } else {
        None
    }
}

/// `wpctl get-volume` prints "Volume: 0.40" and appends " [MUTED]" when muted.
#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
pub(crate) fn zero_from_wpctl(output: &[u8]) -> Option<bool> {
    let mut words = std::str::from_utf8(output).ok()?.split_ascii_whitespace();
    if words.next() != Some("Volume:") {
        return None;
    }
    let level = words.next()?.parse::<f32>().ok();
    zero_from_level(Some(words.next() == Some("[MUTED]")), level)
}

#[derive(Debug, PartialEq, Eq)]
pub(crate) enum HoldEvent {
    Held,
    Released,
    GaveUp,
}

/// One instance per answer. The first read holds on one zero; later polls need two.
#[derive(Default)]
pub(crate) struct VolumeHold {
    next_poll: Option<Instant>,
    sampled: bool,
    zero_reads: u8,
    held_since: Option<Instant>,
    gave_up: bool,
}

impl VolumeHold {
    #[cfg_attr(not(target_os = "linux"), allow(dead_code))]
    pub fn is_held(&self) -> bool {
        self.held_since.is_some()
    }

    #[cfg_attr(not(windows), allow(dead_code))]
    /// True once the hold gave up (the reading ended on zero volume).
    pub fn gave_up(&self) -> bool {
        self.gave_up
    }

    /// True when the caller should read the volume now.
    pub fn due(&mut self, now: Instant) -> bool {
        if self.gave_up || self.next_poll.is_some_and(|at| now < at) {
            return false;
        }
        self.next_poll = Some(now + POLL);
        true
    }

    #[cfg_attr(not(feature = "native-runtime"), allow(dead_code))]
    /// Like `sample`, but while his voice is being captured the reading is never ended under him:
    /// the give-up waits until the capture is over (a hold may still start or end meanwhile).
    pub fn sample_while(&mut self, capturing: bool, zero: Option<bool>, now: Instant) -> Option<HoldEvent> {
        if capturing
            && zero == Some(true)
            && self.held_since.is_some_and(|since| now.duration_since(since) >= GIVE_UP)
        {
            return None;
        }
        self.sample(zero, now)
    }

    /// An unreadable volume releases: behave as before this feature.
    pub fn sample(&mut self, zero: Option<bool>, now: Instant) -> Option<HoldEvent> {
        if self.gave_up {
            return None;
        }
        let first = !std::mem::replace(&mut self.sampled, true);
        if zero != Some(true) {
            self.zero_reads = 0;
            return self.held_since.take().map(|_| HoldEvent::Released);
        }
        self.zero_reads = self.zero_reads.saturating_add(1);
        match self.held_since {
            None if self.zero_reads >= (if first { 1 } else { 2 }) => {
                self.held_since = Some(now);
                Some(HoldEvent::Held)
            }
            Some(since) if now.duration_since(since) >= GIVE_UP => {
                self.held_since = None;
                self.gave_up = true;
                Some(HoldEvent::GaveUp)
            }
            _ => None,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn muted_or_zero_level_is_zero_and_unreadable_is_unknown() {
        assert_eq!(zero_from_level(Some(true), Some(0.8)), Some(true));
        assert_eq!(zero_from_level(Some(false), Some(0.0)), Some(true));
        assert_eq!(zero_from_level(Some(false), Some(0.02)), Some(false));
        assert_eq!(zero_from_level(Some(false), None), None);
        assert_eq!(zero_from_level(Some(false), Some(f32::NAN)), None);
        assert_eq!(zero_from_level(None, None), None);
        assert_eq!(zero_from_level(Some(true), None), Some(true));
    }

    #[test]
    fn device_or_session_zero_holds() {
        assert_eq!(any_zero(&[Some(false), Some(true)]), Some(true));
        assert_eq!(any_zero(&[Some(false), None]), Some(false));
        assert_eq!(any_zero(&[None, None]), None);
    }

    #[test]
    fn wpctl_output_is_parsed() {
        assert_eq!(zero_from_wpctl(b"Volume: 0.40\n"), Some(false));
        assert_eq!(zero_from_wpctl(b"Volume: 0.00\n"), Some(true));
        assert_eq!(zero_from_wpctl(b"Volume: 0.40 [MUTED]\n"), Some(true));
        assert_eq!(zero_from_wpctl(b"Volume: 1.00 [MUTED]"), Some(true));
        assert_eq!(zero_from_wpctl(b"Volume: loud"), None);
        assert_eq!(zero_from_wpctl(b"Could not connect"), None);
        assert_eq!(zero_from_wpctl(&[0xff, 0xfe]), None);
    }

    #[test]
    fn first_read_holds_later_reads_need_two_and_sound_releases() {
        let t0 = Instant::now();
        let mut hold = VolumeHold::default();
        assert_eq!(hold.sample(Some(true), t0), Some(HoldEvent::Held));
        assert!(hold.is_held());
        assert_eq!(hold.sample(Some(false), t0), Some(HoldEvent::Released));
        assert_eq!(hold.sample(Some(true), t0), None, "a single blip does not hold");
        assert_eq!(hold.sample(Some(true), t0), Some(HoldEvent::Held));
        assert_eq!(hold.sample(None, t0), Some(HoldEvent::Released), "unreadable behaves as today");
        assert!(!hold.is_held());
    }

    #[test]
    fn gives_up_once_after_the_limit_and_stays_done() {
        let t0 = Instant::now();
        let mut hold = VolumeHold::default();
        assert_eq!(hold.sample(Some(true), t0), Some(HoldEvent::Held));
        assert_eq!(hold.sample(Some(true), t0 + GIVE_UP - POLL), None);
        assert_eq!(hold.sample(Some(true), t0 + GIVE_UP), Some(HoldEvent::GaveUp));
        assert!(!hold.is_held());
        assert_eq!(hold.sample(Some(true), t0 + GIVE_UP * 2), None);
        assert!(!hold.due(t0 + GIVE_UP * 2));
    }

    #[test]
    fn never_gives_up_while_his_voice_is_being_captured() {
        let t0 = Instant::now();
        let mut hold = VolumeHold::default();
        assert_eq!(hold.sample_while(false, Some(true), t0), Some(HoldEvent::Held));
        // The limit passes in the middle of his sentence: the reading is not ended under him.
        assert_eq!(hold.sample_while(true, Some(true), t0 + GIVE_UP + POLL), None);
        assert!(hold.is_held());
        // Sound returning during the capture still releases.
        let mut other = VolumeHold::default();
        other.sample_while(false, Some(true), t0);
        assert_eq!(other.sample_while(true, Some(false), t0 + GIVE_UP), Some(HoldEvent::Released));
        // As soon as the capture ends, the give-up happens, once.
        assert_eq!(hold.sample_while(false, Some(true), t0 + GIVE_UP + POLL * 2), Some(HoldEvent::GaveUp));
        assert_eq!(hold.sample_while(false, Some(true), t0 + GIVE_UP * 3), None);
    }

    #[test]
    fn polls_every_quarter_second() {
        let t0 = Instant::now();
        let mut hold = VolumeHold::default();
        assert!(hold.due(t0));
        assert!(!hold.due(t0 + POLL / 2));
        assert!(hold.due(t0 + POLL));
    }
}
