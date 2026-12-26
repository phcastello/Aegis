// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! Only a word interrupts her: the same rule as the phone, portable and testable on any host.
//! Pure: the caller passes the time in milliseconds and never hands over audio or keeps text.

/// What the speech-to-text heard while she talks. The text is judged here and never kept.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Heard {
    Word,
    NoWord,
    Echo,
    Acknowledgement,
}

/// Closed set of interjections that mean "I am listening", not "stop".
const ACKNOWLEDGEMENTS: [&str; 10] =
    ["aham", "aha", "uhum", "hum", "hmm", "mm", "ahn", "uhn", "ah", "eh"];

/// Lowercase letters only; accents folded; one-letter fragments are noise.
/// shortcut: folds Latin-1 and Portuguese accents only, not full Unicode; upgrade for other languages.
fn tokens(text: &str) -> Vec<String> {
    let mut words = Vec::new();
    let mut word = String::new();
    for c in text.chars().flat_map(char::to_lowercase) {
        let folded = match c {
            'á' | 'à' | 'â' | 'ã' | 'ä' => 'a',
            'é' | 'è' | 'ê' | 'ë' => 'e',
            'í' | 'ì' | 'î' | 'ï' => 'i',
            'ó' | 'ò' | 'ô' | 'õ' | 'ö' => 'o',
            'ú' | 'ù' | 'û' | 'ü' => 'u',
            'ç' => 'c',
            'ñ' => 'n',
            // Combining accents of decomposed text belong to the letter before them.
            '\u{300}'..='\u{36f}' => continue,
            other => other,
        };
        if folded.is_alphabetic() {
            word.push(folded);
        } else if !word.is_empty() {
            words.push(std::mem::take(&mut word));
        }
    }
    if !word.is_empty() {
        words.push(word);
    }
    words.retain(|w| w.chars().count() > 1);
    words
}

/// Drops what some models write for sounds: [noise], (noise) and *noise*.
fn without_descriptions(text: &str) -> String {
    let mut out = String::new();
    let mut closing = None;
    for c in text.chars() {
        match (closing, c) {
            (None, '[') => closing = Some(']'),
            (None, '(') => closing = Some(')'),
            (None, '*') => closing = Some('*'),
            (Some(end), c) if c == end => {
                closing = None;
                out.push(' ');
            }
            (None, c) => out.push(c),
            _ => {}
        }
    }
    // An unclosed bracket is no description: keep what followed it.
    if closing.is_some() {
        return text.replace(['[', '(', '*'], " ");
    }
    out
}

/// [independent] is the echo canceller's verdict that the sound is his: a repeated word then still counts.
/// shortcut: echo is an exact folded-word match, not tolerant to recognition errors; upgrade if real echo leaks through.
pub(crate) fn classify(heard: &str, playing: &str, independent: bool) -> Heard {
    let words = tokens(&without_descriptions(heard));
    if words.is_empty() {
        return Heard::NoWord;
    }
    if words.iter().all(|w| ACKNOWLEDGEMENTS.contains(&w.as_str())) {
        return Heard::Acknowledgement;
    }
    if !independent {
        let spoken = tokens(playing);
        if words.iter().all(|w| spoken.contains(w)) {
            return Heard::Echo;
        }
    }
    Heard::Word
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Action {
    None,
    Open,
    Pause,
    Close,
}

/// How one check ended: only a reason and times, never text.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct CheckEnd {
    pub reason: &'static str,
    pub first_partial_ms: Option<u64>,
    pub pause_ms: Option<u64>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Step {
    pub action: Action,
    pub ended: Option<CheckEnd>,
}

const NONE: Step = Step { action: Action::None, ended: None };

/// About 2.5 s of sound with no word ends the check.
pub(crate) const NO_WORD_MS: u64 = 2_500;
const BASE_SPACING_MS: u64 = 250;
/// Never deaf to a clear voice for more than about 1.5 s.
const MAX_SPACING_MS: u64 = 1_500;
/// After a failed transcription the old pause is used for this long before trying again.
const RETRY_MS: u64 = 60_000;

/// Decides when a sound may open a transcription check and when a word may pause her.
#[derive(Default)]
pub(crate) struct WordGate {
    pub(crate) since: Option<u64>,
    first_partial: Option<u64>,
    /// The strongest non-word thing heard in this check, for the reason when it times out.
    seen: Option<&'static str>,
    quiet_until: u64,
    attempts: u32,
    spaced_reported: bool,
    /// After a failed transcription the old pause is used until then.
    off_until: u64,
}

impl WordGate {
    /// A sound the detector takes for voice.
    pub fn on_sound(&mut self, now: u64) -> Step {
        if self.since.is_some() {
            return NONE;
        }
        if now < self.quiet_until {
            let first = !std::mem::replace(&mut self.spaced_reported, true);
            return Step {
                action: Action::None,
                ended: first.then_some(CheckEnd { reason: "spaced_out", first_partial_ms: None, pause_ms: None }),
            };
        }
        self.spaced_reported = false;
        // Without partials the old pause is the only way he can still interrupt her.
        if now < self.off_until {
            return Step {
                action: Action::Pause,
                ended: Some(CheckEnd { reason: "transcription_unavailable", first_partial_ms: None, pause_ms: Some(0) }),
            };
        }
        self.since = Some(now);
        self.first_partial = None;
        self.seen = None;
        Step { action: Action::Open, ended: None }
    }

    /// A partial or final text, already judged. Only a real word pauses her.
    pub fn on_text(&mut self, now: u64, heard: Heard) -> Step {
        let Some(since) = self.since else { return NONE };
        let elapsed = now.saturating_sub(since);
        self.first_partial.get_or_insert(elapsed);
        match heard {
            Heard::Word => {
                let end = CheckEnd { reason: "word", first_partial_ms: self.first_partial, pause_ms: Some(elapsed) };
                self.since = None;
                self.attempts = 0;
                Step { action: Action::Pause, ended: Some(end) }
            }
            Heard::Echo => self.note("echo"),
            Heard::Acknowledgement => self.note("acknowledgement"),
            Heard::NoWord => NONE,
        }
    }

    fn note(&mut self, reason: &'static str) -> Step {
        self.seen = Some(reason);
        NONE
    }

    /// A transcript text judged against what she is saying right now.
    /// shortcut: the echo canceller's verdict is not exposed, so a repeated word of hers stays echo.
    pub fn on_transcript(&mut self, now: u64, text: &str, spoken: &str) -> Step {
        self.on_text(now, classify(text, spoken, false))
    }

    /// The transcription failed during a check: the old pause must still be possible.
    pub fn on_unavailable(&mut self, now: u64) -> Step {
        self.off_until = now + RETRY_MS;
        let Some(since) = self.since.take() else { return NONE };
        let end = CheckEnd {
            reason: "transcription_unavailable",
            first_partial_ms: self.first_partial,
            pause_ms: Some(now.saturating_sub(since)),
        };
        Step { action: Action::Pause, ended: Some(end) }
    }

    /// Ends a check that heard no word within [NO_WORD_MS] and spaces the next one out.
    pub fn tick(&mut self, now: u64) -> Step {
        let Some(since) = self.since else { return NONE };
        if now.saturating_sub(since) < NO_WORD_MS {
            return NONE;
        }
        self.since = None;
        self.attempts += 1;
        // shortcut: fixed doubling gap, no jitter; upgrade if a real dog barking still opens too many sessions.
        self.quiet_until = now + MAX_SPACING_MS.min(BASE_SPACING_MS << (self.attempts - 1).min(4));
        let end = CheckEnd {
            reason: self.seen.unwrap_or("no_word"),
            first_partial_ms: self.first_partial,
            pause_ms: None,
        };
        Step { action: Action::Close, ended: Some(end) }
    }
}

/// -8 dB on her own audio only; the device volume is never touched.
#[cfg(any(windows, test))]
pub(crate) const DUCK_GAIN: f32 = 0.398;

/// Moves the gain of one chunk of her audio from [from] to [to] in a straight ramp. Returns [to].
#[cfg(any(windows, test))]
pub(crate) fn ramp_gain(samples: &mut [i16], from: f32, to: f32) -> f32 {
    if from == 1.0 && to == 1.0 {
        return to;
    }
    let n = samples.len().max(1) as f32;
    for (i, s) in samples.iter_mut().enumerate() {
        let gain = from + (to - from) * (i + 1) as f32 / n;
        *s = (*s as f32 * gain).round() as i16;
    }
    to
}

#[cfg(test)]
mod tests {
    use super::*;

    const ANSWER: &str = "vou falar sobre o farol da Barra";
    fn heard(text: &str) -> Heard {
        classify(text, ANSWER, false)
    }

    #[test]
    fn empty_punctuation_letters_and_sound_descriptions_are_no_word() {
        for t in ["", "   ", ".", "?!", "...", "a", "o", "é", "s", "a .", "[barulho]", "(latido de cachorro)", "*vento*", "[Music] (dog barking)", "[ruído] ."] {
            assert_eq!(heard(t), Heard::NoWord, "{t}");
        }
    }

    #[test]
    fn interjections_alone_are_acknowledgement_and_with_a_word_are_speech() {
        for t in ["aham", "Uhum.", "hum", "hmm", "mm", "ahã", "Ahn?", "hum, aham", "Ahã"] {
            assert_eq!(heard(t), Heard::Acknowledgement, "{t}");
        }
        assert_eq!(heard("aham para"), Heard::Word);
        assert_eq!(heard("hum, espera"), Heard::Word);
        assert_eq!(heard("[barulho] para"), Heard::Word);
    }

    #[test]
    fn real_words_are_words() {
        for t in ["para", "espera", "Para!", "troca de assunto", "espera, não é isso"] {
            assert_eq!(heard(t), Heard::Word, "{t}");
        }
    }

    #[test]
    fn her_own_sentence_is_echo_unless_a_foreign_word_or_the_canceller_says_it_is_his() {
        assert_eq!(heard("farol da Barra"), Heard::Echo);
        assert_eq!(heard("Vou falar sobre"), Heard::Echo);
        assert_eq!(heard("farol espera"), Heard::Word);
        assert_eq!(heard("farol"), Heard::Echo);
        assert_eq!(classify("farol", ANSWER, true), Heard::Word);
        assert_eq!(classify("farol", "", false), Heard::Word);
        assert_eq!(classify("Sóbre", "sobre o farol", false), Heard::Echo);
        // Decomposed accents fold the same way.
        assert_eq!(classify("so\u{301}bre", "sobre o farol", false), Heard::Echo);
    }

    fn open(gate: &mut WordGate, now: u64) -> Step {
        gate.on_sound(now)
    }

    #[test]
    fn a_sound_opens_a_check_and_only_a_word_pauses() {
        let mut g = WordGate::default();
        assert_eq!(open(&mut g, 0).action, Action::Open);
        assert_eq!(open(&mut g, 100).action, Action::None);
        for h in [Heard::NoWord, Heard::Echo, Heard::Acknowledgement] {
            assert_eq!(g.on_text(300, h).action, Action::None);
        }
        let step = g.on_text(450, Heard::Word);
        assert_eq!(step.action, Action::Pause);
        assert_eq!(step.ended, Some(CheckEnd { reason: "word", first_partial_ms: Some(300), pause_ms: Some(450) }));
    }

    #[test]
    fn no_word_in_two_and_a_half_seconds_closes_with_what_was_heard() {
        let mut g = WordGate::default();
        open(&mut g, 0);
        assert_eq!(g.tick(2_499).action, Action::None);
        assert_eq!(g.tick(2_500).ended.unwrap().reason, "no_word");
        open(&mut g, 2_750);
        g.on_text(2_800, Heard::Acknowledgement);
        assert_eq!(g.tick(5_250).ended.unwrap().reason, "acknowledgement");
        open(&mut g, 5_750);
        g.on_text(5_800, Heard::Echo);
        assert_eq!(g.tick(8_250).ended.unwrap().reason, "echo");
    }

    #[test]
    fn repeated_noises_are_spaced_out_and_capped_at_one_and_a_half_seconds() {
        let mut g = WordGate::default();
        let (mut now, mut gaps) = (0, vec![]);
        for _ in 0..6 {
            open(&mut g, now);
            now += NO_WORD_MS;
            g.tick(now);
            let mut next = now;
            while open(&mut g, next).action != Action::Open {
                next += 10;
            }
            gaps.push(next - now);
            now = next;
        }
        assert_eq!(gaps, [250, 500, 1_000, 1_500, 1_500, 1_500]);
    }

    #[test]
    fn spaced_out_is_reported_once_per_window_and_a_word_resets_the_spacing() {
        let mut g = WordGate::default();
        open(&mut g, 0);
        g.tick(2_500);
        assert_eq!(open(&mut g, 2_600).ended.unwrap().reason, "spaced_out");
        assert_eq!(open(&mut g, 2_650).ended, None);
        assert_eq!(open(&mut g, 2_750).action, Action::Open);
        g.on_text(2_800, Heard::Word);
        open(&mut g, 2_900);
        g.tick(5_400);
        assert_eq!(open(&mut g, 5_650).action, Action::Open);
    }

    #[test]
    fn without_transcription_or_when_it_fails_the_old_pause_stays() {
        let mut g = WordGate::default();
        open(&mut g, 10);
        let step = g.on_unavailable(900);
        assert_eq!((step.action, step.ended.unwrap().pause_ms), (Action::Pause, Some(890)));
        assert_eq!(g.on_unavailable(950).action, Action::None);
        // The next sounds pause at once for a minute, then a check is tried again.
        let step = open(&mut g, 1_000);
        assert_eq!((step.action, step.ended.unwrap().reason), (Action::Pause, "transcription_unavailable"));
        assert_eq!(open(&mut g, 61_000).action, Action::Open);
    }

    #[test]
    fn text_with_no_check_open_does_nothing() {
        assert_eq!(WordGate::default().on_text(0, Heard::Word).action, Action::None);
    }

    #[test]
    fn the_ramp_lowers_eight_decibels_and_returns() {
        let mut down = [10_000i16; 100];
        assert_eq!(ramp_gain(&mut down, 1.0, DUCK_GAIN), DUCK_GAIN);
        assert_eq!(down[99], 3_980);
        assert!(down[0] > down[50] && down[50] > down[99]);
        let mut up = [1_000i16; 100];
        ramp_gain(&mut up, DUCK_GAIN, 1.0);
        assert_eq!(up[99], 1_000);
        let mut same = [7i16; 4];
        ramp_gain(&mut same, 1.0, 1.0);
        assert_eq!(same, [7; 4]);
    }

    /// The listener's decisions with a fake clock and a scripted transcription, through the real gate.
    struct Room {
        gate: WordGate,
        now: u64,
        speaking: bool,
        ducked: bool,
        paused: bool,
        opened: u32,
        reasons: Vec<&'static str>,
    }

    impl Room {
        fn new(speaking: bool) -> Self {
            Room { gate: WordGate::default(), now: 0, speaking, ducked: false, paused: false, opened: 0, reasons: vec![] }
        }
        fn apply(&mut self, step: Step) {
            match step.action {
                Action::Open => {
                    self.opened += 1;
                    self.ducked = self.speaking;
                }
                Action::Pause => {
                    self.paused = true;
                    self.ducked = false;
                }
                Action::Close => self.ducked = false,
                Action::None => {}
            }
            self.reasons.extend(step.ended.map(|e| e.reason));
        }
        fn sound(&mut self) {
            let step = self.gate.on_sound(self.now);
            self.apply(step);
        }
        fn text(&mut self, text: &str, spoken: &str) {
            let step = self.gate.on_transcript(self.now, text, spoken);
            self.apply(step);
        }
        /// Time passes in 20 ms blocks; `noise` says whether a sound is present at each instant.
        fn run(&mut self, ms: u64, noise: impl Fn(u64) -> bool) {
            for _ in 0..ms / 20 {
                self.now += 20;
                if noise(self.now) {
                    self.sound();
                }
                let step = self.gate.tick(self.now);
                self.apply(step);
            }
        }
    }

    #[test]
    fn scene_wind_for_ten_seconds_never_pauses_and_opens_few_checks() {
        let mut room = Room::new(true);
        room.run(10_000, |_| true);
        assert!(!room.paused);
        assert!(room.opened <= 4, "{}", room.opened);
        assert!(!room.ducked || room.gate.since.is_some());
        assert!(room.reasons.contains(&"no_word"));
    }

    #[test]
    fn scene_dog_every_two_seconds_for_a_minute_is_bounded_and_never_deaf() {
        let mut room = Room::new(true);
        room.run(60_000, |t| t % 2_000 < 400);
        assert!(!room.paused);
        assert!(room.opened <= 22, "{}", room.opened);
        // A clear voice right after the last bark is still checked within 1.5 s.
        room.run(2_500, |_| false);
        let mut waited = 0;
        while room.gate.on_sound(room.now + waited).action != Action::Open {
            waited += 20;
            assert!(waited <= 1_500, "deaf for {waited} ms");
        }
    }

    #[test]
    fn scene_phone_vibrating_and_sound_descriptions_do_not_pause() {
        let mut room = Room::new(true);
        room.sound();
        room.text("(vibrando)", "");
        room.text("[zumbido] .", "");
        room.run(2_500, |_| false);
        assert!(!room.paused && !room.ducked);
        assert_eq!(room.reasons, ["no_word"]);
    }

    #[test]
    fn scene_aham_does_not_pause_but_aham_para_does() {
        let mut room = Room::new(true);
        room.sound();
        room.text("aham", ANSWER);
        assert!(!room.paused && room.ducked);
        room.run(2_500, |_| false);
        assert_eq!(room.reasons, ["acknowledgement"]);
        room.run(1_500, |_| false);
        room.sound();
        room.text("aham", ANSWER);
        room.text("aham, para", ANSWER);
        assert!(room.paused && !room.ducked);
    }

    #[test]
    fn scene_para_pauses_at_the_first_partial_not_at_the_end_of_the_sentence() {
        let mut room = Room::new(true);
        room.sound();
        room.now += 300;
        room.text("para", ANSWER);
        assert!(room.paused);
        assert_eq!(room.reasons, ["word"]);
        let mut room = Room::new(true);
        room.sound();
        room.now += 400;
        room.text("espera", ANSWER);
        assert!(room.paused, "the rest of 'espera, não é isso' is not awaited");
    }

    #[test]
    fn scene_a_word_she_is_also_saying_and_her_own_voice_as_echo() {
        let mut room = Room::new(true);
        room.sound();
        room.text("farol", ANSWER);
        room.text("vou falar sobre o farol", ANSWER);
        assert!(!room.paused);
        room.text("farol para", ANSWER);
        assert!(room.paused);
        let mut room = Room::new(true);
        room.sound();
        room.text("vou falar sobre o farol da Barra", ANSWER);
        room.run(2_500, |_| false);
        assert!(!room.paused);
        assert_eq!(room.reasons, ["echo"]);
    }

    #[test]
    fn scene_tv_talking_is_a_word_like_any_other() {
        // Known limit: the rule judges text, not who speaks; the old behaviour paused for it too.
        let mut room = Room::new(true);
        room.sound();
        room.text("boa noite e bem vindos", ANSWER);
        assert!(room.paused);
    }

    #[test]
    fn scene_transcription_offline_keeps_the_old_pause_at_once() {
        let mut room = Room::new(true);
        room.sound();
        room.now += 1_800;
        let step = room.gate.on_unavailable(room.now);
        room.apply(step);
        assert!(room.paused);
        room.paused = false;
        room.now += 5_000;
        room.sound();
        assert!(room.paused, "no waiting for a transcription that is down");
        assert_eq!(room.reasons, ["transcription_unavailable", "transcription_unavailable"]);
    }

    #[test]
    fn scene_a_second_interruption_right_after_the_first_is_not_spaced_out() {
        let mut room = Room::new(true);
        room.run(5_000, |_| true);
        room.paused = false;
        room.sound();
        room.text("para", ANSWER);
        assert!(room.paused);
        room.paused = false;
        room.now += 100;
        room.sound();
        assert!(room.gate.since.is_some(), "the next sound opens a check at once");
        room.text("espera", ANSWER);
        assert!(room.paused);
    }

    #[test]
    fn scene_noise_while_she_is_thinking_lowers_nothing_and_pauses_nothing() {
        let mut room = Room::new(false);
        room.run(6_000, |_| true);
        assert!(!room.paused && !room.ducked);
        // A word in that phase still reaches the old capture, as before.
        room.run(2_000, |_| false);
        room.sound();
        room.text("espera", "");
        assert!(room.paused);
    }

    #[test]
    fn scene_zero_volume_follows_the_same_word_rule() {
        // The gate has no volume input: at zero there is nothing to lower and only words count.
        let mut room = Room::new(false);
        room.sound();
        room.text("[ruido]", "");
        room.text("hum", "");
        assert!(!room.paused);
        room.text("para", "");
        assert!(room.paused);
    }
}
