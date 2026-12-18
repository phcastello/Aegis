// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

use std::time::Duration;
use tokio::sync::Semaphore;

pub const RECENT_INPUT_MS: u64 = 45_000;
const MAX_REPORT_AGE_MS: u64 = 86_400_000;
static QUERY: Semaphore = Semaphore::const_new(1);

pub async fn idle_age_ms() -> Option<u64> {
    let permit = QUERY.try_acquire().ok()?;
    let result = tokio::time::timeout(
        Duration::from_secs(2),
        tokio::task::spawn_blocking(move || {
            let _permit = permit;
            read_idle_age_ms()
        }),
    )
    .await
    .ok()?
    .ok()??;
    Some(result.min(MAX_REPORT_AGE_MS))
}

#[cfg(windows)]
fn read_idle_age_ms() -> Option<u64> {
    use windows::Win32::{
        Foundation::HANDLE,
        System::{
            RemoteDesktop::{ProcessIdToSessionId, WTSGetActiveConsoleSessionId},
            StationsAndDesktops::{
                CloseDesktop, GetUserObjectInformationW, OpenInputDesktop, DESKTOP_CONTROL_FLAGS,
                DESKTOP_READOBJECTS, UOI_NAME,
            },
            SystemInformation::GetTickCount,
        },
        UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO},
    };

    let mut session = u32::MAX;
    // Only the local console user may qualify. In a disconnected session
    // OpenInputDesktop can return the desktop retained for a future reconnect.
    unsafe { ProcessIdToSessionId(std::process::id(), &mut session) }.ok()?;
    if session == u32::MAX || session != unsafe { WTSGetActiveConsoleSessionId() } {
        return None;
    }

    let desktop =
        unsafe { OpenInputDesktop(DESKTOP_CONTROL_FLAGS(0), false, DESKTOP_READOBJECTS) }.ok()?;
    let mut name = [0u16; 32];
    let result = unsafe {
        GetUserObjectInformationW(
            HANDLE(desktop.0),
            UOI_NAME,
            Some(name.as_mut_ptr().cast()),
            std::mem::size_of_val(&name) as u32,
            None,
        )
    };
    unsafe { CloseDesktop(desktop) }.ok()?;
    result.ok()?;
    let end = name.iter().position(|character| *character == 0)?;
    if !String::from_utf16(&name[..end])
        .ok()?
        .eq_ignore_ascii_case("default")
    {
        return None;
    }

    let mut input = LASTINPUTINFO {
        cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
        dwTime: 0,
    };
    if !unsafe { GetLastInputInfo(&mut input) }.as_bool() {
        return None;
    }
    Some(u64::from(
        unsafe { GetTickCount() }.wrapping_sub(input.dwTime),
    ))
}

#[cfg(target_os = "linux")]
fn read_idle_age_ms() -> Option<u64> {
    use gtk::{
        gio::{bus_get_sync, BusType, Cancellable, DBusCallFlags},
        glib::{variant::ToVariant, Variant},
    };
    use std::collections::HashMap;

    if !std::env::var("XDG_CURRENT_DESKTOP")
        .ok()?
        .split(':')
        .any(|desktop| desktop.eq_ignore_ascii_case("gnome"))
        || std::env::var_os("DBUS_SESSION_BUS_ADDRESS").is_none()
    {
        return None;
    }

    // A session can report recent input while the lock screen is being shown.
    // Require logind's local, active graphical session and GNOME's unlocked state.
    let system_bus = bus_get_sync(BusType::System, None::<&Cancellable>).ok()?;
    let (session,) = system_bus
        .call_sync(
            Some("org.freedesktop.login1"),
            "/org/freedesktop/login1/session/auto",
            "org.freedesktop.DBus.Properties",
            "GetAll",
            Some(&("org.freedesktop.login1.Session",).to_variant()),
            None,
            DBusCallFlags::NO_AUTO_START,
            350,
            None::<&Cancellable>,
        )
        .ok()?
        .get::<(HashMap<String, Variant>,)>()?;
    if !session_accepts_activity(&session) {
        return None;
    }

    let session_bus = bus_get_sync(BusType::Session, None::<&Cancellable>).ok()?;
    let (locked,) = session_bus
        .call_sync(
            Some("org.gnome.ScreenSaver"),
            "/org/gnome/ScreenSaver",
            "org.gnome.ScreenSaver",
            "GetActive",
            None,
            None,
            DBusCallFlags::NO_AUTO_START,
            350,
            None::<&Cancellable>,
        )
        .ok()?
        .get::<(bool,)>()?;
    if locked {
        return None;
    }

    let (idle,) = session_bus
        .call_sync(
            Some("org.gnome.Mutter.IdleMonitor"),
            "/org/gnome/Mutter/IdleMonitor/Core",
            "org.gnome.Mutter.IdleMonitor",
            "GetIdletime",
            None,
            None,
            DBusCallFlags::NO_AUTO_START,
            350,
            None::<&Cancellable>,
        )
        .ok()?
        .get::<(u64,)>()?;
    Some(idle)
}

#[cfg(target_os = "linux")]
fn session_accepts_activity(
    session: &std::collections::HashMap<String, gtk::glib::Variant>,
) -> bool {
    let flag = |name: &str| session.get(name)?.get::<bool>();
    flag("Active") == Some(true)
        && flag("LockedHint") == Some(false)
        && flag("Remote") == Some(false)
        && matches!(
            session.get("Type").and_then(gtk::glib::Variant::str),
            Some("wayland" | "x11")
        )
}

#[cfg(all(test, target_os = "linux"))]
mod tests {
    use super::session_accepts_activity;
    use gtk::glib::variant::ToVariant;

    #[test]
    fn only_known_unlocked_active_local_graphical_sessions_qualify() {
        let session = [
            ("Active".into(), true.to_variant()),
            ("LockedHint".into(), false.to_variant()),
            ("Remote".into(), false.to_variant()),
            ("Type".into(), "wayland".to_variant()),
        ]
        .into_iter()
        .collect::<std::collections::HashMap<_, _>>();
        assert!(session_accepts_activity(&session));
        for (property, incompatible) in [
            ("Active", false.to_variant()),
            ("LockedHint", true.to_variant()),
            ("Remote", true.to_variant()),
            ("Type", "tty".to_variant()),
        ] {
            let mut candidate = session.clone();
            candidate.remove(property);
            assert!(!session_accepts_activity(&candidate));
            candidate.insert(property.into(), incompatible);
            assert!(!session_accepts_activity(&candidate));
        }
    }
}
