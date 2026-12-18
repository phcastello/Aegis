// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! Approval for one observed connection to a dedicated analog jack.
use std::{
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc::{sync_channel, SyncSender},
        Arc, Mutex, OnceLock,
    },
    thread,
    time::{Duration, Instant},
};

use windows::{
    core::{implement, Interface, PCWSTR, PWSTR},
    Win32::{
        Foundation::PROPERTYKEY,
        Media::{
            Audio::{
                eMultimedia, eRender, EDataFlow, ERole, IDeviceTopology, IMMDevice,
                IMMDeviceEnumerator, IMMNotificationClient, IMMNotificationClient_Impl, IPart,
                MMDeviceEnumerator, PKEY_AudioEndpoint_Association, PKEY_AudioEndpoint_FormFactor,
                PKEY_AudioEndpoint_JackSubType, PKEY_AudioEndpoint_PhysicalSpeakers, DEVICE_STATE,
                DEVICE_STATE_ACTIVE, DEVICE_STATE_UNPLUGGED,
            },
            KernelStreaming::{
                eConnType3Point5mm, ePortConnJack, IKsJackDescription, IKsJackDescription2,
                JACKDESC2_PRESENCE_DETECT_CAPABILITY, KSJACK_DESCRIPTION,
            },
        },
        System::Com::{
            CoCreateInstance, CoInitializeEx, CoTaskMemFree, CoUninitialize, CLSCTX_ALL,
            COINIT_MULTITHREADED,
        },
    },
};

const TEST_TIMEOUT: Duration = Duration::from_secs(120);
const MONITOR_START_TIMEOUT: Duration = Duration::from_secs(2);
const DISCONNECT_EVENT_GRACE: Duration = Duration::from_millis(200);
static SESSION: Mutex<Option<Arc<Session>>> = Mutex::new(None);
static CHANGE_LISTENER: OnceLock<Box<dyn Fn() + Send + Sync>> = OnceLock::new();

#[derive(Clone, PartialEq)]
struct JackKey {
    endpoint: String,
    adapter_part: String,
    // The descriptor identifies the physical jack. IsConnected is normalized away.
    description: KSJACK_DESCRIPTION,
}

struct Jack {
    key: JackKey,
    device: IMMDevice,
    description: IKsJackDescription,
}

#[derive(Clone, Copy, PartialEq)]
enum Connection {
    Connected,
    Disconnected,
    Unknown,
}

impl Jack {
    fn read(device: &IMMDevice) -> Option<Self> {
        let topology = unsafe { device.Activate::<IDeviceTopology>(CLSCTX_ALL, None) }.ok()?;
        if unsafe { topology.GetConnectorCount() }.ok()? != 1 {
            return None;
        }
        let connector = unsafe { topology.GetConnector(0) }.ok()?;
        let part: IPart = unsafe { connector.GetConnectedTo() }.ok()?.cast().ok()?;
        let description = activate::<IKsJackDescription>(&part)?;
        let capabilities = activate::<IKsJackDescription2>(&part)?;
        if unsafe { description.GetJackCount() }.ok()? != 1
            || unsafe { capabilities.GetJackCount() }.ok()? != 1
            || unsafe { capabilities.GetJackDescription2(0) }
                .ok()?
                .JackCapabilities
                & JACKDESC2_PRESENCE_DETECT_CAPABILITY
                == 0
        {
            return None;
        }
        let mut descriptor = jack_description(&description)?;
        if descriptor.ConnectionType != eConnType3Point5mm
            || descriptor.PortConnection != ePortConnJack
        {
            return None;
        }
        descriptor.IsConnected = false.into();
        Some(Self {
            key: JackKey {
                endpoint: owned_string(unsafe { device.GetId() }.ok()?)?,
                adapter_part: owned_string(unsafe { part.GetGlobalId() }.ok()?)?,
                description: descriptor,
            },
            device: device.clone(),
            description,
        })
    }

    fn connection(&self) -> Connection {
        let state = unsafe { self.device.GetState() };
        if state
            .as_ref()
            .is_ok_and(|value| *value == DEVICE_STATE_UNPLUGGED)
        {
            return Connection::Disconnected;
        }
        let Some(mut descriptor) = jack_description(&self.description) else {
            return Connection::Unknown;
        };
        let connected = descriptor.IsConnected.as_bool();
        descriptor.IsConnected = false.into();
        if descriptor != self.key.description {
            Connection::Unknown
        } else if !connected {
            Connection::Disconnected
        } else if state.is_ok_and(|value| value == DEVICE_STATE_ACTIVE) {
            Connection::Connected
        } else {
            Connection::Unknown
        }
    }
}

fn owned_string(raw: PWSTR) -> Option<String> {
    if raw.is_null() {
        return None;
    }
    // MMDevice and DeviceTopology return task-allocator strings.
    let value = unsafe { raw.to_string() };
    unsafe { CoTaskMemFree(Some(raw.0.cast())) };
    value.ok().filter(|s| !s.is_empty())
}

fn jack_description(interface: &IKsJackDescription) -> Option<KSJACK_DESCRIPTION> {
    let mut descriptor = KSJACK_DESCRIPTION::default();
    unsafe { interface.GetJackDescription(0, &mut descriptor) }.ok()?;
    Some(descriptor)
}

fn activate<T: Interface>(part: &IPart) -> Option<T> {
    let mut raw = std::ptr::null_mut();
    unsafe { part.Activate(CLSCTX_ALL.0, &T::IID, Some(&mut raw)) }.ok()?;
    if raw.is_null() {
        return None;
    }
    Some(unsafe { T::from_raw(raw) })
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
enum Phase {
    WaitingForAudio,
    Playing,
    AwaitingUnplugEvent,
    Unplugged,
    Reconnected,
    Confirmed,
    Invalid,
}

#[derive(Clone, Copy)]
enum EndpointChange {
    Unplugged,
    Active,
    Other,
}

impl Phase {
    fn endpoint_change(self, change: EndpointChange) -> Self {
        match (self, change) {
            (Self::Playing | Self::AwaitingUnplugEvent, EndpointChange::Unplugged) => {
                Self::Unplugged
            }
            (Self::Unplugged, EndpointChange::Active) => Self::Reconnected,
            _ => Self::Invalid,
        }
    }
}

struct Signal {
    phase: Mutex<Phase>,
    stopped: AtomicBool,
    deadline: Instant,
    wake: SyncSender<()>,
}

impl Signal {
    fn phase(&self) -> Phase {
        self.phase
            .lock()
            .map(|phase| *phase)
            .unwrap_or(Phase::Invalid)
    }

    fn update(&self, action: impl FnOnce(Phase) -> Phase) {
        let changed = if let Ok(mut phase) = self.phase.lock() {
            let updated = action(*phase);
            let different = *phase != updated;
            *phase = updated;
            different
        } else {
            false
        };
        if changed {
            let _ = self.wake.try_send(());
        }
    }

    fn change(&self, change: EndpointChange) {
        if !self.stopped.load(Ordering::Acquire) {
            self.update(|phase| phase.endpoint_change(change));
        }
    }
}

struct Session {
    key: JackKey,
    signal: Arc<Signal>,
}

impl Drop for Session {
    fn drop(&mut self) {
        self.signal.stopped.store(true, Ordering::Release);
        let _ = self.signal.wake.try_send(());
    }
}

#[implement(IMMNotificationClient)]
struct EndpointListener {
    endpoint: String,
    signal: Arc<Signal>,
}

impl EndpointListener {
    fn matches(&self, device: &PCWSTR) -> bool {
        !device.is_null()
            && unsafe { device.to_string() }.is_ok_and(|id| id.eq_ignore_ascii_case(&self.endpoint))
    }
}

impl IMMNotificationClient_Impl for EndpointListener_Impl {
    fn OnDeviceStateChanged(
        &self,
        device: &PCWSTR,
        state: DEVICE_STATE,
    ) -> windows::core::Result<()> {
        if self.matches(device) {
            let change = match state {
                DEVICE_STATE_UNPLUGGED => EndpointChange::Unplugged,
                DEVICE_STATE_ACTIVE => EndpointChange::Active,
                _ => EndpointChange::Other,
            };
            self.signal.change(change);
        }
        Ok(())
    }

    fn OnDeviceAdded(&self, device: &PCWSTR) -> windows::core::Result<()> {
        if self.matches(device) {
            self.signal.change(EndpointChange::Other);
        }
        Ok(())
    }

    fn OnDeviceRemoved(&self, device: &PCWSTR) -> windows::core::Result<()> {
        if self.matches(device) {
            self.signal.change(EndpointChange::Other);
        }
        Ok(())
    }

    fn OnDefaultDeviceChanged(
        &self,
        flow: EDataFlow,
        role: ERole,
        _device: &PCWSTR,
    ) -> windows::core::Result<()> {
        if flow == eRender && role == eMultimedia {
            let _ = self.signal.wake.try_send(());
        }
        Ok(())
    }

    fn OnPropertyValueChanged(
        &self,
        device: &PCWSTR,
        property: &PROPERTYKEY,
    ) -> windows::core::Result<()> {
        if [
            PKEY_AudioEndpoint_Association,
            PKEY_AudioEndpoint_FormFactor,
            PKEY_AudioEndpoint_JackSubType,
            PKEY_AudioEndpoint_PhysicalSpeakers,
        ]
        .contains(property)
            && self.matches(device)
        {
            self.signal.change(EndpointChange::Other);
        }
        Ok(())
    }
}

struct Apartment;

impl Apartment {
    fn enter() -> windows::core::Result<Self> {
        unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok()? };
        Ok(Self)
    }
}

impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { CoUninitialize() };
    }
}

fn monitor(key: JackKey) -> Option<Arc<Session>> {
    let (wake, events) = sync_channel(1);
    let (ready, result) = sync_channel(1);
    let signal = Arc::new(Signal {
        phase: Mutex::new(Phase::WaitingForAudio),
        stopped: AtomicBool::new(false),
        deadline: Instant::now() + TEST_TIMEOUT,
        wake,
    });
    let session = Arc::new(Session {
        key: key.clone(),
        signal: Arc::clone(&signal),
    });
    thread::Builder::new()
        .name("aegis-p2-output".into())
        .spawn(move || {
            let _apartment = match Apartment::enter() {
                Ok(apartment) => apartment,
                Err(_) => return,
            };
            let devices = match unsafe {
                CoCreateInstance::<_, IMMDeviceEnumerator>(&MMDeviceEnumerator, None, CLSCTX_ALL)
            } {
                Ok(devices) => devices,
                Err(_) => return,
            };
            let listener: IMMNotificationClient = EndpointListener {
                endpoint: key.endpoint,
                signal: Arc::clone(&signal),
            }
            .into();
            if unsafe { devices.RegisterEndpointNotificationCallback(&listener) }.is_err() {
                return;
            }
            if ready.send(()).is_ok() {
                while !signal.stopped.load(Ordering::Acquire) {
                    let timeout = match signal.phase() {
                        Phase::Confirmed => None,
                        Phase::Invalid => break,
                        _ => Some(signal.deadline.saturating_duration_since(Instant::now())),
                    };
                    let received = match timeout {
                        Some(timeout) => events.recv_timeout(timeout).is_ok(),
                        None => events.recv().is_ok(),
                    };
                    if !received {
                        signal.update(|phase| match phase {
                            Phase::Confirmed => Phase::Confirmed,
                            _ => Phase::Invalid,
                        });
                    }
                    if let Some(callback) = CHANGE_LISTENER.get() {
                        callback();
                    }
                }
            }
            let _ = unsafe { devices.UnregisterEndpointNotificationCallback(&listener) };
        })
        .ok()?;
    result.recv_timeout(MONITOR_START_TIMEOUT).ok()?;
    Some(session)
}

pub(crate) fn set_change_listener(callback: impl Fn() + Send + Sync + 'static) {
    let _ = CHANGE_LISTENER.set(Box::new(callback));
}

pub(crate) fn clear() {
    let session = SESSION.lock().ok().and_then(|mut current| current.take());
    if let Some(session) = session {
        session.signal.update(|_| Phase::Invalid);
    }
}

pub(crate) fn invalidate() {
    clear();
}

fn matching_session(key: &JackKey) -> Option<Arc<Session>> {
    SESSION
        .lock()
        .ok()?
        .as_ref()
        .filter(|s| s.key == *key)
        .cloned()
}

pub(crate) fn awaiting_reconnection() -> bool {
    SESSION.lock().ok().is_some_and(|current| {
        current.as_ref().is_some_and(|session| {
            Instant::now() < session.signal.deadline
                && matches!(
                    session.signal.phase(),
                    Phase::Unplugged | Phase::Reconnected
                )
        })
    })
}

pub(crate) fn status(device: &IMMDevice) -> (&'static str, bool) {
    let Some(jack) = Jack::read(device) else {
        return if awaiting_reconnection() {
            ("tested", false)
        } else {
            ("unavailable", false)
        };
    };
    let connecting = jack.connection() == Connection::Connected;
    if let Some(session) = matching_session(&jack.key) {
        let phase = session.signal.phase();
        match phase {
            Phase::Confirmed if connecting => return ("confirmed", false),
            Phase::Confirmed => session.signal.update(|_| Phase::Invalid),
            Phase::WaitingForAudio | Phase::Playing | Phase::AwaitingUnplugEvent
                if Instant::now() < session.signal.deadline =>
            {
                return ("testing", false);
            }
            Phase::Unplugged | Phase::Reconnected if Instant::now() < session.signal.deadline => {
                return ("tested", connecting && phase == Phase::Reconnected);
            }
            _ => {}
        }
    }
    if awaiting_reconnection() {
        ("tested", false)
    } else if connecting {
        ("ready", false)
    } else {
        ("unavailable", false)
    }
}

pub(crate) struct TestJack {
    jack: Jack,
    session: Arc<Session>,
}

pub(crate) fn begin_test(device: &IMMDevice) -> Result<TestJack, &'static str> {
    let jack = Jack::read(device)
        .filter(|jack| jack.connection() == Connection::Connected)
        .ok_or("private_jack_unavailable")?;
    clear();
    let session = monitor(jack.key.clone()).ok_or("private_jack_monitor_unavailable")?;
    if jack.connection() != Connection::Connected
        || session.signal.phase() != Phase::WaitingForAudio
    {
        return Err("private_jack_disconnected");
    }
    *SESSION.lock().map_err(|_| "private_jack_unavailable")? = Some(Arc::clone(&session));
    Ok(TestJack { jack, session })
}

impl TestJack {
    pub(crate) fn is_current(&self) -> bool {
        let signal = &self.session.signal;
        if !matches!(signal.phase(), Phase::WaitingForAudio | Phase::Playing)
            || Instant::now() >= signal.deadline
        {
            return false;
        }
        match self.jack.connection() {
            Connection::Connected => {
                matches!(signal.phase(), Phase::WaitingForAudio | Phase::Playing)
            }
            Connection::Disconnected => {
                signal.update(|phase| match phase {
                    Phase::Playing => Phase::AwaitingUnplugEvent,
                    other => other,
                });
                false
            }
            Connection::Unknown => false,
        }
    }

    pub(crate) fn record_output_started(&self) {
        self.session.signal.update(|phase| match phase {
            Phase::WaitingForAudio => Phase::Playing,
            other => other,
        });
    }

    pub(crate) fn record_output_ended(&self) {
        self.session.signal.update(|phase| match phase {
            Phase::Playing | Phase::WaitingForAudio => Phase::Invalid,
            other => other,
        });
    }

    pub(crate) fn observed_disconnect(&self) -> bool {
        let start = Instant::now();
        loop {
            match self.session.signal.phase() {
                Phase::Unplugged | Phase::Reconnected => return true,
                Phase::AwaitingUnplugEvent if start.elapsed() < DISCONNECT_EVENT_GRACE => {
                    thread::sleep(Duration::from_millis(10));
                }
                _ => return false,
            }
        }
    }
}

impl Drop for TestJack {
    fn drop(&mut self) {
        self.record_output_ended();
        // An unplug after this handle is gone cannot count toward the test.
        self.session.signal.update(|phase| match phase {
            Phase::AwaitingUnplugEvent => Phase::Invalid,
            other => other,
        });
    }
}

pub(crate) fn confirm_test(device: &IMMDevice) -> Result<(), &'static str> {
    let jack = Jack::read(device)
        .filter(|jack| jack.connection() == Connection::Connected)
        .ok_or("private_jack_unavailable")?;
    let session = matching_session(&jack.key).ok_or("private_jack_test_required")?;
    let signal = &session.signal;
    if Instant::now() >= signal.deadline {
        return Err("private_jack_test_required");
    }
    let mut phase = signal
        .phase
        .lock()
        .map_err(|_| "private_jack_unavailable")?;
    if *phase != Phase::Reconnected {
        return Err("private_jack_test_required");
    }
    *phase = Phase::Confirmed;
    drop(phase);
    let _ = signal.wake.try_send(());
    Ok(())
}

pub(crate) struct ConfirmedJack {
    jack: Jack,
    session: Arc<Session>,
}

pub(crate) fn confirmed_route(device: &IMMDevice) -> Option<ConfirmedJack> {
    let jack = Jack::read(device)?;
    let session = matching_session(&jack.key)?;
    let guard = ConfirmedJack { jack, session };
    guard.is_current().then_some(guard)
}

impl ConfirmedJack {
    pub(crate) fn is_current(&self) -> bool {
        let signal = &self.session.signal;
        if signal.phase() != Phase::Confirmed {
            return false;
        }
        if self.jack.connection() != Connection::Connected {
            signal.update(|_| Phase::Invalid);
            return false;
        }
        signal.phase() == Phase::Confirmed
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_unplug_after_audio_and_reconnect_can_unlock_confirmation() {
        assert_eq!(
            Phase::WaitingForAudio.endpoint_change(EndpointChange::Unplugged),
            Phase::Invalid
        );
        assert_eq!(
            Phase::Playing.endpoint_change(EndpointChange::Unplugged),
            Phase::Unplugged
        );
        assert_eq!(
            Phase::AwaitingUnplugEvent.endpoint_change(EndpointChange::Unplugged),
            Phase::Unplugged
        );
        assert_eq!(
            Phase::Unplugged.endpoint_change(EndpointChange::Active),
            Phase::Reconnected
        );
    }

    #[test]
    fn endpoint_change_revokes_existing_confirmation() {
        for change in [
            EndpointChange::Unplugged,
            EndpointChange::Other,
            EndpointChange::Active,
        ] {
            assert_eq!(Phase::Confirmed.endpoint_change(change), Phase::Invalid);
        }
        assert_eq!(
            Phase::Invalid.endpoint_change(EndpointChange::Active),
            Phase::Invalid
        );
    }
}
