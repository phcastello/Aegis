// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

use crate::{desktop_private_speech, windows_private_jack as jack};
use serde::Serialize;
use std::sync::atomic::{AtomicBool, Ordering};
use tauri::{AppHandle, Emitter, WebviewWindow};
use windows::Win32::{
    Foundation::{HWND, LPARAM, LRESULT, WPARAM},
    Media::Audio::{eMultimedia, eRender, IMMDevice, IMMDeviceEnumerator, MMDeviceEnumerator},
    System::{
        Com::{
            CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_ALL, COINIT_APARTMENTTHREADED,
        },
        RemoteDesktop::{
            WTSRegisterSessionNotification, WTSUnRegisterSessionNotification,
            NOTIFY_FOR_THIS_SESSION,
        },
    },
    UI::{
        Shell::{DefSubclassProc, RemoveWindowSubclass, SetWindowSubclass},
        WindowsAndMessaging::{
            PBT_APMRESUMEAUTOMATIC, PBT_APMRESUMECRITICAL, PBT_APMRESUMESUSPEND, PBT_APMSUSPEND,
            WM_NCDESTROY, WM_POWERBROADCAST, WM_WTSSESSION_CHANGE,
        },
    },
};

static SESSION_NOTIFICATIONS_READY: AtomicBool = AtomicBool::new(false);
const SUBCLASS_ID: usize = 1;

pub(crate) fn initialize(app: &AppHandle, hwnd: HWND) {
    // The window is owned by this thread and stays alive while hidden in the tray.
    unsafe {
        if !SetWindowSubclass(hwnd, Some(session_callback), SUBCLASS_ID, 0).as_bool() {
            return;
        }
        if WTSRegisterSessionNotification(hwnd, NOTIFY_FOR_THIS_SESSION).is_err() {
            let _ = RemoveWindowSubclass(hwnd, Some(session_callback), SUBCLASS_ID);
            return;
        }
    }
    let app = app.clone();
    jack::set_change_listener(move || {
        let _ = app.emit("aegis-windows-private-jack-changed", ());
    });
    SESSION_NOTIFICATIONS_READY.store(true, Ordering::Release);
}

unsafe extern "system" fn session_callback(
    hwnd: HWND,
    message: u32,
    wparam: WPARAM,
    lparam: LPARAM,
    subclass: usize,
    _data: usize,
) -> LRESULT {
    if message == WM_NCDESTROY {
        SESSION_NOTIFICATIONS_READY.store(false, Ordering::Release);
        jack::invalidate();
        let _ = WTSUnRegisterSessionNotification(hwnd);
        let _ = RemoveWindowSubclass(hwnd, Some(session_callback), subclass);
    } else if message == WM_WTSSESSION_CHANGE
        || message == WM_POWERBROADCAST
            && matches!(
                wparam.0 as u32,
                PBT_APMSUSPEND
                    | PBT_APMRESUMEAUTOMATIC
                    | PBT_APMRESUMECRITICAL
                    | PBT_APMRESUMESUSPEND
            )
    {
        jack::invalidate();
    }
    DefSubclassProc(hwnd, message, wparam, lparam)
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct PrivateJackStatus {
    state: &'static str,
    can_confirm: bool,
}

impl PrivateJackStatus {
    const UNAVAILABLE: Self = Self {
        state: "unavailable",
        can_confirm: false,
    };
}

struct Apartment;

impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { CoUninitialize() }
    }
}

fn using_default_device<T>(
    action: impl FnOnce(&IMMDevice) -> Result<T, &'static str>,
) -> Result<T, &'static str> {
    unsafe { CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok() }
        .map_err(|_| "private_jack_unavailable")?;
    let _apartment = Apartment;
    let device = unsafe {
        CoCreateInstance::<_, IMMDeviceEnumerator>(&MMDeviceEnumerator, None, CLSCTX_ALL)
            .and_then(|devices| devices.GetDefaultAudioEndpoint(eRender, eMultimedia))
    }
    .map_err(|_| "private_jack_unavailable")?;
    action(&device)
}

fn read_status(device: &IMMDevice) -> Result<PrivateJackStatus, &'static str> {
    let (state, can_confirm) = jack::status(device);
    Ok(PrivateJackStatus { state, can_confirm })
}

#[tauri::command]
pub(crate) async fn node_windows_private_jack(
    app: AppHandle,
    window: WebviewWindow,
    operation: String,
) -> Result<PrivateJackStatus, &'static str> {
    if !SESSION_NOTIFICATIONS_READY.load(Ordering::Acquire) {
        return Ok(PrivateJackStatus::UNAVAILABLE);
    }
    if matches!(operation.as_str(), "test" | "confirm")
        && (window.label() != "main"
            || !window.is_focused().unwrap_or(false)
            || !window.is_visible().unwrap_or(false)
            || window.is_minimized().unwrap_or(true))
    {
        return Err("private_jack_foreground_required");
    }

    match operation.as_str() {
        "status" => {}
        "test" => desktop_private_speech::test_windows_private_jack(app).await?,
        "confirm" => {
            return tauri::async_runtime::spawn_blocking(|| {
                using_default_device(|device| {
                    jack::confirm_test(device)?;
                    read_status(device)
                })
            })
            .await
            .map_err(|_| "private_jack_unavailable")?;
        }
        "clear" => jack::clear(),
        _ => return Err("private_jack_invalid_operation"),
    }
    Ok(
        tauri::async_runtime::spawn_blocking(|| using_default_device(read_status))
            .await
            .ok()
            .and_then(Result::ok)
            .unwrap_or_else(|| {
                if jack::awaiting_reconnection() {
                    PrivateJackStatus {
                        state: "tested",
                        can_confirm: false,
                    }
                } else {
                    PrivateJackStatus::UNAVAILABLE
                }
            }),
    )
}
