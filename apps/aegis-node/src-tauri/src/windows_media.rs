// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

//! Read the current Windows media state only when a reminder needs it.
use std::time::{Duration, Instant};
use tokio::{runtime::Handle, sync::Semaphore};
use windows::{
    Media::Control::{
        GlobalSystemMediaTransportControlsSessionManager as MediaManager,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus as PlaybackStatus,
    },
    Win32::System::WinRT::{RoInitialize, RoUninitialize, RO_INIT_MULTITHREADED},
};

const QUERY_BUDGET: Duration = Duration::from_millis(750);
const MAX_SESSIONS: u32 = 32;
static QUERY: Semaphore = Semaphore::const_new(1);

pub(crate) async fn playing() -> bool {
    let Ok(permit) = QUERY.try_acquire() else {
        return false;
    };
    let deadline = Instant::now() + QUERY_BUDGET;
    let runtime = Handle::current();
    let lookup = tokio::task::spawn_blocking(move || {
        // Keep the permit if an OS call is still blocked after the caller times out.
        let _permit = permit;
        read_playing(runtime, deadline).unwrap_or(false)
    });
    matches!(
        tokio::time::timeout_at(deadline.into(), lookup).await,
        Ok(Ok(true))
    )
}

fn read_playing(runtime: Handle, deadline: Instant) -> Option<bool> {
    if Instant::now() >= deadline {
        return None;
    }
    unsafe { RoInitialize(RO_INIT_MULTITHREADED) }.ok()?;
    let _apartment = MediaApartment;
    let operation = MediaManager::RequestAsync().ok()?;
    let manager = match runtime
        .block_on(async { tokio::time::timeout_at(deadline.into(), operation.clone()).await })
    {
        Ok(result) => result.ok()?,
        Err(_) => {
            let _ = operation.Cancel();
            return None;
        }
    };
    let sessions = manager.GetSessions().ok()?;
    for index in 0..sessions.Size().ok()?.min(MAX_SESSIONS) {
        if Instant::now() >= deadline {
            return None;
        }
        let status = sessions
            .GetAt(index)
            .and_then(|session| session.GetPlaybackInfo())
            .and_then(|info| info.PlaybackStatus());
        if status.ok() == Some(PlaybackStatus::Playing) {
            return Some(Instant::now() < deadline);
        }
    }
    Some(false)
}

struct MediaApartment;
impl Drop for MediaApartment {
    fn drop(&mut self) {
        unsafe { RoUninitialize() }
    }
}

#[cfg(test)]
mod tests {
    use super::{playing, QUERY};

    #[tokio::test]
    async fn a_busy_media_query_does_not_queue_another_os_read() {
        let _in_flight = QUERY.try_acquire().unwrap();
        assert!(!playing().await);
    }
}
