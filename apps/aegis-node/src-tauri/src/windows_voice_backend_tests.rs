// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

use super::*;
use std::{
    io::{BufRead, BufReader, Read, Write},
    net::{TcpListener, TcpStream},
    thread,
};

fn fixture() -> (Backend, TcpListener) {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let origin = format!("http://{}", listener.local_addr().unwrap());
    let backend = Backend {
        origin,
        current_credential: Arc::new(|| Some("fixture".into())),
        credential_lock_wait: Arc::new(AtomicU64::new(0)),
        credential: "fixture".into(),
        client: Client::builder()
            .redirect(reqwest::redirect::Policy::none())
            .build()
            .unwrap(),
        cancel: CancellationToken::new(),
        turn: None,
        speech: None,
    };
    (backend, listener)
}

fn request(server: &TcpListener, path: &str) -> (TcpStream, Vec<u8>) {
    request_with_method(server, "POST", path)
}
fn request_with_method(server: &TcpListener, method: &str, path: &str) -> (TcpStream, Vec<u8>) {
    loop {
        let (mut socket, _) = server.accept().unwrap();
        socket
            .set_read_timeout(Some(Duration::from_secs(3)))
            .unwrap();
        let mut input = BufReader::new(&mut socket);
        let mut line = String::new();
        input.read_line(&mut line).unwrap();
        let request_line = line.trim_end().to_owned();
        let mut length = None;
        let mut authorized = false;
        loop {
            line.clear();
            input.read_line(&mut line).unwrap();
            if line == "\r\n" {
                break;
            }
            let (key, val) = line.split_once(':').unwrap();
            if key.eq_ignore_ascii_case("content-length") {
                length = Some(val.trim().parse::<usize>().unwrap());
            }
            if key.eq_ignore_ascii_case("authorization") {
                authorized = val.trim() == "AegisNode fixture";
            }
        }
        assert!(authorized);
        let mut payload = vec![0; length.unwrap_or(0)];
        input.read_exact(&mut payload).unwrap();
        if request_line.starts_with("DELETE /api/voice/speech/")
            || request_line.starts_with("DELETE /api/chat/turns/")
        {
            assert!(payload.is_empty());
            socket
                .write_all(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
                .unwrap();
            continue;
        }
        assert_eq!(request_line, format!("{method} {path} HTTP/1.1"));
        return (socket, payload);
    }
}

fn answer(mut socket: TcpStream, body: Value) {
    let bytes = serde_json::to_vec(&body).unwrap();
    write!(socket,"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: {}\r\n\r\n",bytes.len()).unwrap();
    socket.write_all(&bytes).unwrap();
}

fn transcript(server: &TcpListener, value: &str) {
    let (s, p) = request(server, "/api/voice/transcriptions");
    assert!(p.windows(4).any(|s| s == b"RIFF"));
    let text = String::from_utf8_lossy(&p);
    let id = text
        .split("name=\"transcriptionRequestId\"\r\n\r\n")
        .nth(1)
        .unwrap()
        .split("\r\n")
        .next()
        .unwrap();
    answer(s, json!({"transcriptionRequestId":id,"text":value}));
}

fn stream(mut socket: TcpStream, events: &[Value]) {
    let body: String = events.iter().map(|event| format!("{event}\n")).collect();
    write!(socket,"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/x-ndjson\r\nContent-Length: {}\r\n\r\n",body.len()).unwrap();
    socket.write_all(body.as_bytes()).unwrap();
}

fn segment_event(
    turn: &Value,
    convo: Uuid,
    message: Uuid,
    segment: Uuid,
    sequence: usize,
) -> Value {
    json!({"type":"final_segment","turnId":turn,"conversationId":convo,
        "assistantMessageId":message,"segmentId":segment,"sequence":sequence,"content":"Resposta."})
}
fn done_event(turn: &Value, convo: Uuid, message: Uuid, continuation: bool) -> Value {
    json!({"type":"done","turnId":turn,"conversationId":convo,"assistantMessageId":message,
        "voiceContinuation": if continuation {"continue"} else {"stop"}})
}

fn pcm(
    server: &TcpListener,
    turn: &Value,
    convo: Uuid,
    message: Uuid,
    segment: Uuid,
    frames: &[i16],
) {
    let (mut s, p) = request(server, "/api/voice/speech/segments");
    let body: Value = serde_json::from_slice(&p).unwrap();
    assert_eq!(body["turnId"], *turn);
    assert_eq!(body["conversationId"], json!(convo));
    assert_eq!(body["assistantMessageId"], json!(message));
    assert_eq!(body["segmentId"], json!(segment));
    let id = body["speechRequestId"].as_str().unwrap();
    let bytes: Vec<u8> = frames.iter().flat_map(|s| s.to_le_bytes()).collect();
    // Force an odd byte split to exercise stream framing.
    write!(s,"HTTP/1.1 200 OK\r\nConnection: close\r\nX-Aegis-Speech-Request-Id: {id}\r\nX-Aegis-Audio-Format: pcm_s16le\r\nX-Aegis-Sample-Rate: 24000\r\nX-Aegis-Channels: 1\r\nTransfer-Encoding: chunked\r\n\r\n1\r\n").unwrap();
    s.write_all(&bytes[..1]).unwrap();
    write!(s, "\r\n{:x}\r\n", bytes.len() - 1).unwrap();
    s.write_all(&bytes[1..]).unwrap();
    s.write_all(b"\r\n0\r\n\r\n").unwrap();
}

#[derive(Default)]
struct AudioFixture {
    played: Arc<Mutex<Vec<i16>>>,
    interrupt: bool,
    wait_for_prefetch: Option<std::sync::mpsc::Receiver<()>>,
    first_write: Option<std::sync::mpsc::Sender<()>>,
}
impl TurnAudio for AudioFixture {
    fn write(&mut self, samples: &[i16], cancel: &CancellationToken) -> Result<()> {
        assert!(
            !cancel.is_cancelled(),
            "stale audio written after cancellation"
        );
        self.played.lock().unwrap().extend_from_slice(samples);
        if let Some(sent) = self.first_write.take() {
            sent.send(()).unwrap();
        }
        if let Some(ready) = self.wait_for_prefetch.take() {
            ready
                .recv_timeout(Duration::from_secs(3))
                .expect("successor synthesis did not start while first unit played");
        }
        if self.interrupt {
            cancel.cancel();
            return Err("cancelled");
        }
        Ok(())
    }
    fn finish(&mut self, cancel: &CancellationToken) -> Result<()> {
        if cancel.is_cancelled() {
            Err("cancelled")
        } else {
            Ok(())
        }
    }
    fn played_frames(&self) -> Option<u64> {
        let n = self.played.lock().unwrap().len() as u64;
        Some(if self.interrupt { n.min(1) } else { n })
    }
}

fn chunk(socket: &mut TcpStream, bytes: &[u8]) {
    write!(socket, "{:x}\r\n", bytes.len()).unwrap();
    socket.write_all(bytes).unwrap();
    socket.write_all(b"\r\n").unwrap();
}

#[test]
fn provisional_interruption_sends_only_candidate_then_reuses_receipt_and_transcription() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let conversation = Uuid::new_v4();
    let old_turn = Uuid::new_v4();
    let new_assistant = Uuid::new_v4();
    let segment = Uuid::new_v4();
    let receipt = Uuid::new_v4();
    let worker = thread::spawn(move || {
        // Expect a classifier first. An empty transcript never makes a call.
        let (s, body) = request(&server, "/api/voice/interruptions/classify");
        let probe: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(
            probe,
            json!({
                "voiceSessionId":session,"conversationId":conversation,"content":"e no Rio?",
                "interruptedGeneration":{"turnId":old_turn,"previousContent":"compare os números"}
            })
        );
        answer(s, json!({"disposition":"replace","receipt":receipt}));
        let (s, body) = request(&server, "/api/chat/messages/stream");
        let payload: Value = serde_json::from_slice(&body).unwrap();
        for field in [
            "voiceSessionId",
            "conversationId",
            "content",
            "interruptedGeneration",
        ] {
            assert_eq!(&payload[field], &probe[field]);
        }
        assert_eq!(payload["interruptionReceipt"], json!(receipt));
        let turn = &payload["turnId"];
        stream(
            s,
            &[
                json!({"type":"conversation","turnId":turn,"conversationId":conversation}),
                segment_event(turn, conversation, new_assistant, segment, 0),
                done_event(turn, conversation, new_assistant, false),
            ],
        );
        pcm(&server, turn, conversation, new_assistant, segment, &[3, 4]);
        let (mut s, _) = request(
            &server,
            &format!("/api/chat/turns/{}/complete", turn.as_str().unwrap()),
        );
        s.write_all(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
            .unwrap();
    });
    let context = InterruptionContext {
        conversation: Some(conversation),
        predecessor: Some(Interruption::Generation {
            turn_id: old_turn,
            previous_content: "compare os números".into(),
        }),
        research_job: None,
    };
    assert!(matches!(
        backend.classify_interruption(session, "".into(), context.clone()),
        Ok(InterruptionDecision::Resume)
    ));
    let InterruptionDecision::Replace(replacement) = backend
        .classify_interruption(session, "e no Rio?".into(), context)
        .unwrap()
    else {
        panic!("the server accepted a genuine follow-up");
    };
    let output = AudioFixture::default();
    let heard = output.played.clone();
    let report = backend.run_controlled_turn(
        VoiceTurnRequest {
            session,
            destination: Some(conversation),
            samples: &[],
            legacy_interruption: None,
            replacement: Some(&replacement),
            inspection: &TurnInspection::new(Some(conversation)),
            playback_stop: &CancellationToken::new(),
        },
        |_| {},
        |_| {},
        || Ok(output),
    );
    assert!(report.result.is_ok());
    assert_eq!(*heard.lock().unwrap(), [3, 4]);
    worker.join().unwrap();
}

#[test]
fn stop_only_drains_persisted_text_without_starting_synthesis_of_later_segments() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let conversation = Uuid::new_v4();
    let message = Uuid::new_v4();
    let first = Uuid::new_v4();
    let second = Uuid::new_v4();
    let (wrote, heard) = std::sync::mpsc::channel();
    let (stopped, allow_tail) = std::sync::mpsc::channel();
    let worker = thread::spawn(move || {
        transcript(&server, "compare as fontes");
        let (mut chat, payload) = request(&server, "/api/chat/messages/stream");
        let payload: Value = serde_json::from_slice(&payload).unwrap();
        let turn = &payload["turnId"];
        chat.write_all(b"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/x-ndjson\r\nTransfer-Encoding: chunked\r\n\r\n").unwrap();
        chunk(
            &mut chat,
            format!(
                "{}\n",
                json!({"type":"conversation","turnId":turn,"conversationId":conversation})
            )
            .as_bytes(),
        );
        chunk(
            &mut chat,
            format!("{}\n", segment_event(turn, conversation, message, first, 0)).as_bytes(),
        );
        pcm(&server, turn, conversation, message, first, &[5, 6]);
        allow_tail.recv_timeout(Duration::from_secs(3)).unwrap();
        chunk(
            &mut chat,
            format!(
                "{}\n",
                segment_event(turn, conversation, message, second, 1)
            )
            .as_bytes(),
        );
        chunk(
            &mut chat,
            format!("{}\n", done_event(turn, conversation, message, true)).as_bytes(),
        );
        chat.write_all(b"0\r\n\r\n").unwrap();
        // No request for the second segment may precede completion.
        let (mut s, _) = request(
            &server,
            &format!("/api/chat/turns/{}/complete", turn.as_str().unwrap()),
        );
        s.write_all(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
            .unwrap();
    });
    let output = AudioFixture {
        first_write: Some(wrote),
        ..Default::default()
    };
    let control = CancellationToken::new();
    let events = Mutex::new(Vec::new());
    let report = thread::scope(|scope| {
        let control = &control;
        scope.spawn(move || {
            heard.recv_timeout(Duration::from_secs(3)).unwrap();
            control.cancel();
            stopped.send(()).unwrap();
        });
        backend.run_controlled_turn(
            VoiceTurnRequest {
                session,
                destination: Some(conversation),
                samples: &[0; 64],
                legacy_interruption: None,
                replacement: None,
                inspection: &TurnInspection::new(Some(conversation)),
                playback_stop: control,
            },
            |_| {},
            |event| events.lock().unwrap().push(event.kind),
            || Ok(output),
        )
    });
    let reply = report.result.unwrap();
    assert!(!reply.ignored && !reply.continuation);
    assert!(!backend.cancel.is_cancelled());
    assert_eq!(
        *events.lock().unwrap(),
        ["conversation", "final_segment", "final_segment", "done"]
    );
    worker.join().unwrap();
}

#[test]
fn delegated_speech_polls_the_exact_job_and_reads_every_frame_without_a_new_chat_turn() {
    let (backend, server) = fixture();
    let job = Uuid::new_v4();
    let conversation = Uuid::new_v4();
    let session = Uuid::new_v4();
    let worker = thread::spawn(move || {
        let path = format!("/api/chat/research-jobs/{job}");
        let (s, _) = request_with_method(&server, "GET", &path);
        answer(
            s,
            json!({"id":job,"conversationId":conversation,"state":"running"}),
        );
        let (s, _) = request_with_method(&server, "GET", &path);
        answer(
            s,
            json!({"id":job,"conversationId":conversation,"state":"completed"}),
        );
        let (mut s, bytes) = request(&server, &format!("{path}/speech"));
        assert_eq!(
            serde_json::from_slice::<Value>(&bytes).unwrap(),
            json!({"voiceSessionId":session})
        );
        let speech = Uuid::new_v4();
        write!(s, "HTTP/1.1 200 OK\r\nConnection: close\r\nX-Aegis-Speech-Request-Id: {speech}\r\nX-Aegis-Audio-Format: pcm_s16le\r\nX-Aegis-Sample-Rate: 24000\r\nX-Aegis-Channels: 1\r\nTransfer-Encoding: chunked\r\n\r\n").unwrap();
        let second = [1; 48_000];
        for _ in 0..181 {
            chunk(&mut s, &second);
        }
        chunk(&mut s, &[2, 0]);
        s.write_all(b"0\r\n\r\n").unwrap();
    });
    assert!(matches!(
        backend.research_speech_status(job, conversation),
        Ok(ResearchSpeechStatus::Pending)
    ));
    assert!(matches!(
        backend.research_speech_status(job, conversation),
        Ok(ResearchSpeechStatus::Ready)
    ));
    let output = AudioFixture::default();
    let heard = output.played.clone();
    backend
        .speak_research_result(job, session, || Ok(output))
        .unwrap();
    let heard = heard.lock().unwrap();
    assert_eq!(heard.len(), 181 * 24_000 + 1);
    assert_eq!(heard.last(), Some(&2));
    worker.join().unwrap();
}

#[test]
fn deferred_audio_cancellation_disposes_the_stream_and_drops_the_unsaid_tail() {
    let (backend, server) = fixture();
    let job = Uuid::new_v4();
    let session = Uuid::new_v4();
    let worker = thread::spawn(move || {
        let (mut s, _) = request(&server, &format!("/api/chat/research-jobs/{job}/speech"));
        let speech = Uuid::new_v4();
        write!(s, "HTTP/1.1 200 OK\r\nConnection: close\r\nX-Aegis-Speech-Request-Id: {speech}\r\nX-Aegis-Audio-Format: pcm_s16le\r\nX-Aegis-Sample-Rate: 24000\r\nX-Aegis-Channels: 1\r\nTransfer-Encoding: chunked\r\n\r\n").unwrap();
        chunk(&mut s, &[7, 0]);
        let mut byte = [0];
        assert_eq!(
            s.read(&mut byte).unwrap(),
            0,
            "cancel must close the PCM connection"
        );
    });
    let output = AudioFixture {
        interrupt: true,
        ..Default::default()
    };
    let heard = output.played.clone();
    assert_eq!(
        backend.speak_research_result(job, session, || Ok(output)),
        Err("cancelled")
    );
    assert_eq!(*heard.lock().unwrap(), [7]);
    worker.join().unwrap();
}

#[test]
fn acknowledgement_after_research_stops_silently_and_substantive_follow_up_is_kept() {
    assert!(closes_research_reply("  Ah, não, beleza! "));
    assert!(closes_research_reply("Ok, obrigado."));
    assert!(closes_research_reply("Pode parar."));
    assert!(!closes_research_reply("Beleza, e no Rio?"));
    let (mut backend, server) = fixture();
    let worker = thread::spawn(move || transcript(&server, "Ah não, beleza."));
    let report = backend.run_turn(
        Uuid::new_v4(),
        Some(Uuid::new_v4()),
        &[0; 64],
        Some(&Interruption::ResearchPlayback),
        |_| panic!("acknowledgement must not start a chat"),
        |_| {},
        || -> Result<AudioFixture> { panic!("acknowledgement must not start audio") },
    );
    assert!(report.result.unwrap().ignored);
    assert!(!report.chat_started);
    worker.join().unwrap();
}

#[test]
fn publishes_committed_text_and_plays_first_pcm_before_either_http_stream_finishes() {
    let (mut backend, server) = fixture();
    let conversation = Uuid::new_v4();
    let message = Uuid::new_v4();
    let research = Uuid::new_v4();
    let first = Uuid::new_v4();
    let second = Uuid::new_v4();
    let (sent, heard) = std::sync::mpsc::channel();
    let observed = Arc::new(Mutex::new(Vec::<VoiceChatStreamEvent>::new()));
    let server_observed = observed.clone();
    let worker = thread::spawn(move || {
        transcript(&server, "Conte uma história");
        let (mut chat, payload) = request(&server, "/api/chat/messages/stream");
        let request_body: Value = serde_json::from_slice(&payload).unwrap();
        let turn = &request_body["turnId"];
        assert_eq!(request_body["includeWebResearchSources"], true);
        let sources_event = |id| {
            json!({"type":"web_research_sources","turnId":turn,"conversationId":id,"sources":[
                {"url":"https://example.org/source","count":2},
                {"url":"https://user:secret@example.org/source","count":1},
                {"url":"https://example.org/unobserved","count":0}
            ]})
        };
        chat.write_all(b"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/x-ndjson\r\nTransfer-Encoding: chunked\r\n\r\n").unwrap();
        for event in [
            json!({"type":"tool_status","turnId":turn,"category":"web_search","state":"started","message":"Unaccepted progress"}),
            sources_event(conversation),
            json!({"type":"conversation","turnId":turn,"conversationId":conversation}),
            json!({"type":"tool_status","turnId":turn,"category":"web_search","state":"started","message":"Pesquisando na web…"}),
            json!({"type":"tool_status","turnId":turn,"conversationId":Uuid::new_v4(),"category":"web_search","state":"started","message":"Wrong destination"}),
            json!({"type":"tool_status","turnId":turn,"category":"web_search","state":"arbitrary","message":"Invalid state"}),
            json!({"type":"tool_status","turnId":turn,"category":"memory","state":"started","message":"Unrelated operation"}),
            sources_event(Uuid::new_v4()),
            sources_event(conversation),
            json!({"type":"tool_status","turnId":turn,"category":"web_search","state":"completed","message":"Busca concluída"}),
            json!({"type":"tool_status","turnId":turn,"category":"python","state":"started","message":"Executando Python…"}),
            json!({"type":"tool_status","turnId":turn,"category":"video","state":"started","message":"Analisando vídeo…"}),
            json!({"type":"token","turnId":turn,"content":"Never display uncommitted text."}),
            segment_event(turn, conversation, message, first, 0),
        ] {
            chunk(&mut chat, format!("{event}\n").as_bytes());
        }
        let (mut speech, payload) = request(&server, "/api/voice/speech/segments");
        let request_body: Value = serde_json::from_slice(&payload).unwrap();
        assert_eq!(request_body["segmentId"], json!(first));
        let speech_id = request_body["speechRequestId"].as_str().unwrap();
        write!(speech,"HTTP/1.1 200 OK\r\nConnection: close\r\nX-Aegis-Speech-Request-Id: {speech_id}\r\nX-Aegis-Audio-Format: pcm_s16le\r\nX-Aegis-Sample-Rate: 24000\r\nX-Aegis-Channels: 1\r\nTransfer-Encoding: chunked\r\n\r\n").unwrap();
        chunk(&mut speech, &[17, 0, 17, 0]);
        // Neither server stream can terminate before real PCM has been
        // submitted to the player. This fails for response-level buffering.
        heard
            .recv_timeout(Duration::from_secs(3))
            .expect("audio waited for HTTP EOF");
        {
            let events = server_observed.lock().unwrap();
            assert_eq!(events.len(), 7);
            assert_eq!(events[0].kind, "conversation");
            assert_eq!(
                json!(events[1]),
                json!({
                    "type":"tool_status","turnId":turn,"conversationId":conversation,
                    "assistantMessageId":null,
                    "toolStatus":{"category":"web_search","state":"started","message":"Pesquisando na web…"}
                })
            );
            assert_eq!(
                json!(events[2]),
                json!({
                    "type":"web_research_sources","turnId":turn,"conversationId":conversation,
                    "assistantMessageId":null,"sources":[{"url":"https://example.org/source","count":2}]
                })
            );
            assert_eq!(events[3].tool_status.as_ref().unwrap().state, "completed");
            assert_eq!(events[4].tool_status.as_ref().unwrap().category, "python");
            assert_eq!(events[5].tool_status.as_ref().unwrap().category, "video");
            assert_eq!(
                json!(events[6]),
                json!({
                    "type":"final_segment","turnId":turn,"conversationId":conversation,
                    "assistantMessageId":message,"segmentId":first,"sequence":0,"content":"Resposta."
                })
            );
        }
        chunk(&mut speech, &[18, 0]);
        speech.write_all(b"0\r\n\r\n").unwrap();
        let mut completion = done_event(turn, conversation, message, false);
        completion["researchJobId"] = json!(research);
        for event in [
            segment_event(turn, conversation, message, second, 1),
            completion,
        ] {
            chunk(&mut chat, format!("{event}\n").as_bytes());
        }
        chat.write_all(b"0\r\n\r\n").unwrap();
        pcm(&server, turn, conversation, message, second, &[99]);
        let (mut s, _) = request(
            &server,
            &format!("/api/chat/turns/{}/complete", turn.as_str().unwrap()),
        );
        s.write_all(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
            .unwrap();
    });
    let output = AudioFixture {
        first_write: Some(sent),
        ..Default::default()
    };
    let audio = output.played.clone();
    let report = backend.run_turn(
        Uuid::new_v4(),
        Some(conversation),
        &[0; 64],
        None,
        |_| panic!("existing conversation must not navigate again"),
        |event| observed.lock().unwrap().push(event),
        || Ok(output),
    );
    assert!(report.result.is_ok());
    assert_eq!(report.research_job, Some(research));
    assert_eq!(*audio.lock().unwrap(), [17, 17, 18, 99]);
    let events = observed.lock().unwrap();
    assert_eq!(
        events.iter().map(|e| e.kind).collect::<Vec<_>>(),
        [
            "conversation",
            "tool_status",
            "web_research_sources",
            "tool_status",
            "tool_status",
            "tool_status",
            "final_segment",
            "final_segment",
            "done"
        ]
    );
    assert_eq!(events[7].segment_id, Some(second));
    assert_eq!(events[7].sequence, Some(1));
    assert_eq!(events[8].assistant_message_id, Some(message));
    assert!(events
        .iter()
        .all(|e| e.conversation_id == Some(conversation) && e.turn_id == report.turn_id));
    worker.join().unwrap();
}

#[test]
fn winner_transcribes_one_command_streams_committed_segments_and_uses_native_played_cursor() {
    let (mut backend, server) = fixture();
    let convo = Uuid::new_v4();
    let session = Uuid::new_v4();
    let msg = Uuid::new_v4();
    let a = Uuid::new_v4();
    let b = Uuid::new_v4();
    let (prefetched, prefetch_ready) = std::sync::mpsc::channel();
    let worker = thread::spawn(move || {
        let (s, p) = request(&server, "/api/nodes/me/voice-activations/claim");
        let body: Value = serde_json::from_slice(&p).unwrap();
        assert_eq!(body["activationId"], json!(session));
        assert_eq!(body["snrDb"], 12.);
        answer(s, json!({"activationId":session,"decision":"granted"}));
        transcript(&server, "Aegis, continue de onde parou");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        assert_eq!(body["content"], "continue de onde parou");
        assert_eq!(body["origin"], "hands_free");
        assert_eq!(body["voiceSegments"], true);
        assert_eq!(body["allowSilentIgnore"], true);
        assert_eq!(body["timeZoneId"], json!(iana_time_zone::get_timezone().ok()));
        assert_eq!(body["voiceSessionId"], json!(session));
        assert_eq!(body["conversationId"], json!(convo));
        let turn = &body["turnId"];
        stream(
            s,
            &[
                json!({"type":"conversation","turnId":turn,"conversationId":convo}),
                segment_event(turn, convo, msg, a, 0),
                segment_event(turn, convo, msg, b, 1),
                done_event(turn, convo, msg, true),
            ],
        );
        pcm(&server, turn, convo, msg, a, &[0x1234, -1]);
        pcm(&server, turn, convo, msg, b, &[7, 8, 9]);
        prefetched.send(()).unwrap();
        let (mut s, _) = request(
            &server,
            &format!("/api/chat/turns/{}/complete", turn.as_str().unwrap()),
        );
        s.write_all(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
            .unwrap();
    });
    assert_eq!(
        backend.claim(session, Instant::now(), 0.9, Some(12.)),
        Ok(WakeClaim {
            granted: true,
            episode_id: None,
            coordinator: None,
        })
    );
    let audio = AudioFixture {
        wait_for_prefetch: Some(prefetch_ready),
        ..Default::default()
    };
    let heard = audio.played.clone();
    let report = backend.run_turn(
        session,
        Some(convo),
        &[0; 64],
        None,
        |_| panic!("destination did not change"),
        |_| {},
        || Ok(audio),
    );
    let reply = report.result.unwrap();
    assert!(reply.continuation && !reply.ignored);
    assert_eq!(report.conversation, Some(convo));
    assert!(report.accepted);
    assert_eq!(*heard.lock().unwrap(), [0x1234, -1, 7, 8, 9]);
    let position = report.playback.unwrap();
    assert_eq!(position.segment_id, b);
    assert_eq!(position.sequence, 1);
    assert_eq!(position.played_frames_in_segment, 3);
    assert_eq!(position.segment_frames, Some(3));
    assert!(backend.turn.is_none());
    worker.join().unwrap();
}

#[test]
fn suppressed_wrong_id_stale_and_revoked_candidates_never_proceed() {
    let (backend, server) = fixture();
    let id = Uuid::new_v4();
    let worker = thread::spawn(move || {
        let (s, _) = request(&server, "/api/nodes/me/voice-activations/claim");
        answer(s, json!({"activationId":id,"decision":"suppressed"}));
        let (s, _) = request(&server, "/api/nodes/me/voice-activations/claim");
        answer(
            s,
            json!({"activationId":Uuid::new_v4(),"decision":"granted"}),
        );
    });
    assert_eq!(
        backend.claim(id, Instant::now(), 0.8, None),
        Ok(WakeClaim {
            granted: false,
            episode_id: None,
            coordinator: None,
        })
    );
    assert_eq!(
        backend.claim(id, Instant::now(), 0.8, None),
        Err("backend_response")
    );
    assert_eq!(
        backend.claim(id, Instant::now() - Duration::from_secs(3), 0.8, None),
        Err("election_timeout")
    );
    worker.join().unwrap();
    let mut revoked = backend;
    revoked.current_credential = Arc::new(|| None);
    assert_eq!(
        revoked.claim(id, Instant::now(), 0.8, None),
        Err("pairing_required")
    );
}

#[test]
fn wake_claim_reads_an_optional_episode_independently_of_the_activation_id() {
    let (backend, server) = fixture();
    let episode = Uuid::new_v4();
    let cases = [
        ("granted", json!(episode), Some(episode)),
        ("suppressed", json!(episode), Some(episode)),
        ("suppressed", Value::Null, None),
        ("granted", json!(Uuid::nil()), None),
        ("granted", json!("invalid UUID"), None),
    ];
    let replies = cases.clone();
    let worker = thread::spawn(move || {
        for (decision, episode_id, _) in replies {
            let (socket, payload) = request(&server, "/api/nodes/me/voice-activations/claim");
            let payload: Value = serde_json::from_slice(&payload).unwrap();
            assert!(payload.get("episodeId").is_none());
            answer(
                socket,
                json!({"activationId":payload["activationId"],"decision":decision,"episodeId":episode_id}),
            );
        }
    });
    for (decision, _, episode_id) in cases {
        assert_eq!(
            backend.claim(Uuid::new_v4(), Instant::now(), 0.8, None),
            Ok(WakeClaim {
                granted: decision == "granted",
                episode_id,
                coordinator: None,
            })
        );
    }
    worker.join().unwrap();
}

#[test]
fn wake_claim_marks_each_step_in_time_order() {
    let (backend, server) = fixture();
    let id = Uuid::new_v4();
    let worker = thread::spawn(move || {
        let (socket, payload) = request(&server, "/api/nodes/me/voice-activations/claim");
        let payload: Value = serde_json::from_slice(&payload).unwrap();
        answer(
            socket,
            json!({"activationId":payload["activationId"],"decision":"granted"}),
        );
    });
    let mut marks = Vec::new();
    let claim = backend.claim_marked(id, Instant::now(), 0.8, None, &mut |stage, at| {
        marks.push((stage, at))
    });
    assert_eq!(
        claim,
        Ok(WakeClaim {
            granted: true,
            episode_id: None,
            coordinator: None,
        })
    );
    worker.join().unwrap();
    let stages: Vec<&str> = marks.iter().map(|mark| mark.0).collect();
    assert_eq!(
        stages,
        [
            "claim_identity_lock_acquired",
            "claim_identity_checked",
            "claim_request_started",
            "claim_headers_received",
            "claim_body_read",
            "claim_identity_recheck_lock_acquired",
            "claim_identity_rechecked",
        ]
    );
    assert!(marks.windows(2).all(|pair| pair[0].1 <= pair[1].1));
}

#[test]
fn wake_claim_marks_stop_at_a_failed_http_step() {
    let (backend, server) = fixture();
    let worker = thread::spawn(move || {
        let (mut socket, _) = request(&server, "/api/nodes/me/voice-activations/claim");
        socket
            .write_all(b"HTTP/1.1 500 Internal Server Error\r\nConnection: close\r\nContent-Length: 0\r\n\r\n")
            .unwrap();
    });
    let mut stages = Vec::new();
    let claim = backend.claim_marked(
        Uuid::new_v4(),
        Instant::now(),
        0.8,
        None,
        &mut |stage, _| stages.push(stage),
    );
    assert_eq!(claim, Err("backend_unavailable"));
    worker.join().unwrap();
    assert_eq!(
        stages,
        [
            "claim_identity_lock_acquired",
            "claim_identity_checked",
            "claim_request_started",
        ]
    );
}

#[test]
fn cancellation_interrupts_pending_election_before_response() {
    let (backend, server) = fixture();
    let id = Uuid::new_v4();
    let cancel = backend.cancel.clone();
    let worker = thread::spawn(move || {
        let (_s, _) = request(&server, "/api/nodes/me/voice-activations/claim");
        cancel.cancel();
        thread::sleep(Duration::from_millis(100));
    });
    assert_eq!(
        backend.claim(id, Instant::now(), 0.8, None),
        Err("cancelled")
    );
    worker.join().unwrap();
}

#[test]
fn ignored_transcript_has_no_output_or_cleanup_turn() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let convo = Uuid::new_v4();
    let worker = thread::spawn(move || {
        transcript(&server, "Conversa ao fundo.");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        assert_eq!(body["conversationId"], json!(convo));
        stream(s, &[json!({"type":"ignored","turnId":body["turnId"]})]);
    });
    let events = Mutex::new(Vec::new());
    let report = backend.run_turn::<AudioFixture>(
        session,
        Some(convo),
        &[0; 64],
        None,
        |_| panic!(),
        |event| events.lock().unwrap().push(event),
        || panic!("ignored must never open output"),
    );
    assert!(report.result.unwrap().ignored);
    assert!(!report.accepted);
    assert_eq!(
        events.into_inner().unwrap(),
        [VoiceChatStreamEvent::new(
            "ignored",
            report.turn_id,
            None,
            None
        )]
    );
    assert!(backend.turn.is_none() && backend.speech.is_none());
    worker.join().unwrap();
}

#[test]
fn thinking_interruption_retains_accepted_destination_and_prior_transcript() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let convo = Uuid::new_v4();
    let cancel = backend.cancel.clone();
    let worker = thread::spawn(move || {
        transcript(&server, "Primeiro pedido");
        let (mut s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        assert!(body["conversationId"].is_null());
        let event = format!(
            "{}\n",
            json!({"type":"conversation","turnId":body["turnId"],"conversationId":convo})
        );
        write!(s,"HTTP/1.1 200 OK\r\nConnection: close\r\nTransfer-Encoding: chunked\r\n\r\n{:x}\r\n{}\r\n",event.len(),event).unwrap();
        thread::sleep(Duration::from_millis(100)); // no terminal/model response before cancellation
    });
    let events = Mutex::new(Vec::new());
    let report = backend.run_turn::<AudioFixture>(
        session,
        None,
        &[0; 64],
        None,
        move |id| {
            assert_eq!(id, convo);
            cancel.cancel();
        },
        |event| events.lock().unwrap().push(event),
        || panic!("no playback during reasoning"),
    );
    assert_eq!(report.result.err(), Some("cancelled"));
    assert_eq!(report.conversation, Some(convo));
    assert!(report.accepted && report.chat_started);
    assert_eq!(report.transcript.as_deref(), Some("Primeiro pedido"));
    assert!(report.playback.is_none());
    assert_eq!(
        events.into_inner().unwrap().last(),
        Some(&VoiceChatStreamEvent::new(
            "interrupted",
            report.turn_id,
            Some(convo),
            None
        ))
    );
    worker.join().unwrap();
}

#[test]
fn interruption_before_acceptance_retains_generation_id_and_text_without_creating_destination() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let cancel = backend.cancel.clone();
    let (send, received) = std::sync::mpsc::channel();
    let worker = thread::spawn(move || {
        transcript(&server, "Pedido anterior");
        let (_s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        send.send(parse_uuid(&body["turnId"]).unwrap()).unwrap();
        cancel.cancel();
        thread::sleep(Duration::from_millis(100));
    });
    let events = Mutex::new(Vec::new());
    let report = backend.run_turn::<AudioFixture>(
        session,
        None,
        &[0; 64],
        None,
        |_| panic!("no accepted event"),
        |event| events.lock().unwrap().push(event),
        || panic!(),
    );
    assert_eq!(report.result.err(), Some("cancelled"));
    assert_eq!(
        report.turn_id,
        received.recv_timeout(Duration::from_secs(1)).unwrap()
    );
    assert!(report.chat_started && !report.accepted && report.conversation.is_none());
    assert_eq!(report.transcript.as_deref(), Some("Pedido anterior"));
    assert!(report.playback.is_none());
    assert_eq!(
        events.into_inner().unwrap(),
        [VoiceChatStreamEvent::new(
            "interrupted",
            report.turn_id,
            None,
            None
        )]
    );
    worker.join().unwrap();
}

#[test]
fn interruption_during_transcription_leaves_no_started_chat_and_signals_pcm_retention() {
    let (mut backend, server) = fixture();
    let cancel = backend.cancel.clone();
    let worker = thread::spawn(move || {
        let (_s, p) = request(&server, "/api/voice/transcriptions");
        assert!(p.windows(4).any(|b| b == b"RIFF"));
        cancel.cancel();
        thread::sleep(Duration::from_millis(100));
    });
    let command = vec![17i16; 320];
    let report = backend.run_turn::<AudioFixture>(
        Uuid::new_v4(),
        None,
        &command,
        None,
        |_| panic!(),
        |_| {},
        || panic!(),
    );
    assert_eq!(report.result.err(), Some("cancelled"));
    assert!(!report.chat_started && report.transcript.is_none() && report.conversation.is_none());
    assert!(backend.turn.is_none()); // no remote generation to cancel or invent
    assert_eq!(command, [17i16; 320]); // caller retains PCM for the next handoff
    worker.join().unwrap();
}

#[test]
fn playback_interruption_uses_heard_position_excludes_queued_frames_and_next_turn_sends_pointer() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let convo = Uuid::new_v4();
    let msg = Uuid::new_v4();
    let seg = Uuid::new_v4();
    let prefetched_segment = Uuid::new_v4();
    let (prefetched, prefetch_ready) = std::sync::mpsc::channel();
    let worker = thread::spawn(move || {
        transcript(&server, "Conta uma história");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        let turn = body["turnId"].clone();
        stream(
            s,
            &[
                segment_event(&turn, convo, msg, seg, 0),
                segment_event(&turn, convo, msg, prefetched_segment, 1),
                done_event(&turn, convo, msg, false),
            ],
        );
        pcm(&server, &turn, convo, msg, seg, &[10, 20, 30, 40]);
        pcm(
            &server,
            &turn,
            convo,
            msg,
            prefetched_segment,
            &[99, 99, 99],
        );
        prefetched.send(()).unwrap();
        transcript(&server, "Pode continuar");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let next: Value = serde_json::from_slice(&p).unwrap();
        assert_eq!(next["conversationId"], json!(convo));
        assert_eq!(next["voiceSessionId"], json!(session));
        assert_eq!(next["interruptedPlayback"]["turnId"], turn);
        assert_eq!(next["interruptedPlayback"]["segmentId"], json!(seg));
        assert_eq!(next["interruptedPlayback"]["playedFramesInSegment"], 1);
        assert!(next.get("interruptedGeneration").is_none());
        stream(s, &[json!({"type":"ignored","turnId":next["turnId"]})]);
    });
    let output = AudioFixture {
        interrupt: true,
        wait_for_prefetch: Some(prefetch_ready),
        ..Default::default()
    };
    let heard = output.played.clone();
    let first = backend.run_turn(
        session,
        Some(convo),
        &[0; 64],
        None,
        |_| {},
        |_| {},
        || Ok(output),
    );
    assert_eq!(first.result.err(), Some("cancelled"));
    let pointer = first.playback.unwrap();
    assert_eq!(pointer.played_frames_in_segment, 1);
    assert_eq!(pointer.segment_frames, None);
    assert!(!heard.lock().unwrap().contains(&99));
    // The real turn worker's Drop also cancels the previous generation.
    backend.turn = None;
    backend.speech = None;
    let mut next = backend.fork(&CancellationToken::new());
    let report = next.run_turn::<AudioFixture>(
        session,
        Some(convo),
        &[0; 64],
        Some(&Interruption::Playback(pointer)),
        |_| {},
        |_| {},
        || panic!(),
    );
    assert!(report.result.unwrap().ignored);
    worker.join().unwrap();
}

#[test]
fn before_playback_handoff_sends_generation_id_and_text_exclusively() {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let prior = Uuid::new_v4();
    let worker = thread::spawn(move || {
        transcript(&server, "Segunda fala");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        assert!(body["conversationId"].is_null());
        assert_eq!(
            body["interruptedGeneration"],
            json!({"turnId":prior,"previousContent":"Primeira fala"})
        );
        assert!(body.get("interruptedPlayback").is_none());
        stream(s, &[json!({"type":"ignored","turnId":body["turnId"]})]);
    });
    let report = backend.run_turn::<AudioFixture>(
        session,
        None,
        &[0; 64],
        Some(&Interruption::Generation {
            turn_id: prior,
            previous_content: "Primeira fala".into(),
        }),
        |_| {},
        |_| {},
        || panic!(),
    );
    assert!(report.result.unwrap().ignored);
    worker.join().unwrap();
}

#[test]
fn invalid_stream_turn_id_and_extra_events_after_terminal_fail_without_audio() {
    for trailing in [false, true] {
        let (mut backend, server) = fixture();
        let session = Uuid::new_v4();
        let worker = thread::spawn(move || {
            transcript(&server, "Pedido");
            let (s, p) = request(&server, "/api/chat/messages/stream");
            let body: Value = serde_json::from_slice(&p).unwrap();
            let mut events = vec![
                json!({"type":"ignored","turnId":if trailing {body["turnId"].clone()} else {json!(Uuid::new_v4())}}),
            ];
            if trailing {
                events.push(json!({"type":"token","turnId":body["turnId"],"content":"atrasado"}));
            }
            stream(s, &events);
        });
        let report = backend.run_turn::<AudioFixture>(
            session,
            None,
            &[0; 64],
            None,
            |_| panic!(),
            |_| {},
            || panic!("invalid stream must not open output"),
        );
        assert!(report.result.is_err());
        worker.join().unwrap();
    }
}

#[test]
fn malformed_segment_cannot_announce_a_new_destination_or_open_output() {
    let (mut backend, server) = fixture();
    let worker = thread::spawn(move || {
        transcript(&server, "Pedido");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        let invalid = segment_event(
            &body["turnId"],
            Uuid::new_v4(),
            Uuid::new_v4(),
            Uuid::new_v4(),
            1,
        );
        stream(s, &[invalid]);
    });
    let events = Mutex::new(Vec::new());
    let report = backend.run_turn::<AudioFixture>(
        Uuid::new_v4(),
        None,
        &[0; 64],
        None,
        |_| panic!("malformed segment must not announce conversation"),
        |event| events.lock().unwrap().push(event),
        || panic!("malformed segment must not speak"),
    );
    assert!(report.result.is_err() && !report.accepted && report.conversation.is_none());
    assert_eq!(
        events.into_inner().unwrap(),
        [VoiceChatStreamEvent::new(
            "error",
            report.turn_id,
            None,
            None
        )]
    );
    worker.join().unwrap();
}

#[test]
fn position_tracker_uses_actual_segment_boundary_and_unknown_length() {
    let mut tracker = PlaybackProgress::default();
    let convo = Uuid::new_v4();
    let turn = Uuid::new_v4();
    let msg = Uuid::new_v4();
    let first = Uuid::new_v4();
    let second = Uuid::new_v4();
    tracker.begin(
        Segment {
            conversation: convo,
            assistant: msg,
            id: first,
            sequence: 0,
            content: "um dois".into(),
        },
        0,
    );
    tracker.length(100);
    tracker.begin(
        Segment {
            conversation: convo,
            assistant: msg,
            id: second,
            sequence: 1,
            content: "tres".into(),
        },
        100,
    );
    let a = tracker.at(turn, 99).unwrap();
    assert_eq!(a.segment_id, first);
    assert_eq!(a.played_frames_in_segment, 99);
    let b = tracker.at(turn, 100).unwrap();
    assert_eq!(b.segment_id, second);
    assert_eq!(b.played_frames_in_segment, 0);
    assert_eq!(b.segment_frames, None);
    assert!(tracker.at(turn, MAX_PLAYBACK_FRAMES + 1).is_none());
}

#[test]
fn spoken_text_is_the_playing_segment_and_the_one_before() {
    let mut tracker = PlaybackProgress::default();
    for (i, text) in ["um", "dois", "tres"].into_iter().enumerate() {
        let segment = Segment {
            conversation: Uuid::new_v4(),
            assistant: Uuid::new_v4(),
            id: Uuid::new_v4(),
            sequence: i,
            content: text.into(),
        };
        tracker.begin(segment, i as u64 * 100);
    }
    assert_eq!(tracker.spoken(Some(150)), "um dois");
    assert_eq!(tracker.spoken(Some(250)), "dois tres");
    assert_eq!(tracker.spoken(None), "dois tres");
    assert_eq!(PlaybackProgress::default().spoken(Some(5)), "");
}

const PLAYED_STAGES: [&str; 13] = [
    "stt_request_started",
    "stt_response_received",
    "chat_request_started",
    "chat_headers_received",
    "first_final_segment_received",
    "tts_request_started",
    "tts_first_byte",
    "tts_first_pcm_available",
    "tts_first_useful_pcm_available",
    "output_open_started",
    "output_opened",
    "first_pcm_written",
    "first_useful_pcm_written",
];

/// One transcription, two committed segments and done; the first PCM frame is audible.
fn played_turn_script(
    server: TcpListener,
    convo: Uuid,
    msg: Uuid,
    a: Uuid,
    b: Uuid,
) -> thread::JoinHandle<()> {
    thread::spawn(move || {
        transcript(&server, "Aegis, continue de onde parou");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        let turn = &body["turnId"];
        stream(
            s,
            &[
                json!({"type":"conversation","turnId":turn,"conversationId":convo}),
                segment_event(turn, convo, msg, a, 0),
                segment_event(turn, convo, msg, b, 1),
                done_event(turn, convo, msg, true),
            ],
        );
        pcm(&server, turn, convo, msg, a, &[0x1234, -1]);
        pcm(&server, turn, convo, msg, b, &[7, 8, 9]);
        let (mut s, _) = request(
            &server,
            &format!("/api/chat/turns/{}/complete", turn.as_str().unwrap()),
        );
        s.write_all(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
            .unwrap();
    })
}

fn run_observed(
    backend: &mut Backend,
    session: Uuid,
    convo: Uuid,
    inspection: &TurnInspection,
    audio: AudioFixture,
    observer: Option<TurnObserver<'_>>,
) -> (TurnReport, TurnFacts) {
    let stop = CancellationToken::new();
    backend.run_controlled_turn_marked(
        VoiceTurnRequest {
            session,
            destination: Some(convo),
            samples: &[0; 64],
            legacy_interruption: None,
            replacement: None,
            inspection,
            playback_stop: &stop,
        },
        |_| panic!("destination did not change"),
        |_| {},
        || Ok(audio),
        observer,
    )
}

#[test]
fn turn_marks_each_stage_once_in_time_order_for_a_played_turn() {
    let (mut backend, server) = fixture();
    let (session, convo, msg, a, b) = (
        Uuid::new_v4(),
        Uuid::new_v4(),
        Uuid::new_v4(),
        Uuid::new_v4(),
        Uuid::new_v4(),
    );
    let worker = played_turn_script(server, convo, msg, a, b);
    let seen = Mutex::new(Vec::new());
    let observe = |stage: &'static str, at: Instant| seen.lock().unwrap().push((stage, at));
    let inspection = TurnInspection::new(Some(convo));
    let audio = AudioFixture::default();
    let heard = audio.played.clone();
    let (report, facts) = run_observed(
        &mut backend,
        session,
        convo,
        &inspection,
        audio,
        Some(&observe),
    );
    assert!(report.result.unwrap().continuation);
    assert_eq!(*heard.lock().unwrap(), [0x1234, -1, 7, 8, 9]);
    let seen = seen.into_inner().unwrap();
    let stages: Vec<_> = seen.iter().map(|(stage, _)| *stage).collect();
    assert_eq!(stages, PLAYED_STAGES);
    assert!(seen.windows(2).all(|pair| pair[0].1 <= pair[1].1));
    assert_eq!(
        facts,
        TurnFacts {
            first_useful_frame: Some(0),
            first_final_sequence: Some(0),
            stt_route: SttRoute::Unknown,
        }
    );
    worker.join().unwrap();
}

/// Runs a scripted turn with an observer and returns the stages it reported.
fn observed_stages(script: impl FnOnce(TcpListener, Uuid) + Send + 'static) -> Vec<&'static str> {
    let (mut backend, server) = fixture();
    let session = Uuid::new_v4();
    let convo = Uuid::new_v4();
    let worker = thread::spawn(move || script(server, convo));
    let seen = Mutex::new(Vec::new());
    let observe = |stage: &'static str, _at: Instant| seen.lock().unwrap().push(stage);
    let inspection = TurnInspection::new(Some(convo));
    let (report, facts) = run_observed(
        &mut backend,
        session,
        convo,
        &inspection,
        AudioFixture::default(),
        Some(&observe),
    );
    assert!(report.result.is_err() || report.result.as_ref().unwrap().ignored);
    assert_eq!(facts.first_useful_frame, None);
    assert_eq!(facts.first_final_sequence, None);
    worker.join().unwrap();
    seen.into_inner().unwrap()
}

#[test]
fn turn_stops_marking_at_a_failed_transcription() {
    let stages = observed_stages(|server, _| {
        let (mut s, _) = request(&server, "/api/voice/transcriptions");
        s.write_all(
            b"HTTP/1.1 500 Internal Server Error\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",
        )
        .unwrap();
    });
    assert_eq!(stages, ["stt_request_started"]);
}

#[test]
fn turn_stops_marking_at_a_failed_chat_stream() {
    let stages = observed_stages(|server, convo| {
        transcript(&server, "Aegis, continue de onde parou");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        assert_eq!(body["conversationId"], json!(convo));
        stream(s, &[json!({"type":"error","turnId":body["turnId"]})]);
    });
    assert_eq!(
        stages,
        [
            "stt_request_started",
            "stt_response_received",
            "chat_request_started",
            "chat_headers_received",
        ]
    );
}

#[test]
fn ignored_turn_marks_chat_headers_but_no_speech_or_output() {
    let stages = observed_stages(|server, _| {
        transcript(&server, "Conversa ao fundo.");
        let (s, p) = request(&server, "/api/chat/messages/stream");
        let body: Value = serde_json::from_slice(&p).unwrap();
        stream(s, &[json!({"type":"ignored","turnId":body["turnId"]})]);
    });
    assert_eq!(
        stages,
        [
            "stt_request_started",
            "stt_response_received",
            "chat_request_started",
            "chat_headers_received",
        ]
    );
}

#[test]
fn observer_free_turn_reports_the_same_outcome_as_an_observed_one() {
    let (session, convo, msg, a, b) = (
        Uuid::new_v4(),
        Uuid::new_v4(),
        Uuid::new_v4(),
        Uuid::new_v4(),
        Uuid::new_v4(),
    );
    let turn_id = Uuid::new_v4();
    let outcome = |report: &TurnReport| {
        (
            report
                .result
                .as_ref()
                .map(|r| (r.ignored, r.continuation))
                .map_err(|e| *e),
            report.turn_id,
            report.conversation,
            report.accepted,
            report.transcript.clone(),
            report.chat_started,
            report.playback.clone(),
            report.research_job,
        )
    };
    let mut results = Vec::new();
    for observed in [false, true] {
        let (mut backend, server) = fixture();
        let worker = played_turn_script(server, convo, msg, a, b);
        let inspection = TurnInspection {
            id: turn_id,
            ..TurnInspection::new(Some(convo))
        };
        let audio = AudioFixture::default();
        let heard = audio.played.clone();
        let seen = Mutex::new(0usize);
        let observe = |_: &'static str, _: Instant| *seen.lock().unwrap() += 1;
        let stop = CancellationToken::new();
        let turn = VoiceTurnRequest {
            session,
            destination: Some(convo),
            samples: &[0; 64],
            legacy_interruption: None,
            replacement: None,
            inspection: &inspection,
            playback_stop: &stop,
        };
        let report = if observed {
            let (report, _) = backend.run_controlled_turn_marked(
                turn,
                |_| panic!("destination did not change"),
                |_| {},
                || Ok(audio),
                Some(&observe),
            );
            assert_eq!(*seen.lock().unwrap(), PLAYED_STAGES.len());
            report
        } else {
            backend.run_controlled_turn(
                turn,
                |_| panic!("destination did not change"),
                |_| {},
                || Ok(audio),
            )
        };
        worker.join().unwrap();
        results.push((outcome(&report), heard.lock().unwrap().clone()));
    }
    assert_eq!(results[0], results[1]);
    let (report, heard) = &results[0];
    assert_eq!(report.0, Ok((false, true)));
    assert_eq!(report.2, Some(convo));
    assert!(report.3);
    assert_eq!(report.4.as_deref(), Some("continue de onde parou"));
    assert!(report.5);
    assert_eq!(report.7, None);
    assert_eq!(heard, &[0x1234, -1, 7, 8, 9]);
}

#[test]
fn stt_route_header_token_maps_only_primary_and_fallback() {
    assert_eq!(parse_stt_route(Some("primary")), SttRoute::Primary);
    assert_eq!(parse_stt_route(Some("fallback")), SttRoute::Fallback);
    for value in [
        None,
        Some(""),
        Some("PRIMARY"),
        Some("secondary"),
        Some(" fallback"),
    ] {
        assert_eq!(parse_stt_route(value), SttRoute::Unknown);
    }
}

#[test]
fn first_audible_sample_uses_the_android_threshold_on_magnitude() {
    assert_eq!(first_audible_sample(&[]), None);
    assert_eq!(first_audible_sample(&[0, 63, -63]), None);
    assert_eq!(first_audible_sample(&[0, 63, -64, 64]), Some(2));
    assert_eq!(first_audible_sample(&[i16::MIN]), Some(0));
}

#[test]
fn unheard_answer_is_told_to_its_own_conversation_and_retried_until_stored() {
    let (backend, server) = fixture();
    let (conversation, assistant) = (Uuid::new_v4(), Uuid::new_v4());
    backend.record_unheard_later(PlaybackInterruption {
        conversation,
        turn_id: Uuid::new_v4(),
        assistant_message_id: assistant,
        segment_id: Uuid::new_v4(),
        sequence: 0,
        played_frames_in_segment: 0,
        segment_frames: None,
    });
    // The server has not stored the answer yet: the first try misses.
    let (mut miss, _) = request(&server, "/api/voice/unheard");
    write!(miss, "HTTP/1.1 404 Not Found\r\nConnection: close\r\nContent-Length: 0\r\n\r\n").unwrap();
    drop(miss);
    let (mut hit, body) = request(&server, "/api/voice/unheard");
    write!(hit, "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n").unwrap();
    let sent: Value = serde_json::from_slice(&body).unwrap();
    assert_eq!(sent["conversationId"], json!(conversation));
    assert_eq!(sent["playback"]["assistantMessageId"], json!(assistant));
    assert_eq!(sent["playback"]["playedFramesInSegment"], 0);
}

fn wake_model_reply(status: &'static str, body: Vec<u8>) -> Result<Vec<u8>> {
    let (backend, server) = fixture();
    let handle = thread::spawn(move || {
        let (mut socket, _) = request_with_method(&server, "GET", "/api/nodes/wake-model");
        write!(socket, "HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {}\r\n\r\n", body.len()).unwrap();
        let _ = socket.write_all(&body);
    });
    let result = backend.wake_model();
    handle.join().unwrap();
    result
}

#[test]
fn wake_model_returns_the_served_bytes() {
    assert_eq!(wake_model_reply("200 OK", b"fake bundle".to_vec()).unwrap(), b"fake bundle");
}

#[test]
fn wake_model_maps_a_missing_file_and_a_refused_credential() {
    assert_eq!(wake_model_reply("404 Not Found", vec![]), Err("wake_model_missing"));
    assert_eq!(wake_model_reply("401 Unauthorized", vec![]), Err("pairing_required"));
    assert_eq!(wake_model_reply("500 Internal Server Error", vec![]), Err("backend_unavailable"));
}

#[test]
fn wake_model_refuses_more_than_four_mebibytes() {
    assert_eq!(wake_model_reply("200 OK", vec![0; WAKE_MODEL_LIMIT + 1]), Err("model_invalid"));
}
