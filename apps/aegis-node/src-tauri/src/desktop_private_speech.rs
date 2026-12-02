//! Native reminder playback with a fixed headset route during quiet hours.
use crate::{
    desktop_activity::RECENT_INPUT_MS,
    native_notifications::PRIVATE_RECENT_INPUT_MS,
    windows_voice_backend::{Backend, Result, TurnAudio},
};
use std::{
    sync::{Mutex, OnceLock},
    time::{Duration, Instant},
};
use tauri::{AppHandle, Manager};
use tokio_util::sync::CancellationToken;
use uuid::Uuid;

const MAX_SPEECH_SECONDS: u64 = 40;
static ACTIVE: Mutex<Option<(Uuid, CancellationToken)>> = Mutex::new(None);
static CLIENT: OnceLock<Option<reqwest::Client>> = OnceLock::new();

struct ReminderSpeech {
    id: Uuid,
    cancel: CancellationToken,
}

impl ReminderSpeech {
    fn reserve(id: Uuid) -> Result<Self> {
        let mut active = ACTIVE.lock().map_err(|_| "audio_unavailable")?;
        if active.is_some() {
            return Err("audio_in_use");
        }
        let cancel = CancellationToken::new();
        *active = Some((id, cancel.clone()));
        Ok(Self { id, cancel })
    }
}

impl Drop for ReminderSpeech {
    fn drop(&mut self) {
        self.cancel.cancel();
        if let Ok(mut active) = ACTIVE.lock() {
            if active.as_ref().is_some_and(|(id, _)| *id == self.id) {
                *active = None;
            }
        }
    }
}

struct AudioLease {
    app: AppHandle,
    id: Uuid,
}

impl AudioLease {
    fn operate(app: &AppHandle, operation: &str, id: Uuid) -> Result<serde_json::Value> {
        #[cfg(windows)]
        let control = app.try_state::<crate::windows_hands_free::WindowsHandsFree>();
        #[cfg(target_os = "linux")]
        let control = app.try_state::<crate::linux_hands_free::LinuxHandsFree>();
        control
            .ok_or("audio_unavailable")?
            .operate(operation, None, None, Some(id.to_string()))
    }

    fn acquire(app: &AppHandle, id: Uuid) -> Result<Self> {
        if Self::operate(app, "manualAcquire", id)?["acquired"].as_bool() != Some(true) {
            return Err("audio_in_use");
        }
        Ok(Self {
            app: app.clone(),
            id,
        })
    }
}

impl Drop for AudioLease {
    fn drop(&mut self) {
        let _ = Self::operate(&self.app, "manualRelease", self.id);
    }
}

pub(crate) fn cancel(id: Uuid) -> bool {
    if let Ok(active) = ACTIVE.lock() {
        if let Some((_, token)) = active.as_ref().filter(|(current, _)| *current == id) {
            token.cancel();
            return true;
        }
    }
    false
}

pub(crate) async fn play(
    app: AppHandle,
    turn_id: Uuid,
    assistant_message_id: Uuid,
    speech_request_id: Uuid,
) -> Result<()> {
    // The WebView's original private playback IPC already acquires the lease.
    play_inner(
        app,
        turn_id,
        assistant_message_id,
        speech_request_id,
        true,
        None,
    )
    .await
}

pub(crate) async fn play_reminder(
    app: AppHandle,
    turn_id: Uuid,
    assistant_message_id: Uuid,
    speech_request_id: Uuid,
    private_only: bool,
    expected_credential: [u8; 32],
) -> Result<()> {
    play_inner(
        app,
        turn_id,
        assistant_message_id,
        speech_request_id,
        private_only,
        Some(expected_credential),
    )
    .await
}

async fn play_inner(
    app: AppHandle,
    turn_id: Uuid,
    assistant_message_id: Uuid,
    speech_request_id: Uuid,
    private_only: bool,
    expected_credential: Option<[u8; 32]>,
) -> Result<()> {
    if turn_id.is_nil() || assistant_message_id.is_nil() || speech_request_id.is_nil() {
        return Err("invalid_request");
    }
    let request = ReminderSpeech::reserve(speech_request_id)?;
    let native_delivery = expected_credential.is_some();
    let checked_at = Instant::now();
    let unavailable = if private_only {
        "private_audio_unavailable"
    } else {
        "speaker_unavailable"
    };
    let readiness = if native_delivery {
        crate::native_notifications::desktop_reminder_readiness_in_background(&app, private_only)
            .await
    } else {
        crate::native_notifications::desktop_reminder_readiness(&app, private_only).await
    }
    .ok_or(unavailable)?;
    let validity = activity_validity_ms(
        private_only,
        readiness.idle_milliseconds,
        readiness.media_playing,
    );
    let awake_until = checked_at + Duration::from_millis(validity);
    #[cfg(target_os = "linux")]
    let sink = readiness.private_sink;
    #[cfg(windows)]
    let _ = readiness;
    if request.cancel.is_cancelled() {
        return Err("cancelled");
    }
    let cancel = request.cancel.clone();
    // Dropping the caller or timing out stops playback. The worker retains its
    // reservation and audio lease until the output and its buffers are gone.
    let _cancel_on_return = cancel.clone().drop_guard();
    let worker = tauri::async_runtime::spawn_blocking(move || {
        let _request = request;
        let _lease = native_delivery
            .then(|| AudioLease::acquire(&app, speech_request_id))
            .transpose()?;
        if cancel.is_cancelled() {
            return Err("cancelled");
        }
        if Instant::now() >= awake_until {
            return Err("awake_signal_expired");
        }
        let client = CLIENT
            .get_or_init(|| {
                reqwest::Client::builder()
                    .redirect(reqwest::redirect::Policy::none())
                    .connect_timeout(Duration::from_secs(5))
                    .build()
                    .ok()
            })
            .as_ref()
            .ok_or("backend_unavailable")?;
        let mut backend = Backend::open(&app, client, &cancel)?;
        if expected_credential
            .as_ref()
            .is_some_and(|scope| !backend.matches_credential(scope))
        {
            return Err("pairing_required");
        }
        #[cfg(windows)]
        if private_only {
            return windows_output::with_output(|output| {
                play_message(
                    &mut backend,
                    output,
                    turn_id,
                    assistant_message_id,
                    speech_request_id,
                    &cancel,
                    awake_until,
                )
            });
        }
        #[cfg(windows)]
        {
            let mut output = crate::windows_voice_audio::Output::open()?;
            play_message(
                &mut backend,
                &mut output,
                turn_id,
                assistant_message_id,
                speech_request_id,
                &cancel,
                awake_until,
            )
        }
        #[cfg(target_os = "linux")]
        {
            let mut output = if private_only {
                crate::linux_voice_audio::Output::open_private(sink.ok_or(unavailable)?)?
            } else {
                crate::linux_voice_audio::Output::open()?
            };
            play_message(
                &mut backend,
                &mut output,
                turn_id,
                assistant_message_id,
                speech_request_id,
                &cancel,
                awake_until,
            )
        }
    });
    let outcome = tokio::time::timeout(Duration::from_secs(MAX_SPEECH_SECONDS), worker).await;
    match outcome {
        Ok(Ok(result)) => result,
        Ok(Err(_)) => Err("audio_unavailable"),
        Err(_) => Err("playback_timeout"),
    }
}

fn activity_validity_ms(private_only: bool, idle_ms: u64, media_playing: bool) -> u64 {
    // Playback evidence, like recent input, expires before a late first PCM frame.
    if media_playing {
        return PRIVATE_RECENT_INPUT_MS;
    }
    let activity_window = if private_only {
        PRIVATE_RECENT_INPUT_MS
    } else {
        RECENT_INPUT_MS
    };
    activity_window.saturating_sub(idle_ms)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reminder_is_exclusive_and_cancellation_targets_its_own_id() {
        let id = Uuid::new_v4();
        let unexpected = Uuid::new_v4();
        let speech = ReminderSpeech::reserve(id).unwrap();
        assert!(ReminderSpeech::reserve(unexpected).is_err());
        assert!(!cancel(unexpected));
        assert!(!speech.cancel.is_cancelled());
        assert!(cancel(id));
        assert!(speech.cancel.is_cancelled());
        assert!(ReminderSpeech::reserve(unexpected).is_err());
        drop(speech);
        assert!(ReminderSpeech::reserve(unexpected).is_ok());
    }

    #[test]
    fn first_audio_requires_current_input_or_playback_evidence() {
        assert_eq!(activity_validity_ms(false, 30_000, false), 15_000);
        assert_eq!(activity_validity_ms(true, 10_000, false), 5_000);
        assert_eq!(activity_validity_ms(true, 1_800_000, false), 0);
        assert_eq!(activity_validity_ms(false, 1_800_000, true), 15_000);
        assert_eq!(activity_validity_ms(true, 1_800_000, true), 15_000);
    }
}

fn play_message(
    backend: &mut Backend,
    output: &mut impl TurnAudio,
    turn_id: Uuid,
    assistant_message_id: Uuid,
    speech_request_id: Uuid,
    cancel: &CancellationToken,
    awake_until: Instant,
) -> Result<()> {
    let mut first = true;
    backend.saved_message_pcm(
        turn_id,
        assistant_message_id,
        speech_request_id,
        MAX_SPEECH_SECONDS * u64::from(crate::windows_voice_signal::SPEECH_RATE),
        |pcm| {
            if first && Instant::now() > awake_until {
                return Err("awake_signal_expired");
            }
            first = false;
            output.write(pcm, cancel)
        },
    )?;
    output.finish(cancel)
}

#[cfg(windows)]
pub(crate) use windows_output::private_windows_device;

#[cfg(windows)]
mod windows_output {
    use super::*;
    use std::thread;
    use windows::{
        core::PCWSTR,
        Win32::{
            Media::Audio::{
                eMultimedia, eRender, Endpoints::IAudioEndpointVolume, Headphones, Headset,
                IAudioClient, IAudioRenderClient, IMMDevice, IMMDeviceEnumerator,
                MMDeviceEnumerator, PKEY_AudioEndpoint_FormFactor, AUDCLNT_SHAREMODE_SHARED,
                AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                WAVEFORMATEX,
            },
            System::{
                Com::{
                    CoCreateInstance, CoInitializeEx, CoTaskMemFree, CoUninitialize,
                    StructuredStorage::PropVariantClear, CLSCTX_ALL, COINIT_APARTMENTTHREADED,
                    STGM_READ,
                },
                Variant::VT_UI4,
            },
        },
    };

    pub(crate) fn private_windows_device(device: &IMMDevice) -> bool {
        let property = unsafe {
            device
                .OpenPropertyStore(STGM_READ)
                .and_then(|store| store.GetValue(&PKEY_AudioEndpoint_FormFactor))
        };
        let Ok(mut property) = property else {
            return false;
        };
        unsafe {
            let value = &property.Anonymous.Anonymous;
            let private = value.vt == VT_UI4 && is_private_form_factor(value.Anonymous.ulVal);
            let _ = PropVariantClear(&mut property);
            private
        }
    }

    fn is_private_form_factor(value: u32) -> bool {
        value == Headphones.0 as u32 || value == Headset.0 as u32
    }

    struct ComApartment;

    impl Drop for ComApartment {
        fn drop(&mut self) {
            unsafe { CoUninitialize() };
        }
    }

    pub(super) fn with_output<T>(play: impl FnOnce(&mut Output) -> Result<T>) -> Result<T> {
        unsafe { CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok() }
            .map_err(|_| "audio_unavailable")?;
        let _apartment = ComApartment;
        let mut output = Output::open()?;
        play(&mut output)
    }

    pub(super) struct Output {
        client: IAudioClient,
        render: IAudioRenderClient,
        capacity: u32,
        started: bool,
    }

    impl Output {
        fn open() -> Result<Self> {
            let audio = || unsafe {
                let devices = CoCreateInstance::<_, IMMDeviceEnumerator>(
                    &MMDeviceEnumerator,
                    None,
                    CLSCTX_ALL,
                )?;
                let default = devices.GetDefaultAudioEndpoint(eRender, eMultimedia)?;
                let endpoint = default.GetId()?;
                // Opening the ID pins this stream and avoids the default switching path.
                let fixed = devices.GetDevice(PCWSTR(endpoint.0));
                CoTaskMemFree(Some(endpoint.0.cast()));
                let fixed = fixed?;
                let volume = fixed.Activate::<IAudioEndpointVolume>(CLSCTX_ALL, None)?;
                if !private_windows_device(&fixed)
                    || volume.GetMute()?.as_bool()
                    || volume.GetMasterVolumeLevelScalar()? <= 0.0
                {
                    return Ok(None);
                }
                let client = fixed.Activate::<IAudioClient>(CLSCTX_ALL, None)?;
                let format = WAVEFORMATEX {
                    wFormatTag: 1,
                    nChannels: 1,
                    nSamplesPerSec: crate::windows_voice_signal::SPEECH_RATE,
                    nAvgBytesPerSec: crate::windows_voice_signal::SPEECH_RATE * 2,
                    nBlockAlign: 2,
                    wBitsPerSample: 16,
                    cbSize: 0,
                };
                client.Initialize(
                    AUDCLNT_SHAREMODE_SHARED,
                    AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                    1_200_000,
                    0,
                    &format,
                    None,
                )?;
                let capacity = client.GetBufferSize()?;
                let render = client.GetService::<IAudioRenderClient>()?;
                Ok(Some(Self {
                    client,
                    render,
                    capacity,
                    started: false,
                }))
            };
            audio()
                .map_err(|_: windows::core::Error| "private_audio_unavailable")?
                .filter(|output| output.capacity > 0)
                .ok_or("private_audio_unavailable")
        }
    }

    const WAIT_AUDIO: Duration = Duration::from_millis(10);
    const OUTPUT_TIMEOUT: Duration = Duration::from_secs(2);

    impl TurnAudio for Output {
        fn write(&mut self, mut samples: &[i16], cancel: &CancellationToken) -> Result<()> {
            let mut progress = Instant::now();
            while !samples.is_empty() {
                if cancel.is_cancelled() {
                    return Err("cancelled");
                }
                let used = unsafe { self.client.GetCurrentPadding() }
                    .map_err(|_| "speaker_disconnected")?;
                let count = self.capacity.saturating_sub(used).min(samples.len() as u32);
                if count == 0 {
                    if progress.elapsed() >= OUTPUT_TIMEOUT {
                        return Err("speaker_unavailable");
                    }
                    thread::sleep(WAIT_AUDIO);
                    continue;
                }
                unsafe {
                    let buffer = self
                        .render
                        .GetBuffer(count)
                        .map_err(|_| "speaker_disconnected")?;
                    std::ptr::copy_nonoverlapping(
                        samples.as_ptr().cast::<u8>(),
                        buffer,
                        count as usize * 2,
                    );
                    self.render
                        .ReleaseBuffer(count, 0)
                        .map_err(|_| "speaker_disconnected")?;
                    if !self.started {
                        self.client.Start().map_err(|_| "speaker_disconnected")?;
                        self.started = true;
                    }
                }
                samples = &samples[count as usize..];
                progress = Instant::now();
            }
            Ok(())
        }

        fn finish(&mut self, cancel: &CancellationToken) -> Result<()> {
            let progress = Instant::now();
            while !cancel.is_cancelled() {
                let used = unsafe { self.client.GetCurrentPadding() }
                    .map_err(|_| "speaker_disconnected")?;
                if used == 0 {
                    return Ok(());
                }
                if progress.elapsed() >= OUTPUT_TIMEOUT {
                    return Err("speaker_unavailable");
                }
                thread::sleep(WAIT_AUDIO);
            }
            Err("cancelled")
        }

        fn played_frames(&self) -> Option<u64> {
            None
        }
    }

    impl Drop for Output {
        fn drop(&mut self) {
            let _ = unsafe { self.client.Stop() };
        }
    }

    #[cfg(test)]
    #[test]
    fn only_windows_endpoint_headphones_and_headset_are_private() {
        let private: Vec<u32> = (0..=20)
            .filter(|form| is_private_form_factor(*form))
            .collect();
        assert_eq!(private, [Headphones.0 as u32, Headset.0 as u32]);
    }
}
