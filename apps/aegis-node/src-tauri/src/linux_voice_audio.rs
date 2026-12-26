// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! Fedora voice capture and playback through the user's PipeWire session.
use crate::{
    desktop_volume_hold::{zero_from_wpctl, HoldEvent, VolumeHold},
    windows_voice_backend::{Result, TurnAudio},
    windows_voice_signal::{BLOCK, SPEECH_RATE},
};
use rustix::{
    event::{poll, PollFd, PollFlags, Timespec},
    fs::{fcntl_getfl, fcntl_setfl, OFlags},
    io::{ioctl_fionread, Errno},
    process::{kill_process, Pid, Signal},
};
use std::{
    io::{self, Read, Write},
    os::fd::AsFd,
    process::{Child, ChildStdin, ChildStdout, Command, Stdio},
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        Arc,
    },
    thread,
    time::{Duration, Instant},
};
use tokio_util::sync::CancellationToken;

const CAPTURE_STALL: Duration = Duration::from_secs(3);
const PLAYBACK_STALL: Duration = Duration::from_secs(5);
const POLL_INTERVAL: Duration = Duration::from_millis(20);
const FRAME_BYTES: usize = BLOCK * std::mem::size_of::<i16>();

fn audio_command(executable: &str, rate: &str, properties: &str) -> Command {
    let mut command = Command::new(executable);
    command
        .args(["--raw", "--format=s16", "--channels=1", "--latency=40ms"])
        .args(["--rate", rate, "--properties", properties, "-"])
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    command
}

fn nonblocking(fd: impl AsFd) -> rustix::io::Result<()> {
    fcntl_setfl(&fd, fcntl_getfl(&fd)? | OFlags::NONBLOCK)
}

fn wait_for(fd: impl AsFd, flags: PollFlags) -> rustix::io::Result<()> {
    let timeout = Timespec {
        tv_sec: 0,
        tv_nsec: POLL_INTERVAL.as_nanos() as _,
    };
    match poll(&mut [PollFd::new(&fd, flags)], Some(&timeout)) {
        Ok(_) | Err(Errno::INTR) => Ok(()),
        Err(error) => Err(error),
    }
}

struct AudioProcess(Child);

impl Drop for AudioProcess {
    fn drop(&mut self) {
        if !matches!(self.0.try_wait(), Ok(Some(_))) {
            let _ = self.0.kill();
            let _ = self.0.wait();
        }
    }
}

pub(crate) struct Input {
    pipe: ChildStdout,
    _process: AudioProcess,
    buffer: [u8; FRAME_BYTES],
    filled: usize,
    last_frame: Instant,
}

impl Input {
    pub fn open() -> Result<Self> {
        let mut process = AudioProcess(
            audio_command(
                "/usr/bin/pw-record",
                "16000",
                r#"{"application.name":"Aegis","media.name":"Aegis wakeword"}"#,
            )
            .stdout(Stdio::piped())
            .spawn()
            .map_err(|_| "microphone_unavailable")?,
        );
        let pipe = process.0.stdout.take().ok_or("microphone_unavailable")?;
        nonblocking(&pipe).map_err(|_| "microphone_unavailable")?;
        Ok(Self {
            pipe,
            _process: process,
            buffer: [0; FRAME_BYTES],
            filled: 0,
            last_frame: Instant::now(),
        })
    }

    pub fn read(&mut self, cancel: &CancellationToken) -> Result<Option<[i16; BLOCK]>> {
        while !cancel.is_cancelled() {
            match self.pipe.read(&mut self.buffer[self.filled..]) {
                Ok(0) => return Err("microphone_disconnected"),
                Ok(size) => {
                    self.filled += size;
                    if self.filled != FRAME_BYTES {
                        continue;
                    }
                    self.filled = 0;
                    self.last_frame = Instant::now();
                    return Ok(Some(std::array::from_fn(|index| {
                        let offset = index * 2;
                        i16::from_ne_bytes([self.buffer[offset], self.buffer[offset + 1]])
                    })));
                }
                Err(error) if error.kind() == io::ErrorKind::Interrupted => continue,
                Err(error) if error.kind() == io::ErrorKind::WouldBlock => {
                    if self.last_frame.elapsed() >= CAPTURE_STALL {
                        return Err("microphone_unavailable");
                    }
                    wait_for(&self.pipe, PollFlags::IN).map_err(|_| "microphone_disconnected")?;
                    return Ok(None);
                }
                Err(_) => return Err("microphone_disconnected"),
            }
        }
        Err("cancelled")
    }

    /// Captured samples already queued behind the current frame.
    pub fn pending(&self) -> usize {
        let remaining_bytes = ioctl_fionread(&self.pipe).unwrap_or(0) as usize;
        (remaining_bytes + self.filled) / std::mem::size_of::<i16>()
    }
}

/// Default sink only: the app's own PipeWire stream is not read.
fn default_sink_is_zero() -> Option<bool> {
    let mut query = Command::new("/usr/bin/wpctl")
        .args(["get-volume", "@DEFAULT_AUDIO_SINK@"])
        .env("LC_ALL", "C")
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .ok()?;
    let deadline = Instant::now() + Duration::from_secs(1);
    while query.try_wait().ok()?.is_none() {
        if Instant::now() >= deadline {
            let _ = query.kill();
            let _ = query.wait();
            return None;
        }
        thread::sleep(Duration::from_millis(10));
    }
    let mut output = Vec::new();
    query.stdout.take()?.take(64).read_to_end(&mut output).ok()?;
    zero_from_wpctl(&output)
}

/// Holds the writer while the sink reads zero. pw-play is stopped with SIGSTOP so what it
/// already buffered is not played unheard; if the signal fails, only new writes wait.
struct VolumeGate {
    hold: VolumeHold,
    stop: CancellationToken,
    /// True while his voice is being captured: the give-up waits so the reading is never ended under him.
    capturing: Arc<AtomicBool>,
    notify: Box<dyn Fn(HoldEvent) + Send>,
}

impl VolumeGate {
    fn pass(&mut self, process: &Child, cancel: &CancellationToken) -> Result<()> {
        let signal = |signal| {
            if let Some(pid) = Pid::from_raw(process.id() as i32) {
                let _ = kill_process(pid, signal);
            }
        };
        loop {
            if cancel.is_cancelled() {
                return Err("cancelled");
            }
            let now = Instant::now();
            if self.hold.due(now) {
                match self.hold.sample_while(self.capturing.load(Ordering::Acquire), default_sink_is_zero(), now) {
                    Some(HoldEvent::Held) => {
                        signal(Signal::STOP);
                        (self.notify)(HoldEvent::Held);
                    }
                    Some(HoldEvent::Released) => {
                        signal(Signal::CONT);
                        (self.notify)(HoldEvent::Released);
                    }
                    Some(HoldEvent::GaveUp) => {
                        signal(Signal::CONT);
                        self.stop.cancel();
                        (self.notify)(HoldEvent::GaveUp);
                        return Err("playback_stopped");
                    }
                    None => {}
                }
            }
            if !self.hold.is_held() {
                return Ok(());
            }
            thread::sleep(POLL_INTERVAL);
        }
    }
}

pub(crate) struct Output {
    pipe: Option<ChildStdin>,
    process: AudioProcess,
    gate: Option<VolumeGate>,
    /// Frames handed to pw-play; pw-play exposes no playback cursor, so this is the closest estimate.
    written: Option<Arc<AtomicU64>>,
}

impl Output {
    pub fn open() -> Result<Self> {
        Self::open_with_properties(r#"{"application.name":"Aegis","media.name":"Aegis voice"}"#)
    }

    pub fn open_private(serial: u64) -> Result<Self> {
        let properties = serde_json::json!({
            "application.name": "Aegis",
            "media.name": "Aegis private reminder",
            "target.object": serial.to_string(),
            "node.dont-fallback": true,
            "node.dont-reconnect": true,
            "node.dont-move": true,
            "node.linger": false,
        });
        Self::open_with_properties(&properties.to_string())
    }

    fn open_with_properties(properties: &str) -> Result<Self> {
        let mut process = AudioProcess(
            audio_command(
                "/usr/bin/pw-play",
                &SPEECH_RATE.to_string(),
                properties,
            )
            .stdin(Stdio::piped())
            .spawn()
            .map_err(|_| "speaker_unavailable")?,
        );
        let pipe = process.0.stdin.take().ok_or("speaker_unavailable")?;
        nonblocking(&pipe).map_err(|_| "speaker_unavailable")?;
        Ok(Self {
            pipe: Some(pipe),
            process,
            gate: None,
            written: None,
        })
    }

    pub fn count_frames(&mut self, counter: Arc<AtomicU64>) {
        self.written = Some(counter);
    }

    /// `stop` is cancelled when the hold gives up, so the turn also ends its continuation.
    pub fn watch_volume(
        &mut self,
        stop: CancellationToken,
        capturing: Arc<AtomicBool>,
        notify: impl Fn(HoldEvent) + Send + 'static,
    ) {
        self.gate = Some(VolumeGate {
            hold: VolumeHold::default(),
            stop,
            capturing,
            notify: Box::new(notify),
        });
    }
}

impl TurnAudio for Output {
    fn write(&mut self, samples: &[i16], cancel: &CancellationToken) -> Result<()> {
        let pipe = self.pipe.as_mut().ok_or("speaker_unavailable")?;
        if let Some(gate) = self.gate.as_mut() {
            gate.pass(&self.process.0, cancel)?;
        }
        let bytes: Vec<_> = samples
            .iter()
            .flat_map(|sample| sample.to_ne_bytes())
            .collect();
        let mut remaining = bytes.as_slice();
        let mut last_write = Instant::now();
        while !remaining.is_empty() {
            if cancel.is_cancelled() {
                return Err("cancelled");
            }
            match pipe.write(remaining) {
                Ok(0) => return Err("speaker_unavailable"),
                Ok(size) => {
                    remaining = &remaining[size..];
                    last_write = Instant::now();
                }
                Err(error) if error.kind() == io::ErrorKind::Interrupted => continue,
                Err(error) if error.kind() == io::ErrorKind::WouldBlock => {
                    if let Some(gate) = self.gate.as_mut() {
                        gate.pass(&self.process.0, cancel)?;
                        last_write = Instant::now();
                    }
                    if last_write.elapsed() >= PLAYBACK_STALL {
                        return Err("speaker_unavailable");
                    }
                    wait_for(&*pipe, PollFlags::OUT).map_err(|_| "speaker_unavailable")?;
                }
                Err(_) => return Err("speaker_unavailable"),
            }
        }
        if let Some(counter) = &self.written {
            counter.fetch_add(samples.len() as u64, Ordering::Release);
        }
        Ok(())
    }

    fn finish(&mut self, cancel: &CancellationToken) -> Result<()> {
        self.pipe.take();
        let deadline = Instant::now() + PLAYBACK_STALL;
        while !cancel.is_cancelled() {
            if let Some(status) = self
                .process
                .0
                .try_wait()
                .map_err(|_| "speaker_unavailable")?
            {
                return status.success().then_some(()).ok_or("speaker_unavailable");
            }
            if Instant::now() >= deadline {
                return Err("speaker_unavailable");
            }
            thread::sleep(POLL_INTERVAL);
        }
        Err("cancelled")
    }

    fn played_frames(&self) -> Option<u64> {
        None
    }
}

pub(crate) fn play_cue(
    cancel: &CancellationToken,
    mut mark: impl FnMut(&'static str, Instant),
    submitted: impl FnOnce(),
) -> Result<()> {
    let mut output = Output::open()?;
    mark("cue_output_opened", Instant::now());
    let samples: [i16; 720] = std::array::from_fn(|i| {
        let phase = i as f32 / 720.;
        (2800. * (phase * std::f32::consts::PI).sin() * (phase * std::f32::consts::TAU * 24.).sin())
            as i16
    });
    output.write(&samples, cancel)?;
    // The pipe accepts PCM before PipeWire renders it. pw-play does not
    // expose a playback cursor through this interface.
    mark("cue_pcm_submitted", Instant::now());
    submitted();
    output.finish(cancel)?;
    mark("cue_finished", Instant::now());
    Ok(())
}
