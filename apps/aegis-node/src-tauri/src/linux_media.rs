// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! One reminder-time MPRIS check on the current desktop session bus.
use gtk::{
    gio::{bus_get_sync, prelude::CancellableExt, BusType, Cancellable, DBusCallFlags},
    glib::{variant::ToVariant, Variant, VariantTy},
};
use std::time::Duration;
use tokio::sync::Semaphore;

const PLAYER_PREFIX: &str = "org.mpris.MediaPlayer2.";
const MAX_PLAYERS: usize = 6;
const QUERY_BUDGET: Duration = Duration::from_millis(600);
static QUERY: Semaphore = Semaphore::const_new(1);

pub(crate) async fn playing() -> bool {
    if std::env::var_os("DBUS_SESSION_BUS_ADDRESS").is_none() {
        return false;
    }
    let Ok(permit) = QUERY.try_acquire() else {
        return false;
    };
    let cancellable = Cancellable::new();
    let worker_cancellable = cancellable.clone();
    let read = tokio::task::spawn_blocking(move || {
        let _permit = permit;
        read_playing(&worker_cancellable).unwrap_or(false)
    });
    match tokio::time::timeout(QUERY_BUDGET, read).await {
        Ok(Ok(playing)) => playing,
        _ => {
            cancellable.cancel();
            false
        }
    }
}

fn read_playing(cancellable: &Cancellable) -> Option<bool> {
    let session = bus_get_sync(BusType::Session, Some(cancellable)).ok()?;
    let (names,) = session
        .call_sync(
            Some("org.freedesktop.DBus"),
            "/org/freedesktop/DBus",
            "org.freedesktop.DBus",
            "ListNames",
            None,
            VariantTy::new("(as)").ok(),
            DBusCallFlags::NO_AUTO_START,
            130,
            Some(cancellable),
        )
        .ok()?
        .get::<(Vec<String>,)>()?;

    let property = &("org.mpris.MediaPlayer2.Player", "PlaybackStatus").to_variant();
    Some(
        names
            .iter()
            .filter(|name| name.starts_with(PLAYER_PREFIX) && name.len() > PLAYER_PREFIX.len())
            .take(MAX_PLAYERS)
            .any(|name| {
                session
                    .call_sync(
                        Some(name),
                        "/org/mpris/MediaPlayer2",
                        "org.freedesktop.DBus.Properties",
                        "Get",
                        Some(property),
                        VariantTy::new("(v)").ok(),
                        DBusCallFlags::NO_AUTO_START,
                        70,
                        Some(cancellable),
                    )
                    .is_ok_and(|reply| is_playing(&reply))
            }),
    )
}

fn is_playing(reply: &Variant) -> bool {
    reply.type_().as_str() == "(v)"
        && reply
            .get::<(Variant,)>()
            .is_some_and(|(status,)| status.str() == Some("Playing"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_a_playing_status_in_the_property_reply_is_active() {
        assert!(is_playing(&("Playing".to_variant(),).to_variant()));
        for inactive in [
            ("Paused".to_variant(),).to_variant(),
            ("Stopped".to_variant(),).to_variant(),
            ("playing".to_variant(),).to_variant(),
            ("Playing",).to_variant(),
            (true.to_variant(),).to_variant(),
        ] {
            assert!(!is_playing(&inactive));
        }
    }
}
