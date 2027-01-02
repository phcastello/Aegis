// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! Closed native hands-free controls. Audio and credentials never cross WebView IPC.
use serde_json::{json, Value};
#[cfg(any(windows, target_os = "linux"))]
use std::path::PathBuf;

#[derive(Debug, serde::Serialize)]
pub struct HandsFreeError {
    code: &'static str,
}
impl HandsFreeError {
    fn new(code: &'static str) -> Self {
        Self { code }
    }
}

fn battery_start_payload(mode: Option<&str>) -> Result<Value, HandsFreeError> {
    let mode = mode.ok_or_else(|| HandsFreeError::new("invalid_request"))?;
    if !matches!(mode, "off" | "capture_only" | "detection") { return Err(HandsFreeError::new("invalid_request")); }
    Ok(json!({"mode": mode}))
}

/// Closed controls of the "Teste com música" screen. The answer is one of three fixed words, never free text.
#[cfg_attr(any(windows, target_os = "linux"), allow(dead_code))]
fn music_test_control(operation: &str, answer: Option<&str>) -> Result<Option<(&'static str, Value)>, HandsFreeError> {
    Ok(Some(match operation {
        "musicTestState" => ("handsFreeMusicTestState", json!({})),
        "musicTestStart" => ("handsFreeMusicTestStart", json!({})),
        "musicTestStop" => ("handsFreeMusicTestStop", json!({})),
        "musicTestRecord" => ("handsFreeMusicTestRecord", json!({})),
        "musicTestRecordEnd" => ("handsFreeMusicTestRecordEnd", json!({})),
        "musicTestSend" => ("handsFreeMusicTestSend", json!({})),
        "musicTestAnswer" => {
            let answer = answer.ok_or_else(|| HandsFreeError::new("invalid_request"))?;
            if !matches!(answer, "same" | "little" | "much") { return Err(HandsFreeError::new("invalid_request")); }
            ("handsFreeMusicTestAnswer", json!({"answer": answer}))
        }
        _ => return Ok(None),
    }))
}

/// Closed controls of the "Gravar chamadas" screen. Only fixed words and one id ever reach the phone.
fn call_record_control(operation: &str, arg: Option<&str>) -> Result<Option<(&'static str, Value)>, HandsFreeError> {
    let bad = || HandsFreeError::new("invalid_request");
    let id = |value: Option<&str>| -> Result<String, HandsFreeError> {
        let value = value.ok_or_else(bad)?;
        if value == "all" || (value.len() == 36 && value.chars().all(|c| c.is_ascii_hexdigit() || c == '-')) { Ok(value.to_string()) } else { Err(bad()) }
    };
    Ok(Some(match operation {
        "callRecordState" => ("handsFreeCallRecordState", json!({})),
        "callRecordPause" => ("handsFreeCallRecordPause", json!({})),
        "callRecordEnd" => ("handsFreeCallRecordEnd", json!({})),
        "callRecordList" => ("handsFreeCallRecordList", json!({})),
        "callRecordSend" => ("handsFreeCallRecordSend", json!({})),
        "callRecordClip" => ("handsFreeCallRecordClip", json!({"id": id(arg).and_then(|v| if v == "all" { Err(bad()) } else { Ok(v) })?})),
        "callRecordDiscard" => ("handsFreeCallRecordDiscard", json!({"id": id(arg)?})),
        "callRecordStart" => {
            // Empty means: continue the paused block. Otherwise "situation|speaker|word|count", every part checked here.
            let Some(arg) = arg.filter(|a| !a.is_empty()) else { return Ok(Some(("handsFreeCallRecordStart", json!({})))) };
            let parts: Vec<&str> = arg.split('|').collect();
            let [situation, speaker, word, count] = parts.as_slice() else { return Err(bad()) };
            let count: u32 = count.parse().map_err(|_| bad())?;
            if !matches!(*situation, "near" | "far" | "other_room" | "tv_on" | "shower" | "fan" | "quiet_voice" | "sleepy" | "hurry" | "street" | "other")
                || !matches!(*speaker, "me" | "other_man" | "woman") || !matches!(*word, "aegis" | "other") || !(1..=50).contains(&count) { return Err(bad()); }
            ("handsFreeCallRecordStart", json!({"situation": situation, "speaker": speaker, "withCall": *word == "aegis", "target": count}))
        }
        _ => return Ok(None),
    }))
}

/// Closed controls of the "Teste de eco" screen (phone only). Only fixed words, one of three way names and one id ever reach the phone.
#[cfg_attr(any(windows, target_os = "linux"), allow(dead_code))]
fn echo_test_control(operation: &str, arg: Option<&str>) -> Result<Option<(&'static str, Value)>, HandsFreeError> {
    let bad = || HandsFreeError::new("invalid_request");
    let id = |value: Option<&str>| -> Result<String, HandsFreeError> {
        let value = value.ok_or_else(bad)?;
        if value == "all" || (value.len() == 36 && value.chars().all(|c| c.is_ascii_hexdigit() || c == '-')) { Ok(value.to_string()) } else { Err(bad()) }
    };
    Ok(Some(match operation {
        "echoTestState" => ("handsFreeEchoTestState", json!({})),
        "echoTestPause" => ("handsFreeEchoTestPause", json!({})),
        "echoTestEnd" => ("handsFreeEchoTestEnd", json!({})),
        "echoTestList" => ("handsFreeEchoTestList", json!({})),
        "echoTestSend" => ("handsFreeEchoTestSend", json!({})),
        "echoTestClip" => ("handsFreeEchoTestClip", json!({"id": id(arg).and_then(|v| if v == "all" { Err(bad()) } else { Ok(v) })?})),
        "echoTestDiscard" => ("handsFreeEchoTestDiscard", json!({"id": id(arg)?})),
        "echoTestStart" => {
            // Empty means: continue the paused way. Otherwise one of the three way names.
            let Some(way) = arg.filter(|a| !a.is_empty()) else { return Ok(Some(("handsFreeEchoTestStart", json!({})))) };
            if !matches!(way, "speaker_builtin" | "speaker_own" | "headphones") { return Err(bad()); }
            ("handsFreeEchoTestStart", json!({"way": way}))
        }
        _ => return Ok(None),
    }))
}

fn battery_auto_control(operation: &str) -> Result<(&'static str, Value), HandsFreeError> {
    match operation {
        "batteryAutoStart" => Ok(("handsFreeBatteryAutoStart", json!({"validation":false}))),
        "batteryAutoValidate" => Ok(("handsFreeBatteryAutoStart", json!({"validation":true}))),
        "batteryAutoCancel" => Ok(("handsFreeBatteryAutoCancel", json!({}))),
        _ => Err(HandsFreeError::new("invalid_request")),
    }
}

#[cfg(any(windows, target_os = "linux"))]
fn save_wake_report(app: &tauri::AppHandle, report: &Value) -> Result<(), HandsFreeError> {
    let date = chrono::Local::now().format("%Y-%m-%d_%H-%M-%S");
    let name = format!("aegis-hands-free-{}-{date}.json", std::env::consts::OS);
    let Some(path) = choose_wake_report_path(app, &name)? else {
        return Ok(());
    };
    let directory = path
        .parent()
        .ok_or_else(|| HandsFreeError::new("report_save_failed"))?;
    let mut output = tempfile::NamedTempFile::new_in(directory)
        .map_err(|_| HandsFreeError::new("report_save_failed"))?;
    serde_json::to_writer_pretty(&mut output, report)
        .map_err(|_| HandsFreeError::new("report_save_failed"))?;
    output
        .as_file()
        .sync_all()
        .map_err(|_| HandsFreeError::new("report_save_failed"))?;
    output
        .persist(path)
        .map_err(|_| HandsFreeError::new("report_save_failed"))?;
    Ok(())
}

#[cfg(target_os = "linux")]
fn choose_wake_report_path(
    app: &tauri::AppHandle,
    name: &str,
) -> Result<Option<PathBuf>, HandsFreeError> {
    use gtk::prelude::*;
    use tauri::Manager;

    let app_handle = app.clone();
    let name = name.to_owned();
    let (send, receive) = std::sync::mpsc::channel();
    app.run_on_main_thread(move || {
        let parent = app_handle
            .get_webview_window("main")
            .and_then(|window| window.gtk_window().ok());
        let dialog = gtk::FileChooserNative::new(
            Some("Salvar relatório de latência do hands-free"),
            parent.as_ref(),
            gtk::FileChooserAction::Save,
            Some("Salvar"),
            Some("Cancelar"),
        );
        let filter = gtk::FileFilter::new();
        filter.set_name(Some("Relatório JSON (*.json)"));
        filter.add_pattern("*.json");
        dialog.add_filter(filter);
        dialog.set_current_name(&name);
        dialog.set_do_overwrite_confirmation(true);
        dialog.set_modal(true);
        let result = if dialog.run() == gtk::ResponseType::Accept {
            dialog
                .filename()
                .map(Some)
                .ok_or_else(|| HandsFreeError::new("report_save_failed"))
        } else {
            Ok(None)
        };
        dialog.destroy();
        let _ = send.send(result);
    })
    .map_err(|_| HandsFreeError::new("report_save_failed"))?;
    receive
        .recv()
        .map_err(|_| HandsFreeError::new("report_save_failed"))?
}

#[cfg(windows)]
fn choose_wake_report_path(
    app: &tauri::AppHandle,
    name: &str,
) -> Result<Option<PathBuf>, HandsFreeError> {
    use std::{ffi::OsString, os::windows::ffi::OsStringExt};
    use tauri::Manager;
    use windows::{
        core::{PCWSTR, PWSTR},
        Win32::{Foundation::HWND, UI::Controls::Dialogs::*},
    };

    let mut path = vec![0u16; 32768];
    for (target, unit) in path.iter_mut().zip(name.encode_utf16()) {
        *target = unit;
    }
    let title: Vec<_> = "Salvar relatório de latência do hands-free\0"
        .encode_utf16()
        .collect();
    let filter: Vec<_> = "Relatório JSON (*.json)\0*.json\0\0"
        .encode_utf16()
        .collect();
    let owner = app
        .get_webview_window("main")
        .and_then(|window| window.hwnd().ok())
        .map_or(HWND::default(), |hwnd| HWND(hwnd.0));
    let mut dialog = OPENFILENAMEW {
        lStructSize: std::mem::size_of::<OPENFILENAMEW>() as u32,
        hwndOwner: owner,
        lpstrTitle: PCWSTR(title.as_ptr()),
        lpstrFilter: PCWSTR(filter.as_ptr()),
        lpstrFile: PWSTR(path.as_mut_ptr()),
        nMaxFile: path.len() as u32,
        Flags: OFN_PATHMUSTEXIST
            | OFN_OVERWRITEPROMPT
            | OFN_NOREADONLYRETURN
            | OFN_NOCHANGEDIR
            | OFN_EXPLORER
            | OFN_DONTADDTORECENT,
        ..Default::default()
    };
    // The title, filter and path buffers remain live throughout the native call.
    if !unsafe { GetSaveFileNameW(&mut dialog) }.as_bool() {
        return if unsafe { CommDlgExtendedError() }.0 == 0 {
            Ok(None)
        } else {
            Err(HandsFreeError::new("report_save_failed"))
        };
    }
    let end = path
        .iter()
        .position(|n| *n == 0)
        .filter(|end| *end > 0)
        .ok_or_else(|| HandsFreeError::new("report_save_failed"))?;
    Ok(Some(OsString::from_wide(&path[..end]).into()))
}

#[tauri::command]
pub async fn node_hands_free(
    app: tauri::AppHandle,
    operation: String,
    enabled: Option<bool>,
    diagnostic: Option<bool>,
    battery_mode: Option<String>,
    collection_enabled: Option<bool>,
    collection_limit_mi_b: Option<u32>,
    lease_id: Option<String>,
    audio_kind: Option<String>,
    turn_id: Option<String>,
    assistant_message_id: Option<String>,
    speech_request_id: Option<String>,
    music_answer: Option<String>,
    call_arg: Option<String>,
) -> Result<Value, HandsFreeError> {
    #[cfg(any(windows, target_os = "linux"))]
    {
        let _ = (battery_mode, collection_enabled, collection_limit_mi_b, audio_kind, turn_id, assistant_message_id, speech_request_id, music_answer);
        return tauri::async_runtime::spawn_blocking(move || {
            // The echo test measures the phone's speaker and microphone: a computer has no such screen.
            if operation.starts_with("echoTest") { return Err(HandsFreeError::new("invalid_request")); }
            if operation.starts_with("callRecord") {
                let (method, payload) = call_record_control(&operation, call_arg.as_deref())?.ok_or_else(|| HandsFreeError::new("invalid_request"))?;
                return crate::desktop_call_record::operate(&app, method, &payload).map_err(HandsFreeError::new);
            }
            use tauri::Manager;
            #[cfg(windows)]
            let control = app.state::<crate::windows_hands_free::WindowsHandsFree>();
            #[cfg(target_os = "linux")]
            let control = app.state::<crate::linux_hands_free::LinuxHandsFree>();
            if operation == "timingExport" {
                save_wake_report(&app, &control.export_wake_report())?;
                return control
                    .operate("state", None, None, None)
                    .map_err(HandsFreeError::new);
            }
            control.operate(&operation, enabled, diagnostic, lease_id).map_err(HandsFreeError::new)
        }).await.map_err(|_| HandsFreeError::new("native_failure"))?;
    }
    #[cfg(not(any(windows, target_os = "linux")))]
    {
    let (method, payload) = match operation.as_str() {
        "musicTestState" | "musicTestStart" | "musicTestAnswer" | "musicTestStop" | "musicTestSend" | "musicTestRecord" | "musicTestRecordEnd" => {
            music_test_control(operation.as_str(), music_answer.as_deref())?.ok_or_else(|| HandsFreeError::new("invalid_request"))?
        }
        op if op.starts_with("callRecord") => {
            call_record_control(op, call_arg.as_deref())?.ok_or_else(|| HandsFreeError::new("invalid_request"))?
        }
        op if op.starts_with("echoTest") => {
            echo_test_control(op, call_arg.as_deref())?.ok_or_else(|| HandsFreeError::new("invalid_request"))?
        }
        "state" => ("handsFreeState", json!({})),
        "conversationChanges" => ("conversationChanges", json!({})),
        "configure" => (
            "handsFreeConfigure",
            json!({"enabled": enabled.ok_or_else(|| HandsFreeError::new("invalid_request"))?, "diagnostic": diagnostic.unwrap_or(false)}),
        ),
        "batteryStart" => ("handsFreeBatteryStart", battery_start_payload(battery_mode.as_deref())?),
        "batteryFinish" => ("handsFreeBatteryFinish", json!({})),
        "batteryAutoStart" | "batteryAutoValidate" | "batteryAutoCancel" => battery_auto_control(operation.as_str())?,
        "cancel" => ("handsFreeCancel", json!({})),
        "collectionSync" => ("handsFreeCollectionConfigure",
            json!({"syncEnabled":enabled.ok_or_else(|| HandsFreeError::new("invalid_request"))?})),
        "collectionConfigure" => {
            let limit = collection_limit_mi_b.ok_or_else(|| HandsFreeError::new("invalid_request"))?;
            if !(10..=2048).contains(&limit) { return Err(HandsFreeError::new("invalid_request")); }
            ("handsFreeCollectionConfigure", json!({"enabled":collection_enabled.ok_or_else(|| HandsFreeError::new("invalid_request"))?,"limitMiB":limit}))
        }
        "collectionDelete" => ("handsFreeCollectionDelete", json!({})),
        "manualAcquire" | "manualRelease" => {
            let id = lease_id.ok_or_else(|| HandsFreeError::new("invalid_request"))?;
            let id =
                uuid::Uuid::parse_str(&id).map_err(|_| HandsFreeError::new("invalid_request"))?;
            if id.is_nil() {
                return Err(HandsFreeError::new("invalid_request"));
            }
            let kind = audio_kind.as_deref().unwrap_or("capture");
            if !matches!(kind, "capture" | "playback") {
                return Err(HandsFreeError::new("invalid_request"));
            }
            (
                if operation == "manualAcquire" {
                    "handsFreeManualAcquire"
                } else {
                    "handsFreeManualRelease"
                },
                json!({"leaseId":id.to_string(),"kind":kind}),
            )
        }
        "playSpeech" | "stopSpeech" => {
            let checked_id = |value: Option<String>| -> Result<String, HandsFreeError> {
                let id = uuid::Uuid::parse_str(&value.ok_or_else(|| HandsFreeError::new("invalid_request"))?)
                    .map_err(|_| HandsFreeError::new("invalid_request"))?;
                if id.is_nil() { return Err(HandsFreeError::new("invalid_request")); }
                Ok(id.to_string())
            };
            let speech = checked_id(speech_request_id)?;
            let payload = if operation == "playSpeech" {
                json!({"turnId":checked_id(turn_id)?,"assistantMessageId":checked_id(assistant_message_id)?,"speechRequestId":speech})
            } else { json!({"speechRequestId":speech}) };
            #[cfg(target_os = "android")]
            {
                use tauri::Manager;
                let bridge = app.try_state::<crate::native_notifications::AndroidBridge>()
                    .ok_or_else(|| HandsFreeError::new("bridge_unavailable"))?;
                let method = if operation == "playSpeech" { "playNativeSpeech" } else { "stopNativeSpeech" };
                let result: Result<Value, _> = bridge.0.run_mobile_plugin_async(method, payload).await;
                return result.map_err(|_| HandsFreeError::new("native_failure"));
            }
            #[cfg(not(target_os = "android"))]
            { let _ = payload; return Err(HandsFreeError::new("unsupported")); }
        }
        "mediaReferenceStart" | "mediaReferenceStop" => {
            #[cfg(target_os = "android")]
            {
                use tauri::Manager;
                let method = if operation == "mediaReferenceStart" {
                    "requestHandsFreeMediaReference"
                } else {
                    "stopHandsFreeMediaReference"
                };
                let bridge = app.try_state::<crate::native_notifications::AndroidBridge>()
                    .ok_or_else(|| HandsFreeError::new("bridge_unavailable"))?;
                let result: Result<Value, _> = bridge.0.run_mobile_plugin_async(method, ()).await;
                return result.map_err(|_| HandsFreeError::new("native_failure"));
            }
            #[cfg(not(target_os = "android"))]
            return Err(HandsFreeError::new("unsupported"));
        }
        "permission" | "assistant" | "import" | "export" | "batteryExport" => {
            #[cfg(target_os = "android")]
            {
                use tauri::Manager;
                let method = match operation.as_str() {
                    "permission" => "requestHandsFreePermission",
                    "assistant" => "selectHandsFreeAssistant",
                    "import" => "importHandsFreeModel",
                    "export" => "exportHandsFreeMetrics",
                    _ => "exportHandsFreeBatteryMetrics",
                };
                let bridge = app
                    .try_state::<crate::native_notifications::AndroidBridge>()
                    .ok_or_else(|| HandsFreeError::new("bridge_unavailable"))?;
                let result: Result<Value, _> = bridge.0.run_mobile_plugin_async(method, ()).await;
                return result.map_err(|_| HandsFreeError::new("native_failure"));
            }
            #[cfg(not(target_os = "android"))]
            return Err(HandsFreeError::new("unsupported"));
        }
        _ => return Err(HandsFreeError::new("invalid_request")),
    };
    #[cfg(target_os = "android")]
    {
        let output = crate::native_notifications::android_call(&app, method, payload.to_string())
            .await
            .map_err(|code| {
                use crate::node_notification::AndroidDiagnosticCode as Code;
                HandsFreeError::new(match code {
                    Code::AndroidJniUnavailable => "bridge_unavailable",
                    Code::AndroidNativeTimeout => "timeout",
                    Code::AndroidPayloadParseFailed => "invalid_response",
                    _ => "native_failure",
                })
            })?;
        serde_json::from_str(&output).map_err(|_| HandsFreeError::new("invalid_response"))
    }
    #[cfg(not(target_os = "android"))]
    {
        let _ = (app, method, payload);
        Err(HandsFreeError::new("unsupported"))
    }
    }
}

#[cfg(test)]
mod battery_tests {
    use super::*;
    #[test]
    fn only_explicit_battery_modes_cross_the_native_boundary() {
        for mode in ["off", "capture_only", "detection"] {
            assert_eq!(battery_start_payload(Some(mode)).unwrap(), json!({"mode":mode}));
        }
    }
    #[test]
    fn missing_unknown_or_unbounded_battery_modes_are_rejected() {
        for mode in [None, Some(""), Some("diagnostic"), Some("off\n"), Some("/private/audio")] {
            assert_eq!(battery_start_payload(mode).unwrap_err().code, "invalid_request");
        }
    }
}

#[cfg(test)]
mod music_test_tests {
    use super::*;
    #[test]
    fn only_closed_echo_test_operations_reach_the_phone() {
        for (operation, method) in [("echoTestState", "handsFreeEchoTestState"), ("echoTestPause", "handsFreeEchoTestPause"), ("echoTestEnd", "handsFreeEchoTestEnd"),
            ("echoTestList", "handsFreeEchoTestList"), ("echoTestSend", "handsFreeEchoTestSend")] {
            assert_eq!(echo_test_control(operation, None).unwrap(), Some((method, json!({}))));
        }
        assert_eq!(echo_test_control("echoTestStart", None).unwrap(), Some(("handsFreeEchoTestStart", json!({}))));
        assert_eq!(echo_test_control("echoTestStart", Some("")).unwrap(), Some(("handsFreeEchoTestStart", json!({}))));
        for way in ["speaker_builtin", "speaker_own", "headphones"] {
            assert_eq!(echo_test_control("echoTestStart", Some(way)).unwrap(), Some(("handsFreeEchoTestStart", json!({"way": way}))));
        }
        for wrong in ["speaker", "headphones|x", "../x", "SPEAKER_OWN"] {
            assert_eq!(echo_test_control("echoTestStart", Some(wrong)).unwrap_err().code, "invalid_request", "{wrong}");
        }
        let id = "0f8fad5b-d9cb-469f-a165-70867728950e";
        assert_eq!(echo_test_control("echoTestClip", Some(id)).unwrap(), Some(("handsFreeEchoTestClip", json!({"id": id}))));
        assert!(echo_test_control("echoTestClip", Some("all")).is_err());
        assert_eq!(echo_test_control("echoTestDiscard", Some("all")).unwrap(), Some(("handsFreeEchoTestDiscard", json!({"id": "all"}))));
        assert!(echo_test_control("echoTestDiscard", Some("../x")).is_err());
        assert!(echo_test_control("echoTestDiscard", None).is_err());
        assert_eq!(echo_test_control("callRecordState", None).unwrap(), None);
    }

    #[test]
    fn only_closed_call_record_operations_reach_the_phone() {
        assert_eq!(call_record_control("callRecordState", None).unwrap(), Some(("handsFreeCallRecordState", json!({}))));
        assert_eq!(call_record_control("callRecordStart", Some("far|woman|aegis|20")).unwrap(),
            Some(("handsFreeCallRecordStart", json!({"situation":"far","speaker":"woman","withCall":true,"target":20}))));
        assert_eq!(call_record_control("callRecordStart", None).unwrap(), Some(("handsFreeCallRecordStart", json!({}))));
        for wrong in ["beach|me|aegis|20", "far|child|aegis|20", "far|me|title|20", "far|me|aegis|0", "far|me|aegis|51", "far|me|aegis", "far|me|aegis|x"] {
            assert_eq!(call_record_control("callRecordStart", Some(wrong)).unwrap_err().code, "invalid_request", "{wrong}");
        }
        let id = "0f8fad5b-d9cb-469f-a165-70867728950e";
        assert_eq!(call_record_control("callRecordClip", Some(id)).unwrap(), Some(("handsFreeCallRecordClip", json!({"id": id}))));
        assert!(call_record_control("callRecordClip", Some("all")).is_err());
        assert_eq!(call_record_control("callRecordDiscard", Some("all")).unwrap(), Some(("handsFreeCallRecordDiscard", json!({"id": "all"}))));
        assert!(call_record_control("callRecordDiscard", Some("../x")).is_err());
        assert!(call_record_control("callRecordDiscard", None).is_err());
        assert_eq!(call_record_control("state", None).unwrap(), None);
    }

    #[test]
    fn only_the_five_closed_operations_reach_the_native_music_test() {
        for (operation, method) in [("musicTestState", "handsFreeMusicTestState"), ("musicTestStart", "handsFreeMusicTestStart"),
            ("musicTestStop", "handsFreeMusicTestStop"), ("musicTestSend", "handsFreeMusicTestSend"),
            ("musicTestRecord", "handsFreeMusicTestRecord"), ("musicTestRecordEnd", "handsFreeMusicTestRecordEnd")] {
            assert_eq!(music_test_control(operation, None).unwrap(), Some((method, json!({}))));
        }
        assert_eq!(music_test_control("musicTestAnswer", Some("much")).unwrap(), Some(("handsFreeMusicTestAnswer", json!({"answer":"much"}))));
        assert_eq!(music_test_control("state", None).unwrap(), None);
        assert_eq!(music_test_control("musicTestStart?x=1", None).unwrap(), None);
    }
    #[test]
    fn the_answer_is_one_of_three_fixed_words() {
        assert_eq!(music_test_control("musicTestAnswer", None).unwrap_err().code, "invalid_request");
        for answer in ["", "yes", "same\n", "Same", "none", "/private/audio"] {
            assert_eq!(music_test_control("musicTestAnswer", Some(answer)).unwrap_err().code, "invalid_request");
        }
    }
}

#[cfg(test)]
mod battery_auto_tests {
    use super::*;
    #[test]
    fn automatic_controls_bind_validation_to_the_closed_operation_only() {
        assert_eq!(battery_auto_control("batteryAutoStart").unwrap(), ("handsFreeBatteryAutoStart",json!({"validation":false})));
        assert_eq!(battery_auto_control("batteryAutoValidate").unwrap(), ("handsFreeBatteryAutoStart",json!({"validation":true})));
        assert_eq!(battery_auto_control("batteryAutoCancel").unwrap(), ("handsFreeBatteryAutoCancel",json!({})));
    }
    #[test]
    fn arbitrary_automation_names_and_durations_are_not_native_controls() {
        for operation in ["autoStart", "batteryAutoStart?duration=1", "batteryAutoValidate\n", "setAlarm", "batteryAutoFinish"] {
            assert_eq!(battery_auto_control(operation).unwrap_err().code,"invalid_request");
        }
    }
}
