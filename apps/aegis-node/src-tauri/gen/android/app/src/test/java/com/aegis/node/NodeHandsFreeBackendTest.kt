package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.OutputStream
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ExecutionException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.atomic.AtomicInteger

/** Real loopback HTTP bytes; no backend, model, microphone or Android identity store is contacted. */
class NodeHandsFreeBackendTest {
  private val session = UUID.randomUUID().toString()
  private val conversation = UUID.randomUUID().toString()
  private val message = UUID.randomUUID().toString()
  private fun wav() = handsFreeWav(ShortArray(1600) { 42 }, 1600)

  private class RecordingSink : HandsFreePcmSink {
    val bytes=ByteArrayOutputStream()
    var finished=false
    var aborted=false
    var closed=false
    override fun write(data:ByteArray,offset:Int,count:Int) { check(!aborted && !closed);bytes.write(data,offset,count) }
    override fun finish(){check(!aborted && !closed);finished=true}
    override fun abort(){aborted=true}
    override fun close(){closed=true}
  }
  @Volatile private var lastSink=RecordingSink()
  // Existing protocol cases now stream into a simulated output instead of collecting PCM in production.
  private fun NodeHandsFreeBackend.runTurn(wav:ByteArray,sessionId:String,conversationId:String?):HandsFreeTurn {
    val sink=RecordingSink();lastSink=sink
    return execute(wav,sessionId,conversationId,sink)
  }

  private fun segmentedReply(request:Request,markers:Int=1,researchJobId:String?=null,changeFirst:(JSONObject)->Unit={}):Reply {
    val turn=JSONObject(request.text()).getString("turnId")
    val accepted=JSONObject().put("type","conversation").put("turnId",turn).put("conversationId",conversation).toString()+"\n"
    val first=JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
      .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",0).put("content","Oi.")
    changeFirst(first)
    val done=JSONObject().put("type","done").put("turnId",turn).put("conversationId",conversation)
      .put("assistantMessageId",message).put("voiceContinuation","continue").apply {
        if (researchJobId != null) put("researchJobId",researchJobId).put("voiceContinuation","close")
      }.toString()+"\n"
    return Reply(bytes=(accepted.repeat(markers)+first.toString()+"\n"+done).toByteArray())
  }
  private fun segmentPcmReply()=Reply(bytes=byteArrayOf(1,2,3,4),headers=mapOf(
    "X-Aegis-Audio-Format" to "pcm_s16le","X-Aegis-Sample-Rate" to "24000","X-Aegis-Channels" to "1"))

  @Test fun theLongSpeechCheckUsesTheConversationOfTheWakeBeforeAnyTurnPinsIt() {
    var sent: Any? = "none"
    Fixture(transcript="x",respond={request,normal->
      if(request.path!="/api/voice/direction")normal
      else { sent=JSONObject(request.text()).opt("conversationId"); Reply.json(JSONObject().put("verdict","for_her")) }
    }).use { fixture ->
      fixture.backend().judgeDirection("um texto qualquer",conversation)
      assertEquals(conversation,sent)
    }
  }

  @Test fun blankTextIsTheNoWordsVerdictWithoutAskingTheServerAndTextCarriesItsWordCount() {
    var asked = 0
    Fixture(transcript="x",respond={request,normal->
      if(request.path!="/api/voice/direction")normal
      else { asked++; Reply.json(JSONObject().put("verdict","directed")) }
    }).use { fixture ->
      val blank = fixture.backend().judgeDirection(" \n ",conversation)
      assertEquals(HandsFreeLongSpeech.Verdict.NO_WORDS,blank.verdict);assertEquals(0,blank.words);assertEquals(0,asked)
      val said = fixture.backend().judgeDirection("quero saber mais",conversation)
      assertEquals(HandsFreeLongSpeech.Verdict.FOR_HER,said.verdict);assertEquals(3,said.words);assertEquals(1,asked)
    }
  }

  @Test fun provisionalBackgroundAndEmptySpeechNeverCreateAnotherChat() {
    val previous = HandsFreeGenerationInterruption(UUID.randomUUID().toString(),"Consulta anterior")
    val context = VoiceInterruptionContext(session,conversation,previous,null,null)
    for (candidate in listOf("Aegis.","O professor ainda está explicando.")) {
      Fixture(transcript=candidate,respond={request,normal->
        if(request.path!="/api/voice/interruptions/classify")normal
        else {
          val body=JSONObject(request.text())
          assertEquals(session,body.getString("voiceSessionId"))
          assertEquals(conversation,body.getString("conversationId"))
          assertEquals(previous.turnId,body.getJSONObject("interruptedGeneration").getString("turnId"))
          assertEquals(candidate,body.getString("content"))
          Reply.json(JSONObject().put("disposition","resume"))
        }
      }).use { fixture ->
        val decision=fixture.backend().classifyInterruption(wav()){context}
        assertEquals(VoiceInterruptionDisposition.RESUME,decision.disposition)
        assertNull(decision.replacement)
        assertEquals(if(candidate=="Aegis.")1 else 2,fixture.requests.size)
        assertFalse(fixture.requests.any{it.path.startsWith("/api/chat/messages")})
      }
    }
  }

  @Test fun replacementReceiptReusesCandidateTranscriptAndResearchSessionWithoutAnotherStt() {
    val receipt=UUID.randomUUID().toString()
    val researchJob=UUID.randomUUID().toString()
    val researchVoiceSession=UUID.randomUUID().toString()
    val context=VoiceInterruptionContext(researchVoiceSession,conversation,null,null,researchJob)
    val requests=AtomicInteger()
    Fixture(transcript="Aegis, Aegis é o nome que quero usar",respond={request,normal->
      when(request.path) {
        "/api/voice/interruptions/classify" -> {
          val body=JSONObject(request.text())
          assertEquals("Aegis é o nome que quero usar",body.getString("content"))
          assertEquals(researchVoiceSession,body.getString("voiceSessionId"))
          Reply.json(JSONObject().put("disposition","replace").put("receipt",receipt))
        }
        "/api/chat/messages/stream" -> {
          requests.incrementAndGet()
          val body=JSONObject(request.text())
          assertEquals("Aegis é o nome que quero usar",body.getString("content"))
          assertEquals(researchVoiceSession,body.getString("voiceSessionId"))
          assertEquals(researchJob,body.getString("researchJobId"))
          assertEquals(receipt,body.getString("interruptionReceipt"))
          segmentedReply(request)
        }
        "/api/voice/speech/segments" -> segmentPcmReply()
        else -> normal
      }
    }).use { fixture ->
      val decision=fixture.backend().classifyInterruption(wav()){context}
      assertEquals(VoiceInterruptionDisposition.REPLACE,decision.disposition)
      val playback=RecordingSink()
      val next=fixture.backend().execute(wav(),session,conversation,playback,null,incremental=true,
        preparedInterruption=checkNotNull(decision.replacement))
      assertTrue(next.playedAudio)
      assertEquals(1,requests.get())
      assertEquals(1,fixture.requests.count{it.path=="/api/voice/transcriptions"})
    }
  }

  private fun failingReply(request:Request,storedText:Boolean):Reply {
    val turn=JSONObject(request.text()).getString("turnId")
    val accepted=JSONObject().put("type","conversation").put("turnId",turn).put("conversationId",conversation).toString()+"\n"
    val first=JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
      .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",0).put("content","Oi.").toString()+"\n"
    val error=JSONObject().put("type","error").put("turnId",turn).toString()+"\n"
    return Reply(bytes=(accepted+(if(storedText)first else "")+error).toByteArray())
  }

  @Test fun aFailureTellsWhetherTheNewAnswerHadBeenStoredSoTheOldOneIsNotReadOverIt() {
    for(stored in listOf(false,true)) {
      Fixture(respond={request,normal->
        when(request.path) {
          "/api/chat/messages/stream" -> failingReply(request,stored)
          "/api/voice/speech/segments" -> segmentPcmReply()
          else -> normal
        }
      }).use { fixture ->
        val backend=fixture.backend()
        assertFalse(backend.answerBegan)
        assertThrows(Exception::class.java){backend.execute(wav(),session,conversation,RecordingSink(),null,incremental=true)}
        assertEquals("stored=$stored",stored,backend.answerBegan)
      }
    }
  }

  @Test fun unheardPositionIsSentToTheConversationItBelongsToEvenWhenTheNextTurnStartsAnother() {
    val position=HandsFreePlaybackInterruption(conversation,UUID.randomUUID().toString(),message,UUID.randomUUID().toString(),0,0L,null)
    Fixture(respond={request,normal->
      if(request.path=="/api/voice/unheard")Reply(bytes=ByteArray(0)) else normal
    }).use { fixture ->
      fixture.backend().recordUnheard(position)
      val sent=fixture.requests.single{it.path=="/api/voice/unheard"}
      val body=JSONObject(sent.text())
      assertEquals(conversation,body.getString("conversationId"))
      assertEquals(position.assistantMessageId,body.getJSONObject("playback").getString("assistantMessageId"))
      assertEquals(0,body.getJSONObject("playback").getInt("sequence"))
    }
  }

  @Test fun stoppingSpeechWhileAnAnswerGeneratesDrainsConversationWithoutRequestingTts() {
    val researchJob=UUID.randomUUID().toString()
    val preserved=mutableListOf<String>()
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream")segmentedReply(request,researchJobId=researchJob)
      else normal
    }).use { fixture ->
      val backend=fixture.backend(onResearchDelegated={_,job,_,_->preserved.add(job)})
      val pcm=RecordingSink()
      val turn=backend.execute(wav(),session,conversation,pcm,null,incremental=true,onConversation={backend.stopReading()})
      assertTrue(turn.readingStopped)
      assertFalse(turn.playedAudio)
      assertFalse(turn.continueListening)
      assertEquals(listOf(researchJob),preserved)
      assertFalse(fixture.requests.any{it.path=="/api/voice/speech/segments" || it.method=="DELETE"})
      assertEquals(0,pcm.bytes.size())
    }
  }

  @Test fun stoppingSpeechDrainsAnAlreadyOpenSegmentWithoutCancellingTheAnswer() {
    val stopped = CountDownLatch(1)
    val segmentSent = CountDownLatch(1)
    val writes = AtomicInteger()
    val segment = ByteArray(4 * 1024 * 1024) { 42 }
    Fixture(respond={request,normal->
      when (request.path) {
        "/api/chat/messages/stream" -> {
          val chat = segmentedReply(request)
          val terminalAt = chat.bytes.copyOf(chat.bytes.size-1).lastIndexOf('\n'.code.toByte())+1
          check(terminalAt > 0)
          chat.copy(stream={ output ->
            output.write(chat.bytes,0,terminalAt)
            output.flush()
            check(segmentSent.await(5,TimeUnit.SECONDS))
            output.write(chat.bytes,terminalAt,chat.bytes.size-terminalAt)
          })
        }
        "/api/voice/speech/segments" -> segmentPcmReply().copy(bytes=segment,stream={ output ->
          output.write(segment,0,8192)
          output.flush()
          check(stopped.await(5,TimeUnit.SECONDS))
          output.write(segment,8192,segment.size-8192)
          output.flush()
          segmentSent.countDown()
        })
        else -> normal
      }
    }).use { fixture ->
      val backend = fixture.backend()
      val pcm = object : HandsFreePcmSink {
        override fun write(bytes:ByteArray,offset:Int,count:Int) {
          assertEquals(1,writes.incrementAndGet())
          backend.stopReading()
          stopped.countDown()
        }
        override fun finish() = error("Stopped PCM reached the playback finish")
        override fun abort() = Unit
        override fun close() = Unit
      }
      val turn = backend.execute(wav(),session,conversation,pcm,null,incremental=true)
      assertTrue(turn.readingStopped)
      assertFalse(turn.playedAudio)
      assertEquals(conversation,turn.conversationId)
      assertEquals(1,writes.get())
      assertFalse(fixture.requests.any { it.method=="DELETE" })
    }
  }

  @Test fun delegatedResearchAnnouncesThenUsesSeparateAudioForTheOriginatingSession() {
    data class Delivery(val origin:NodeNativeSession.Session,val job:String,val voice:String,val conversation:String)
    val jobId=UUID.randomUUID().toString()
    val jobPath="/api/chat/research-jobs/$jobId"
    val completions=CopyOnWriteArrayList<Delivery>()
    val researchState=AtomicReference("running")
    val answerPcm=ByteArray(24_000*2*61){ if (it%2==0) 5 else 6 }
    Fixture(respond={request,normal->
      when(request.path) {
        "/api/chat/messages/stream" -> segmentedReply(request,researchJobId=jobId)
        "/api/voice/speech/segments" -> segmentPcmReply()
        jobPath -> {
          assertEquals("GET",request.method)
          assertEquals("AegisNode synthetic-credential",request.authorization)
          Reply.json(JSONObject().put("id",jobId).put("state",researchState.get()))
        }
        "$jobPath/speech" -> {
          assertEquals("POST",request.method)
          assertEquals("AegisNode synthetic-credential",request.authorization)
          val payload=JSONObject(request.text())
          assertEquals(setOf("voiceSessionId"),payload.keys().asSequence().toSet())
          assertEquals(session,payload.getString("voiceSessionId"))
          segmentPcmReply().copy(bytes=answerPcm)
        }
        else -> normal
      }
    }).use { fixture ->
      val announcement=RecordingSink()
      val turn=fixture.backend(onResearchDelegated={origin,job,voice,destination->completions.add(Delivery(origin,job,voice,destination))})
        .execute(wav(),session,conversation,announcement,null,incremental=true)
      assertTrue(turn.playedAudio)
      assertFalse(turn.continueListening)
      assertTrue(announcement.finished)
      assertArrayEquals(byteArrayOf(1,2,3,4),announcement.bytes.toByteArray())
      assertEquals(listOf(Delivery(fixture.identity,jobId,session,conversation)),completions.toList())
      assertTrue(fixture.requests.none{it.path.startsWith(jobPath)})

      val worker=fixture.backend()
      assertEquals("running",worker.researchJobState(jobId))
      assertTrue(fixture.requests.none{it.path=="$jobPath/speech"})
      researchState.set("completed")
      assertEquals("completed",worker.researchJobState(jobId))
      val answer=RecordingSink()
      worker.speakResearch(jobId,session,answer)
      assertTrue(answer.finished)
      assertTrue(answer.closed)
      assertArrayEquals(answerPcm,answer.bytes.toByteArray())
      assertEquals(1,fixture.requests.count{it.path=="/api/voice/transcriptions"})
      assertEquals(1,fixture.requests.count{it.path=="/api/chat/messages/stream"})
      assertEquals(1,fixture.requests.count{it.path=="$jobPath/speech"})
    }
  }

  @Test fun unavailableOrPendingResearchDoesNotWriteAnyAudio() {
    val jobId=UUID.randomUUID().toString()
    for (status in listOf(404,409)) Fixture(respond={request,normal->
      if (request.path=="/api/chat/research-jobs/$jobId/speech") Reply(status) else normal
    }).use { fixture ->
      val answer=RecordingSink()
      val failure=assertThrows(NodeNativeSession.HttpFailure::class.java) {
        fixture.backend().speakResearch(jobId,session,answer)
      }
      assertEquals(status,failure.status)
      assertFalse(answer.finished)
      assertTrue(answer.aborted)
      assertTrue(answer.closed)
      assertEquals(0,answer.bytes.size())
    }
  }

  @Test fun interruptingDeferredSpeechStopsTheCurrentPcmAndDoesNotRestartIt() {
    val jobId=UUID.randomUUID().toString()
    val speechPath="/api/chat/research-jobs/$jobId/speech"
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false)
    val release=CountDownLatch(1)
    Fixture(respond={request,normal->
      if (request.path==speechPath) segmentPcmReply().copy(bytes=ByteArray(100),stream={output->
        output.write(byteArrayOf(5,6,7,8));output.flush()
        check(release.await(5,TimeUnit.SECONDS))
        output.write(ByteArray(96));output.flush()
      }) else normal
    }).use { fixture ->
      val backend=fixture.backend()
      val executor=Executors.newSingleThreadExecutor()
      try {
        val answer=executor.submit<Unit>{backend.speakResearch(jobId,session,HandsFreeStreamingPcmSink({device}))}
        assertTrue(device.firstWrite.await(5,TimeUnit.SECONDS))
        backend.requestCancellation()
        assertThrows(ExecutionException::class.java){answer.get(5,TimeUnit.SECONDS)}
        assertEquals(0,device.queuedFrames)
        assertTrue(device.closed)
        assertArrayEquals(byteArrayOf(5,6,7,8),device.recorded.toByteArray())
        assertEquals(listOf(speechPath),fixture.requests.map{it.path})
      } finally {release.countDown();backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun standaloneAcknowledgementsCloseDeferredSpeechButLongerCommandsProceed() {
    data class FollowUp(val text:String,val afterResearch:Boolean,val closes:Boolean)
    val cases=listOf(
      FollowUp("OK!",true,true),
      FollowUp("beleza.",true,true),
      FollowUp("Tá bom!",true,true),
      FollowUp("Ah não, beleza.",true,true),
      FollowUp("OK, obrigado.",true,true),
      FollowUp("Pode parar.",true,true),
      FollowUp("beleza, continue",true,false),
      FollowUp("beleza, e no Rio?",true,false),
      FollowUp("obrigada, confira a fonte",true,false),
      FollowUp("OK!",false,false)
    )
    for (followUp in cases) Fixture(transcript=followUp.text).use { fixture ->
      val sink=RecordingSink()
      val turn=fixture.backend().execute(wav(),session,conversation,sink,null,
        closeResearchOnAcknowledgement=followUp.afterResearch)
      assertEquals(followUp.text,!followUp.closes,turn.playedAudio)
      assertEquals(followUp.text,!followUp.closes,sink.finished)
      val paths=fixture.requests.map{it.path}
      if (followUp.closes) assertEquals(listOf("/api/voice/transcriptions"),paths)
      else {
        assertEquals(listOf("/api/voice/transcriptions","/api/chat/messages","/api/voice/speech"),paths)
        assertEquals(followUp.text,JSONObject(fixture.requests[1].text()).getString("content"))
      }
    }
  }

  @Test fun silentIgnoreEndsTheTurnWithoutAudioOrChatChangesInEitherMode() {
    for (incremental in listOf(false, true)) for (destination in listOf(null, conversation)) {
      val stages = CopyOnWriteArrayList<String>()
      val changes = CopyOnWriteArrayList<String>()
      val reported = CopyOnWriteArrayList<String>()
      Fixture(transcript="Trecho de uma conversa de fundo",respond={request,normal->
        when (request.path) {
          "/api/chat/messages" -> Reply(204)
          "/api/chat/messages/stream" -> Reply(bytes=(JSONObject().put("type","ignored")
            .put("turnId",JSONObject(request.text()).getString("turnId")).toString()+"\n").toByteArray())
          else -> normal
        }
      }).use { fixture ->
        val sink = RecordingSink()
        val turn = fixture.backend(onChanged={_,id->changes.add(id)},onStage={stage,_->stages.add(stage)})
          .execute(wav(),session,destination,sink,null,incremental=incremental,onConversation={reported.add(it)})
        assertEquals(HandsFreeTurn(destination,false,false,ignored=true),turn)
        assertTrue(stages.contains("ignored"))
        assertTrue(stages.none{it=="failed" || it.startsWith("tts_")})
        assertTrue(changes.isEmpty())
        assertTrue(reported.isEmpty())
        assertTrue(sink.closed)
        assertFalse(sink.aborted)
        assertFalse(sink.finished)
        assertEquals(0,sink.bytes.size())
        val chatPath=if(incremental)"/api/chat/messages/stream" else "/api/chat/messages"
        assertEquals(listOf("/api/voice/transcriptions",chatPath),fixture.requests.map{it.path})
        val chat=JSONObject(fixture.requests.last().text())
        assertTrue(chat.getBoolean("allowSilentIgnore"))
        assertEquals(java.util.TimeZone.getDefault().id,chat.getString("timeZoneId"))
        assertEquals(destination,chat.optString("conversationId").takeUnless{chat.isNull("conversationId")})
      }
    }
  }

  @Test fun shortCommandsAndLegacyResponseContinueToUseTheNormalVoicePath() {
    for (incremental in listOf(false, true)) for (command in listOf("sim","pare","pode continuar")) {
      Fixture(transcript=command,respond={request,normal->
        when(request.path) {
          "/api/chat/messages/stream" -> segmentedReply(request)
          "/api/voice/speech/segments" -> segmentPcmReply()
          else -> normal
        }
      }).use { fixture ->
        val sink=RecordingSink()
        val result=fixture.backend().execute(wav(),session,conversation,sink,null,incremental=incremental)
        val chat=JSONObject(fixture.requests.first{it.path.startsWith("/api/chat/messages")}.text())
        assertEquals(command,chat.getString("content"))
        assertTrue(chat.getBoolean("allowSilentIgnore"))
        assertEquals(java.util.TimeZone.getDefault().id,chat.getString("timeZoneId"))
        assertFalse(result.ignored)
        assertTrue(result.playedAudio)
        assertTrue(sink.finished)
      }
    }
  }

  @Test fun toolStatusPublishesOnlyAfterAcceptanceAndClearsAtTerminal() {
    val projected=CopyOnWriteArrayList<JSONObject>()
    Fixture(respond={request,normal->
      when(request.path) {
        "/api/chat/messages/stream" -> {
          val payload = JSONObject(request.text())
          assertTrue(payload.getBoolean("includeWebResearchSources"))
          val turn = payload.getString("turnId")
          fun status(state:String,category:String="web_search",destination:String?=null)=JSONObject()
            .put("type","tool_status").put("turnId",turn).put("category",category)
            .put("state",state).put("message",when(category) {
              "python" -> "Executando Python…"
              "video" -> "Analisando vídeo…"
              else -> "Pesquisando na web…"
            })
            .apply{destination?.let{put("conversationId",it)}}
          fun sources(destination: String) = JSONObject().put("type", "web_research_sources")
            .put("turnId", turn).put("conversationId", destination)
            .put("sources", JSONArray()
              .put(JSONObject().put("url", "https://example.org/source").put("count", 2))
              .put(JSONObject().put("url", "https://user:secret@example.org/source").put("count", 1))
              .put(JSONObject().put("url", "https://example.org/unobserved").put("count", 0)))
          val rows=String(segmentedReply(request).bytes,Charsets.UTF_8).trimEnd().split("\n")
          Reply(bytes=((listOf(status("started").toString(), sources(conversation).toString(), rows.first(),
            status("started").toString(),status("arbitrary").toString(),status("started","memory").toString(),
            status("started",destination=UUID.randomUUID().toString()).toString(),
            sources(UUID.randomUUID().toString()).toString(), sources(conversation).toString(), status("completed").toString(),
            status("started","python").toString(),status("started","video").toString())+
            rows.drop(1)).joinToString("\n")+"\n").toByteArray())
        }
        "/api/voice/speech/segments" -> segmentPcmReply()
        else -> normal
      }
    }).use{fixture->
      val result=fixture.backend(onVoiceSearchProgress={_,event->projected.add(event)})
        .execute(wav(),session,conversation,RecordingSink(),null,incremental=true)
      assertTrue(result.playedAudio)
      assertEquals(listOf("conversation","tool_status","web_research_sources","tool_status","tool_status","tool_status","done"),projected.map{it.getString("type")})
      assertEquals("started",projected[1].getJSONObject("toolStatus").getString("state"))
      val sources = projected[2].getJSONArray("sources")
      assertEquals(1, sources.length())
      assertEquals("https://example.org/source", sources.getJSONObject(0).getString("url"))
      assertEquals(2, sources.getJSONObject(0).getInt("count"))
      assertEquals("completed",projected[3].getJSONObject("toolStatus").getString("state"))
      assertEquals("python",projected[4].getJSONObject("toolStatus").getString("category"))
      assertEquals("video",projected[5].getJSONObject("toolStatus").getString("category"))
      assertEquals(message,projected.last().getString("assistantMessageId"))
      assertTrue(projected.all{it.getString("conversationId")==conversation})
      assertEquals(1,projected.map{it.getString("turnId")}.distinct().size)
    }
  }

  @Test fun searchProgressClosesAnAcceptedCancelledTurnWithoutFurtherStatus() {
    val projected=CopyOnWriteArrayList<JSONObject>()
    Fixture(respond={request,normal->
      if(request.path!="/api/chat/messages/stream")normal else {
        val turn=JSONObject(request.text()).getString("turnId")
        val rows=String(segmentedReply(request).bytes,Charsets.UTF_8).trimEnd().split("\n")
        val started=JSONObject().put("type","tool_status").put("turnId",turn).put("category","web_search")
          .put("state","started").put("message","Pesquisando na web…")
        val completed=JSONObject(started.toString()).put("state","completed")
        Reply(bytes=((listOf(rows.first(),started.toString(),completed.toString())+rows.drop(1)).joinToString("\n")+"\n").toByteArray())
      }
    }).use{fixture->
      lateinit var backend:NodeHandsFreeBackend
      backend=fixture.backend(onVoiceSearchProgress={_,event->
        projected.add(event)
        if(event.getString("type")=="tool_status")backend.requestCancellation()
      })
      assertThrows(Exception::class.java){backend.execute(wav(),session,conversation,RecordingSink(),null,incremental=true)}
      assertEquals(listOf("conversation","tool_status","interrupted"),projected.map{it.getString("type")})
      assertTrue(projected.all{it.getString("conversationId")==conversation})
      assertFalse(fixture.requests.any{it.path=="/api/voice/speech/segments"})
    }
  }

  @Test fun aMalformedOrNonexclusiveIgnoreCannotCompleteAnInteraction() {
    for(failure in listOf("turn","extra","before","after","duplicate","truncated")) {
      val changes=CopyOnWriteArrayList<String>()
      val reported=CopyOnWriteArrayList<String>()
      Fixture(respond={request,normal->
        if(request.path!="/api/chat/messages/stream")normal else {
          val turn=JSONObject(request.text()).getString("turnId")
          val ignored=JSONObject().put("type","ignored").put("turnId",if(failure=="turn")UUID.randomUUID().toString() else turn)
          if(failure=="extra")ignored.put("conversationId",conversation)
          val marker=JSONObject().put("type","tool_status").put("turnId",turn)
          val conversationMarker=JSONObject().put("type","conversation").put("turnId",turn).put("conversationId",conversation)
          val events=when(failure) {
            "before" -> listOf(marker,ignored)
            "after" -> listOf(ignored,conversationMarker)
            "duplicate" -> listOf(ignored,ignored)
            else -> listOf(ignored)
          }
          val bytes=(events.joinToString("\n")+"\n").toByteArray()
          if(failure=="truncated")Reply(bytes=bytes+byteArrayOf(32),stream={out->out.write(bytes);out.flush()})
          else Reply(bytes=bytes)
        }
      }).use{fixture->
        val sink=RecordingSink()
        assertThrows(Exception::class.java) {
          fixture.backend(onChanged={_,id->changes.add(id)}).execute(wav(),session,null,sink,null,
            incremental=true,onConversation={reported.add(it)})
        }
        assertTrue(failure,changes.isEmpty())
        assertTrue(failure,reported.isEmpty())
        assertTrue(failure,sink.closed)
        assertTrue(failure,sink.aborted)
        assertFalse(failure,fixture.requests.any{it.path.startsWith("/api/voice/speech")})
      }
    }
  }

  @Test fun emptySuccessfulHttpResponseIsNotAnIgnoreDecision() {
    Fixture(respond={request,normal->if(request.path=="/api/chat/messages")Reply(200) else normal}).use {fixture ->
      assertThrows(Exception::class.java){fixture.backend().runTurn(wav(),session,null)}
      assertFalse(fixture.requests.any{it.path.startsWith("/api/voice/speech")})
    }
  }

  @Test fun conversationCallbackReportsOnceBeforeSegmentSpeechWithAndWithoutMarker() {
    for(markers in listOf(0,1,2)) {
      val destinations=CopyOnWriteArrayList<String>()
      Fixture(respond={request,normal->when(request.path) {
        "/api/chat/messages/stream"->segmentedReply(request,markers)
        "/api/voice/speech/segments"->{assertEquals(listOf(conversation),destinations);segmentPcmReply()}
        else->normal
      }}).use{fixture->
        val turn=fixture.backend().execute(wav(),session,null,RecordingSink(),null,incremental=true,
          onConversation={destinations.add(it)})
        assertEquals(conversation,turn.conversationId)
        assertEquals(listOf(conversation),destinations)
        assertEquals(1,fixture.requests.count{it.path=="/api/voice/speech/segments"})
      }
    }
  }

  @Test fun latencyDetailHeaderIsSentOnlyForPreviewChatStream() {
    for (preview in listOf(true, false)) {
      Fixture(respond={request,normal->when(request.path) {
        "/api/chat/messages/stream"->segmentedReply(request)
        "/api/voice/speech/segments"->segmentPcmReply()
        else->normal
      }}).use{fixture->
        fixture.backend(preview=preview).execute(wav(),session,null,RecordingSink(),null,incremental=true)
        assertEquals(if (preview) "1" else "", fixture.requests.single{it.path=="/api/chat/messages/stream"}.latencyDetail)
        assertTrue(fixture.requests.filter{it.path!="/api/chat/messages/stream"}.all{it.latencyDetail.isEmpty()})
      }
    }
  }

  @Test fun malformedLatencyInDoneNeverFailsTheStreamedTurn() {
    Fixture(respond={request,normal->when(request.path) {
      "/api/chat/messages/stream"->{
        val turn=JSONObject(request.text()).getString("turnId")
        val accepted=JSONObject().put("type","conversation").put("turnId",turn).put("conversationId",conversation).toString()+"\n"
        val first=JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",0).put("content","Oi.")
        val done=JSONObject().put("type","done").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("voiceContinuation","continue")
          .put("latency",JSONObject().put("stages",JSONArray().put(JSONObject().put("stage","Chat.enter").put("endMs",4).put("totalMs",0).put("n",0))))
        Reply(bytes=(accepted+first.toString()+"\n"+done.toString()+"\n").toByteArray())
      }
      "/api/voice/speech/segments"->segmentPcmReply()
      else->normal
    }}).use{fixture->
      val turn=fixture.backend().execute(wav(),session,null,RecordingSink(),null,incremental=true)
      assertEquals(conversation,turn.conversationId)
      assertEquals(1,fixture.requests.count{it.path=="/api/voice/speech/segments"})
    }
  }

  @Test fun conversationCallbackReportsCommittedDestinationBeforeCancellationWithoutSpeech() {
    val destinations=CopyOnWriteArrayList<String>()
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream") {
        val turn=JSONObject(request.text()).getString("turnId")
        Reply(bytes=(JSONObject().put("type","conversation").put("turnId",turn)
          .put("conversationId",conversation).toString()+"\n").toByteArray())
      } else normal
    }).use{fixture->
      val backend=fixture.backend()
      assertThrows(java.util.concurrent.CancellationException::class.java) {
        backend.execute(wav(),session,null,RecordingSink(),null,incremental=true,onConversation={
          destinations.add(it);backend.requestCancellation()
        })
      }
      assertEquals(listOf(conversation),destinations)
      assertFalse(fixture.requests.any{it.path.startsWith("/api/voice/speech") && it.method=="POST"})
    }
  }

  @Test fun interruptionWhilePlayingLetsTheNextTurnReuseTheConversationAndVoiceSession() {
    Fixture(respond={request,normal->when(request.path) {
      "/api/chat/messages/stream"->segmentedReply(request)
      "/api/voice/speech/segments"->segmentPcmReply()
      else->normal
    }}).use{fixture->
      val old = fixture.backend()
      val first = RecordingSink()
      var destination: String? = null
      var position: HandsFreePlaybackInterruption? = null
      val interrupting = object : HandsFreePcmSink by first {
        override fun write(bytes: ByteArray, offset: Int, count: Int) {
          first.write(bytes, offset, count)
          assertEquals(conversation, destination)
          position = old.playbackInterruption(1)
          old.requestCancellation()
        }
      }
      assertThrows(java.util.concurrent.CancellationException::class.java) {
        old.execute(wav(), session, null, interrupting, null, incremental=true) { destination=it }
      }
      assertTrue(first.aborted)
      assertFalse(first.finished)
      val next = RecordingSink()
      val result = fixture.backend().execute(wav(), session, checkNotNull(destination), next, null, incremental=true,
        interruptedPlayback = checkNotNull(position))
      val chat = fixture.requests.filter { it.path=="/api/chat/messages/stream" }.map { JSONObject(it.text()) }
      assertEquals(2, chat.size)
      assertTrue(chat[0].isNull("conversationId"))
      assertEquals(conversation, chat[1].getString("conversationId"))
      assertEquals(listOf(session, session), chat.map { it.getString("voiceSessionId") })
      assertNotEquals(chat[0].getString("turnId"), chat[1].getString("turnId"))
      assertFalse(chat[0].has("interruptedPlayback"))
      val pointer = chat[1].getJSONObject("interruptedPlayback")
      assertEquals(chat[0].getString("turnId"), pointer.getString("turnId"))
      assertEquals(message, pointer.getString("assistantMessageId"))
      assertEquals(0, pointer.getInt("sequence"))
      assertEquals(1L, pointer.getLong("playedFramesInSegment"))
      assertTrue(next.finished)
      assertFalse(next.aborted)
      assertEquals(conversation, result.conversationId)
    }
  }

  @Test fun processingInterruptionCancelsWithoutPlaybackAndCarriesPriorTurnBeforeConversationMarker() {
    val firstChat=CountDownLatch(1)
    val finishOld=CountDownLatch(1)
    val chatCalls=AtomicInteger()
    val transcriptionCalls=AtomicInteger()
    Fixture(respond={request,normal->when(request.path) {
      "/api/voice/transcriptions"->Reply.json(JSONObject(normal.bytes.toString(Charsets.UTF_8))
        .put("text",if(transcriptionCalls.incrementAndGet()==1)"Aegis, conte uma história" else "Melhor uma história curta"))
      "/api/chat/messages/stream"->if(chatCalls.incrementAndGet()==1) {
        firstChat.countDown()
        check(finishOld.await(8,TimeUnit.SECONDS))
        segmentedReply(request)
      } else segmentedReply(request)
      "/api/voice/speech/segments"->segmentPcmReply()
      else->normal
    }}).use{fixture->
      val old=fixture.backend()
      val first=RecordingSink()
      val started=AtomicInteger()
      val worker=Executors.newSingleThreadExecutor()
      try {
        val running=worker.submit<HandsFreeTurn>{
          old.execute(wav(),session,null,first,null,incremental=true,onProcessing={
            assertNull(old.generationInterruption());started.incrementAndGet()
          })
        }
        assertTrue(firstChat.await(5,TimeUnit.SECONDS))
        assertEquals(1,started.get())
        val previous=checkNotNull(old.generationInterruption())
        assertEquals("conte uma história",previous.previousContent)
        assertNull(old.playbackInterruption(0))
        old.requestCancellation()
        val error=assertThrows(ExecutionException::class.java){running.get(5,TimeUnit.SECONDS)}
        assertTrue(error.cause is java.util.concurrent.CancellationException)
        assertTrue(first.aborted);assertFalse(first.finished);assertEquals(0,first.bytes.size())
        assertFalse(fixture.requests.any{it.path=="/api/voice/speech/segments"})
        val next=RecordingSink()
        val result=fixture.backend().execute(wav(),session,null,next,null,incremental=true,interruptedGeneration=previous)
        val chat=fixture.requests.filter{it.path=="/api/chat/messages/stream"}.map{JSONObject(it.text())}
        assertEquals(2,chat.size)
        assertEquals(listOf(session,session),chat.map{it.getString("voiceSessionId")})
        assertTrue(chat[1].isNull("conversationId"))
        assertEquals("Melhor uma história curta",chat[1].getString("content"))
        val interrupted=chat[1].getJSONObject("interruptedGeneration")
        assertEquals(setOf("turnId","previousContent"),interrupted.keys().asSequence().toSet())
        assertEquals(chat[0].getString("turnId"),interrupted.getString("turnId"))
        assertEquals("conte uma história",interrupted.getString("previousContent"))
        assertFalse(chat[1].has("interruptedPlayback"))
        assertEquals(conversation,result.conversationId)
        assertTrue(next.finished)
      }finally{finishOld.countDown();old.requestCancellation();worker.shutdownNow()}
    }
  }

  @Test fun invalidFirstStreamBoundaryNeverReportsAConversation() {
    for(failure in listOf("turn","conversation","requested","message","segment","sequence","content")) {
      val destinations=CopyOnWriteArrayList<String>()
      Fixture(respond={request,normal->
        if(request.path=="/api/chat/messages/stream")segmentedReply(request,markers=0){first->when(failure) {
          "turn"->first.put("turnId",UUID.randomUUID().toString())
          "conversation"->first.put("conversationId","invalid")
          "requested"->first.put("conversationId",UUID.randomUUID().toString())
          "message"->first.put("assistantMessageId","invalid")
          "segment"->first.put("segmentId","invalid")
          "sequence"->first.put("sequence",2)
          "content"->first.put("content","")
        }} else normal
      }).use{fixture->
        assertThrows(Exception::class.java) {
          fixture.backend().execute(wav(),session,conversation,RecordingSink(),null,incremental=true,
            onConversation={destinations.add(it)})
        }
        assertTrue(failure,destinations.isEmpty())
        assertFalse(fixture.requests.any{it.path=="/api/voice/speech/segments"})
      }
    }
  }

  @Test fun revokedIdentityBeforeCommittedStreamBoundaryNeverReportsAConversation() {
    val destinations=CopyOnWriteArrayList<String>()
    val authority=AtomicReference<NodeNativeSession.Session>()
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream") {
        authority.set(authority.get().copy(credential="revoked-test-credential"))
        segmentedReply(request)
      } else normal
    }).use{fixture->
      authority.set(fixture.identity)
      val backend=NodeHandsFreeBackend({authority.get()})
      assertThrows(Exception::class.java) {
        backend.execute(wav(),session,null,RecordingSink(),null,incremental=true,onConversation={destinations.add(it)})
      }
      assertTrue(destinations.isEmpty())
      assertFalse(fixture.requests.any{it.path=="/api/voice/speech/segments"})
    }
  }

  @Test fun conversationCallbackPrecedesJsonSpeechAndSurvivesTtsFailure() {
    val destinations=CopyOnWriteArrayList<String>()
    Fixture(respond={request,normal->
      if(request.path=="/api/voice/speech") {assertEquals(listOf(conversation),destinations);Reply(503)} else normal
    }).use{fixture->
      assertThrows(Exception::class.java) {
        fixture.backend().execute(wav(),session,null,RecordingSink(),null,onConversation={destinations.add(it)})
      }
      assertEquals(listOf(conversation),destinations)
    }
  }

  @Test fun emptySttAndInvalidJsonNeverReportAnUnvalidatedConversation() {
    for(failure in listOf("empty","conversation","message-conversation","message","role")) {
      val destinations=CopyOnWriteArrayList<String>()
      Fixture(transcript=if(failure=="empty")"Aegis" else "Aegis, diga oi",respond={request,normal->
        if(request.path=="/api/chat/messages") {
          val json=JSONObject(String(normal.bytes))
          when(failure) {
            "conversation"->json.put("conversationId",UUID.randomUUID().toString())
            "message-conversation"->json.getJSONObject("message").put("conversationId",UUID.randomUUID().toString())
            "message"->json.getJSONObject("message").put("id","invalid")
            "role"->json.getJSONObject("message").put("role","user")
          }
          Reply.json(json)
        } else normal
      }).use{fixture->
        val call={fixture.backend().execute(wav(),session,conversation,RecordingSink(),null,
          onConversation={destinations.add(it)})}
        if(failure=="empty")call() else assertThrows(Exception::class.java){call()}
        assertTrue(failure,destinations.isEmpty())
        assertFalse(fixture.requests.any{it.path=="/api/voice/speech" && it.method=="POST"})
      }
    }
  }

  @Test fun reboundBackendSessionCannotReportAnotherConversation() {
    Fixture().use{fixture->
      val backend=fixture.backend()
      backend.runTurn(wav(),session,null)
      val requests=fixture.requests.size
      val destinations=CopyOnWriteArrayList<String>()
      for(next in listOf(UUID.randomUUID().toString() to conversation,session to UUID.randomUUID().toString())) {
        assertThrows(IllegalArgumentException::class.java) {
          backend.execute(wav(),next.first,next.second,RecordingSink(),null,onConversation={destinations.add(it)})
        }
      }
      assertTrue(destinations.isEmpty())
      assertEquals(requests,fixture.requests.size)
    }
  }

  @Test fun persistedChatInvalidatesBeforeSpeechEvenWhenTtsFails() {
    val changes=mutableListOf<String>()
    Fixture(respond={request,normal->
      if(request.path=="/api/voice/speech") {assertEquals(listOf(conversation),changes);Reply(503)} else normal
    }).use { fixture ->
      val backend=fixture.backend(onChanged={_,id->changes.add(id)})
      assertThrows(Exception::class.java){backend.runTurn(wav(),session,null)}
      assertEquals(listOf(conversation),changes)
    }
  }

  @Test fun delayedOldIdentityResponseCannotEraseNewIdentityJournal() {
    val entered=CountDownLatch(1);val release=CountDownLatch(1)
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages"){entered.countDown();check(release.await(5,TimeUnit.SECONDS))};normal
    }).use {fixture->
      val authority=AtomicReference(fixture.identity)
      val backend=NodeHandsFreeBackend({authority.get()})
      val executor=Executors.newSingleThreadExecutor()
      try {
        val old=executor.submit<HandsFreeTurn>{backend.runTurn(wav(),session,null)}
        assertTrue(entered.await(5,TimeUnit.SECONDS))
        val replacement=fixture.identity.copy(nodeId="replacement-node",credential="replacement-credential")
        authority.set(replacement)
        val destination=UUID.randomUUID().toString()
        NodeConversationChanges.changed(replacement,destination)
        release.countDown()
        assertThrows(ExecutionException::class.java){old.get(5,TimeUnit.SECONDS)}
        val replay=JSONObject(NodeConversationChanges.snapshot(replacement)).getJSONArray("changes")
        assertEquals(1,replay.length());assertEquals(destination,replay.getJSONObject(0).getString("conversationId"))
      }finally{release.countDown();backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun emptySttAndInvalidChatNeverInvalidateAnUnpersistedDestination() {
    for(empty in listOf(true,false)) {
      val changes=mutableListOf<String>()
      Fixture(transcript=if(empty) "Aegis" else "Aegis, diga oi",respond={request,normal->
        if(!empty && request.path=="/api/chat/messages") Reply.json(JSONObject(String(normal.bytes)).put("conversationId","invalid")) else normal
      }).use {fixture->
        val backend=fixture.backend(onChanged={_,id->changes.add(id)})
        if(empty)backend.runTurn(wav(),session,null) else assertThrows(Exception::class.java){backend.runTurn(wav(),session,null)}
        assertTrue(changes.isEmpty())
      }
    }
  }

  @Test fun streamingPersistenceInvalidatesBeforePlaybackDrainAndSurvivesTtsFailure() {
    val changes=java.util.concurrent.CopyOnWriteArrayList<String>()
    val firstPersisted=CountDownLatch(1)
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream") {
        val turn=JSONObject(request.text()).getString("turnId")
        val accepted=JSONObject().put("type","conversation").put("turnId",turn).put("conversationId",conversation).toString()+"\n"
        val segment=JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",0).put("content","Oi.").toString()+"\n"
        val done=JSONObject().put("type","done").put("turnId",turn).put("conversationId",conversation).put("assistantMessageId",message).toString()+"\n"
        Reply(bytes=(accepted+segment+done).toByteArray(),stream={out->
          out.write(accepted.toByteArray());out.flush();assertTrue(firstPersisted.await(5,TimeUnit.SECONDS))
          out.write((segment+done).toByteArray());out.flush()
        })
      } else if(request.path=="/api/voice/speech/segments") Reply(503) else normal
    }).use {fixture->
      val backend=fixture.backend(onChanged={_,id->changes.add(id);firstPersisted.countDown()})
      assertThrows(Exception::class.java){backend.execute(wav(),session,null,RecordingSink(),HandsFreeTurnLatency(),incremental=true)}
      assertEquals(listOf(conversation,conversation,conversation),changes)
    }
  }

  @Test fun immediateCancellationBlocksChatBeforeDeferredNetworkCleanupRuns() {
    val entered = CountDownLatch(1)
    val release = CountDownLatch(1)
    Fixture(respond = { request, normal ->
      if (request.path == "/api/voice/transcriptions") {
        entered.countDown()
        check(release.await(5, TimeUnit.SECONDS))
      }
      normal
    }).use { fixture ->
      val executor = Executors.newSingleThreadExecutor()
      val backend = fixture.backend()
      try {
        val pending = executor.submit<HandsFreeTurn> { backend.runTurn(wav(), session, null) }
        assertTrue(entered.await(5, TimeUnit.SECONDS))
        // Intentionally do not run deferred cancel()/DELETE cleanup yet.
        backend.requestCancellation()
        release.countDown()
        val failed = assertThrows(java.util.concurrent.ExecutionException::class.java) { pending.get(5, TimeUnit.SECONDS) }
        assertTrue(failed.cause is java.util.concurrent.CancellationException)
        assertEquals(listOf("/api/voice/transcriptions"), fixture.requests.map { it.path })
      } finally { release.countDown(); backend.cancel(); executor.shutdownNow() }
    }
  }

  @Test fun multipartChatAndPcmKeepOneExplicitVoiceDestination() {
    Fixture().use { fixture ->
      val stages = mutableListOf<String>()
      val backend = fixture.backend(onStage = { stage, _ -> stages.add(stage) })
      val result = backend.runTurn(wav(), session, conversation)
      assertEquals(conversation, result.conversationId)
      assertTrue(result.playedAudio)
      assertArrayEquals(byteArrayOf(1, 2, 3, 4), lastSink.bytes.toByteArray())
      assertTrue(result.continueListening)
      assertEquals(listOf("transcription_started", "stt", "transcription_final", "transcribed", "chat", "tts_first_audio", "tts_fetch", "tts_total", "tts_playback"), stages)
      assertEquals(listOf("/api/voice/transcriptions", "/api/chat/messages", "/api/voice/speech"), fixture.requests.map { it.path })
      val transcription = fixture.requests[0]
      assertTrue(transcription.contentType.startsWith("multipart/form-data; boundary=aegis-"))
      val body = transcription.text()
      assertTrue(body.contains("name=\"clientDurationMilliseconds\"\r\n\r\n100\r\n"))
      assertTrue(body.contains("name=\"audio\"; filename=\"command.wav\"\r\nContent-Type: audio/wav\r\n\r\nRIFF"))
      assertTrue(body.endsWith("--\r\n"))
      val chat = JSONObject(fixture.requests[1].text())
      assertTrue(fixture.requests.all{it.turnCorrelation==chat.getString("turnId")})
      assertEquals("hands_free", chat.getString("origin"))
      assertEquals(session, chat.getString("voiceSessionId"))
      assertEquals(conversation, chat.getString("conversationId"))
      assertEquals("o que tem hoje?", chat.getString("content"))
      val speech = JSONObject(fixture.requests[2].text())
      assertEquals(chat.getString("turnId"), speech.getString("turnId"))
      assertEquals(message, speech.getString("assistantMessageId"))
      assertTrue(speech.getString("speechRequestId").isNotBlank())
      assertTrue(fixture.requests.all { it.authorization == "AegisNode synthetic-credential" })
    }
  }

  @Test fun emptyAndWakeOnlyTranscriptsNeverCreateChatOrRequestTts() {
    for (text in listOf("", "  ", "Aegis.", "AÉGIS,", "aéjis!", "égis")) {
      Fixture(transcript = text).use { fixture ->
        val stages = mutableListOf<String>()
        val result = fixture.backend(onStage = { stage, _ -> stages.add(stage) }).runTurn(wav(), session, null)
        assertNull(result.conversationId)
        assertFalse(result.playedAudio)
        assertEquals(0,lastSink.bytes.size())
        assertFalse(result.continueListening)
        assertEquals(listOf("/api/voice/transcriptions"), fixture.requests.map { it.path })
        assertEquals(listOf("transcription_started", "stt", "transcription_final", "empty"), stages)
      }
    }
  }

  @Test fun leadingInvocationDoesNotRemoveNamesInsideTheCommandOrPrefixOfWord() {
    assertEquals("responda Aegis agora", NodeHandsFreeBackend.stripWakeWord("Aegis, responda Aegis agora"))
    assertEquals("Aegisteste", NodeHandsFreeBackend.stripWakeWord("Aegisteste"))
    assertEquals("Fale com Aegis", NodeHandsFreeBackend.stripWakeWord("Fale com Aegis"))
    assertEquals("olá", NodeHandsFreeBackend.stripWakeWord(" Aégis—olá"))
  }

  @Test fun absentOrInvalidContinuationClosesAfterTheExistingVoice() {
    for (decision in listOf("close", "invalid", "", null)) Fixture(decision = decision).use { fixture ->
      val result = fixture.backend().runTurn(wav(), session, null)
      assertFalse(result.continueListening)
      assertTrue(result.playedAudio)
    }
  }

  @Test fun invalidWavAndIdentifiersFailBeforeSendingAnything() {
    Fixture().use { fixture ->
      for (audio in listOf(ByteArray(44), ByteArray(100), wav().copyOf(45), wav().also { it[24] = 0 }))
        assertThrows(IllegalArgumentException::class.java) { fixture.backend().runTurn(audio, session, null) }
      assertThrows(IllegalArgumentException::class.java) { fixture.backend().runTurn(wav(), "1-1-1-1-1", null) }
      assertThrows(IllegalArgumentException::class.java) { fixture.backend().runTurn(wav(), session, "not-a-conversation") }
      assertTrue(fixture.requests.isEmpty())
    }
  }

  @Test fun staleTranscriptionAndWrongConversationNeverRequestSpeech() {
    for (failure in listOf("stt-id", "conversation", "message-conversation", "role")) {
      Fixture(respond = { request, normal ->
        if (failure == "stt-id" && request.path.endsWith("transcriptions"))
          Reply.json(JSONObject(String(normal.bytes)).put("transcriptionRequestId", UUID.randomUUID().toString()))
        else if (request.path == "/api/chat/messages" && failure != "stt-id") {
          val json = JSONObject(String(normal.bytes))
          when (failure) {
            "conversation" -> json.put("conversationId", UUID.randomUUID().toString())
            "message-conversation" -> json.getJSONObject("message").put("conversationId", UUID.randomUUID().toString())
            "role" -> json.getJSONObject("message").put("role", "user")
          }
          Reply.json(json)
        } else normal
      }).use { fixture ->
        assertThrows(IllegalArgumentException::class.java) { fixture.backend().runTurn(wav(), session, conversation) }
        assertFalse(fixture.requests.any { it.method == "POST" && it.path == "/api/voice/speech" })
      }
    }
  }

  @Test fun ttsErrorsInvalidFormatsAndOversizedBodiesFailAndCancelTheTurn() {
    for (failure in listOf("http", "format", "empty", "odd", "large", "redirect")) {
      Fixture(respond = { request, normal ->
        if (request.path != "/api/voice/speech" || request.method != "POST") normal
        else when (failure) {
          "http" -> Reply(503)
          "format" -> normal.copy(headers = normal.headers + ("X-Aegis-Sample-Rate" to "16000"))
          "empty" -> normal.copy(bytes = byteArrayOf())
          "odd" -> normal.copy(bytes = byteArrayOf(1))
          "large" -> normal.copy(bytes = ByteArray(24000 * 2 * 180 + 2))
          else -> Reply(302, headers = mapOf("Location" to "/forbidden"))
        }
      }).use { fixture ->
        val failureResult = runCatching { fixture.backend().runTurn(wav(), session, conversation) }
        assertTrue(failureResult.isFailure)
        assertTrue(fixture.requests.any { it.method == "DELETE" && it.path.startsWith("/api/chat/turns/") })
        assertFalse(fixture.requests.any { it.path == "/forbidden" })
      }
    }
  }

  @Test fun sttAndChatFailuresNeverAdvanceToTheNextStage() {
    for (path in listOf("/api/voice/transcriptions", "/api/chat/messages")) Fixture(respond = { request, normal ->
      if (request.path == path) Reply(503) else normal
    }).use { fixture ->
      assertThrows(NodeNativeSession.HttpFailure::class.java) { fixture.backend().runTurn(wav(), session, null) }
      assertFalse(fixture.requests.any { it.method == "POST" && it.path == "/api/voice/speech" })
      if (path.endsWith("transcriptions")) assertEquals(1, fixture.requests.size)
    }
  }

  @Test fun transcriptionAndChatResponsesHaveIndependentByteLimits() {
    for (path in listOf("/api/voice/transcriptions", "/api/chat/messages")) Fixture(respond = { request, normal ->
      if (request.path == path) normal.copy(bytes = ByteArray(if (path.endsWith("transcriptions")) 65537 else 262145) { 32 }) else normal
    }).use { fixture ->
      assertThrows(IllegalArgumentException::class.java) { fixture.backend().runTurn(wav(), session, null) }
      assertFalse(fixture.requests.any { it.method == "POST" && it.path == "/api/voice/speech" })
    }
  }

  @Test fun missingOrChangedIdentityPreventsSendingAndCannotRepinContinuation() {
    Fixture().use { fixture ->
      val identity = AtomicReference<NodeNativeSession.Session?>(null)
      val backend = NodeHandsFreeBackend({ identity.get() })
      assertThrows(NodeNativeSession.IdentityUnavailable::class.java) { backend.runTurn(wav(), session, null) }
      assertTrue(fixture.requests.isEmpty())
      identity.set(fixture.identity)
      backend.runTurn(wav(), session, conversation)
      val count = fixture.requests.size
      identity.set(fixture.identity.copy(credential = "changed-credential"))
      assertThrows(NodeNativeSession.IdentityUnavailable::class.java) { backend.runTurn(wav(), session, conversation) }
      assertEquals(count, fixture.requests.size)
    }
  }

  @Test fun backendInstanceCannotMoveToAnotherSessionOrConversation() {
    Fixture().use { fixture ->
      val backend = fixture.backend()
      backend.runTurn(wav(), session, null)
      val count = fixture.requests.size
      assertThrows(IllegalArgumentException::class.java) { backend.runTurn(wav(), UUID.randomUUID().toString(), conversation) }
      assertThrows(IllegalArgumentException::class.java) { backend.runTurn(wav(), session, UUID.randomUUID().toString()) }
      assertThrows(IllegalArgumentException::class.java) { backend.runTurn(wav(), session, null) }
      assertEquals(count, fixture.requests.size)
      backend.runTurn(wav(), session, conversation)
      assertEquals(count + 3, fixture.requests.size)
    }
  }

  @Test fun largeVoiceChecksVaultAtRequestBoundariesRatherThanEveryAudioBlock() {
    Fixture(respond = { request, normal ->
      if (request.method == "POST" && request.path == "/api/voice/speech") normal.copy(bytes = ByteArray(512000)) else normal
    }).use { fixture ->
      val reads = AtomicInteger()
      val backend = NodeHandsFreeBackend({ reads.incrementAndGet(); fixture.identity })
      assertTrue(backend.runTurn(wav(), session, null).playedAudio)
      assertEquals(512000, lastSink.bytes.size())
      assertTrue("Vault reads must be bounded by requests, not audio chunks", reads.get() <= 20)
    }
  }

  @Test fun authorityRevokedDuringVoiceDownloadDiscardsReturnedAudio() {
    val authority = AtomicReference<NodeNativeSession.Session?>()
    Fixture(respond = { request, normal ->
      if (request.method == "POST" && request.path == "/api/voice/speech") authority.set(null)
      normal
    }).use { fixture ->
      authority.set(fixture.identity)
      assertThrows(NodeNativeSession.IdentityUnavailable::class.java) {
        NodeHandsFreeBackend({ authority.get() }).runTurn(wav(), session, null)
      }
      assertEquals(0,lastSink.bytes.size())
      assertTrue(fixture.requests.any { it.method == "DELETE" && it.path.startsWith("/api/chat/turns/") })
    }
  }

  @Test fun cancellationDuringChatDiscardsLateResultsAndSendsBoundTurnCancellation() {
    val entered = CountDownLatch(1)
    val release = CountDownLatch(1)
    Fixture(respond = { request, normal ->
      if (request.method == "POST" && request.path == "/api/chat/messages") {
        entered.countDown()
        check(release.await(5, TimeUnit.SECONDS))
      }
      normal
    }).use { fixture ->
      val executor = Executors.newSingleThreadExecutor()
      try {
        val backend = fixture.backend()
        val future = executor.submit<HandsFreeTurn> { backend.runTurn(wav(), session, null) }
        assertTrue(entered.await(5, TimeUnit.SECONDS))
        assertThrows(IllegalStateException::class.java) { backend.runTurn(wav(), session, null) }
        backend.cancel()
        release.countDown()
        assertThrows(java.util.concurrent.ExecutionException::class.java) { future.get(5, TimeUnit.SECONDS) }
        assertTrue(fixture.requests.any { it.method == "DELETE" && it.path.startsWith("/api/chat/turns/") })
        assertFalse(fixture.requests.any { it.method == "POST" && it.path == "/api/voice/speech" })
        val count = fixture.requests.size
        assertThrows(java.util.concurrent.CancellationException::class.java) { backend.runTurn(wav(), session, null) }
        assertEquals(count, fixture.requests.size)
      } finally { release.countDown(); executor.shutdownNow() }
    }
  }

  @Test fun slowOddFragmentsReachThePlayerBeforeHttpEofWithBoundedWrites() {
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=true)
    val releaseRemainder=CountDownLatch(1)
    val firstDelivered=CountDownLatch(1)
    val expected=ByteArray(50000){(it%251).toByte()}
    val stages=CopyOnWriteArrayList<String>()
    val durations=java.util.concurrent.ConcurrentHashMap<String,Long>()
    Fixture(respond={request,normal->
      if(request.method!="POST" || request.path!="/api/voice/speech")normal
      else normal.copy(bytes=expected,stream={output->
        output.write(expected,0,3);output.flush()
        check(releaseRemainder.await(5,TimeUnit.SECONDS))
        var offset=3
        for(size in listOf(1,5,3,101,7)) {
          output.write(expected,offset,size);output.flush();offset+=size;Thread.sleep(10)
        }
        output.write(expected,offset,expected.size-offset);output.flush()
      })
    }).use {fixture->
      val backend=fixture.backend(onStage={stage,duration->stages.add(stage);durations[stage]=duration;if(stage=="tts_first_audio")firstDelivered.countDown()})
      val sink=HandsFreeStreamingPcmSink({device})
      val executor=Executors.newSingleThreadExecutor()
      try {
        val result=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,sink)}
        assertTrue(firstDelivered.await(5,TimeUnit.SECONDS))
        assertFalse(result.isDone)
        assertEquals(2,device.recorded.size())
        assertEquals(1,device.playedFrames()) // Simulated playback already advanced before the response can finish.
        releaseRemainder.countDown()
        assertTrue(result.get(5,TimeUnit.SECONDS).playedAudio)
        assertArrayEquals(expected,device.recorded.toByteArray())
        assertTrue(device.maxWrite<=8192)
        assertTrue(stages.indexOf("tts_first_audio")<stages.indexOf("tts_fetch"))
        assertTrue(stages.containsAll(listOf("tts_total","tts_playback")))
        assertTrue(durations.getValue("tts_first_audio")<durations.getValue("tts_total"))
      } finally {releaseRemainder.countDown();backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun turnTraceCorrelatesSttBeforeChatAndDistinguishesBytesSilenceAndUsefulDelivery() {
    val silentPrefix=CountDownLatch(1);val releaseUseful=CountDownLatch(1)
    val trace=HandsFreeTurnLatency()
    val pcm=byteArrayOf(0,0,1,0,-63,-1,63,0,-64,-1)
    Fixture(respond={request,normal->
      if(request.method=="POST" && request.path=="/api/voice/speech")normal.copy(bytes=pcm,stream={output->
        output.write(pcm,0,9);output.flush();silentPrefix.countDown()
        check(releaseUseful.await(5,TimeUnit.SECONDS))
        output.write(pcm,9,1);output.flush()
      })else normal
    }).use { fixture->
      val backend=fixture.backend()
      val recorded=RecordingSink()
      val delivered=CountDownLatch(1)
      val sink=object:HandsFreePcmSink by recorded {
        override fun write(bytes:ByteArray,offset:Int,count:Int){recorded.write(bytes,offset,count);delivered.countDown()}
      }
      val executor=Executors.newSingleThreadExecutor()
      try {
        val result=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,sink,trace)}
        assertTrue(silentPrefix.await(5,TimeUnit.SECONDS));assertTrue(delivered.await(5,TimeUnit.SECONDS))
        var points=trace.report("running").getJSONObject("milestonesFromEndpointMs")
        assertTrue(points.has("tts_first_byte"));assertTrue(points.has("tts_first_pcm_available"))
        assertFalse(points.has("tts_first_useful_pcm_available"));assertFalse(points.has("tts_first_useful_pcm_delivered"))
        releaseUseful.countDown();assertTrue(result.get(5,TimeUnit.SECONDS).playedAudio)
        val report=trace.report("played");points=report.getJSONObject("milestonesFromEndpointMs")
        assertTrue(points.has("tts_first_useful_pcm_available"));assertTrue(points.has("tts_first_useful_pcm_delivered"))
        assertEquals(4,report.getLong("firstUsefulPcmFrame"))
        assertTrue(points.getLong("tts_first_byte")<=points.getLong("tts_first_useful_pcm_delivered"))
        assertTrue(points.has("stt_upload_started"));assertTrue(points.has("stt_upload_completed"));assertTrue(points.has("stt_response_received"))
        assertTrue(fixture.requests.all{it.turnCorrelation==trace.turnId})
        assertEquals(trace.turnId,JSONObject(fixture.requests[1].text()).getString("turnId"))
        assertTrue(fixture.requests[0].text().contains(report.getString("transcriptionRequestId")))
        assertEquals(JSONObject(fixture.requests[2].text()).getString("speechRequestId"),report.getString("speechRequestId"))
        assertArrayEquals(pcm,recorded.bytes.toByteArray())
      }finally{releaseUseful.countDown();backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun downloadedVoiceCannotReturnContinuationUntilTheSimulatedPlaybackHeadFinishes() {
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false)
    Fixture().use {fixture->
      val backend=fixture.backend()
      val sink=HandsFreeStreamingPcmSink({device})
      val executor=Executors.newSingleThreadExecutor()
      try {
        val result=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,sink)}
        assertTrue(device.markerArmed.await(5,TimeUnit.SECONDS))
        assertFalse(result.isDone)
        assertEquals(0,device.playedFrames())
        device.advance(2)
        val finished=result.get(5,TimeUnit.SECONDS)
        assertTrue(finished.playedAudio);assertTrue(finished.continueListening)
      }finally{backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun prematureNetworkEofAbortsAlreadyQueuedSamplesAndNeverCompletesTheTurn() {
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false)
    Fixture(respond={request,normal->
      if(request.method=="POST" && request.path=="/api/voice/speech")
        normal.copy(bytes=ByteArray(100),stream={output->output.write(byteArrayOf(1,2,3,4));output.flush()})
      else normal
    }).use {fixture->
      val result=runCatching{fixture.backend().execute(wav(),session,null,HandsFreeStreamingPcmSink({device}))}
      assertTrue(result.isFailure)
      assertEquals(4,device.recorded.size())
      assertEquals(0,device.queuedFrames)
      assertEquals(1L,device.markerArmed.count)
      assertTrue(device.closed)
      assertTrue(fixture.requests.any{it.method=="DELETE" && it.path.startsWith("/api/chat/turns/")})
    }
  }

  @Test fun cancellingAStreamStopsDownloadAndQueuedAudioWithoutRunningRemoteCleanupFirst() {
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false)
    val release=CountDownLatch(1)
    Fixture(respond={request,normal->
      if(request.method=="POST" && request.path=="/api/voice/speech")normal.copy(bytes=ByteArray(100),stream={output->
        output.write(byteArrayOf(1,2,3,4));output.flush()
        check(release.await(5,TimeUnit.SECONDS))
        output.write(ByteArray(96));output.flush()
      })else normal
    }).use {fixture->
      val backend=fixture.backend()
      val executor=Executors.newSingleThreadExecutor()
      try {
        val result=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,HandsFreeStreamingPcmSink({device}))}
        assertTrue(device.firstWrite.await(5,TimeUnit.SECONDS))
        backend.requestCancellation()
        assertEquals(0,device.queuedFrames)
        // Immediate request invalidation and socket close do not wait behind remote DELETE cleanup.
        assertThrows(ExecutionException::class.java){result.get(5,TimeUnit.SECONDS)}
        assertEquals(4,device.recorded.size());assertTrue(device.closed)
      }finally{release.countDown();backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun playerFailureAfterHttpEofCancelsTheTurnInsteadOfReturningContinuation() {
    Fixture().use {fixture->
      val recorded=RecordingSink()
      val failedOutput=object:HandsFreePcmSink by recorded {
        override fun finish(){error("simulated_playback_failure")}
      }
      val stages=mutableListOf<String>()
      val result=runCatching{fixture.backend(onStage={stage,_->stages.add(stage)}).execute(wav(),session,null,failedOutput)}
      assertTrue(result.isFailure)
      assertArrayEquals(byteArrayOf(1,2,3,4),recorded.bytes.toByteArray())
      assertTrue(recorded.aborted);assertTrue(recorded.closed);assertFalse(recorded.finished)
      assertTrue(stages.contains("tts_fetch"));assertTrue(stages.contains("failed"))
      assertEquals(2,fixture.requests.count{it.method=="DELETE"})
    }
  }

  @Test fun ttsDeadlineAbortsAPlayerWriteBlockedByBackpressure() {
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false,capacityFrames=2)
    Fixture(respond={request,normal->
      if(request.method=="POST" && request.path=="/api/voice/speech")normal.copy(bytes=ByteArray(50000))else normal
    }).use {fixture->
      val backend=fixture.backend(ttsDeadlineMilliseconds=1000)
      val executor=Executors.newSingleThreadExecutor()
      try {
        val result=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,HandsFreeStreamingPcmSink({device}))}
        assertTrue(device.backpressured.await(5,TimeUnit.SECONDS))
        assertFalse(result.isDone);assertEquals(2,device.queuedFrames)
        val failed=assertThrows(ExecutionException::class.java){result.get(5,TimeUnit.SECONDS)}
        assertTrue(failed.cause is java.util.concurrent.CancellationException)
        assertEquals(0,device.queuedFrames);assertTrue(device.closed)
        assertEquals(1L,device.markerArmed.count)
      }finally{backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun ttsDeadlineAlsoAbortsFinalPlaybackDrainAfterHttpEof() {
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false)
    Fixture().use {fixture->
      val backend=fixture.backend(ttsDeadlineMilliseconds=1000)
      val executor=Executors.newSingleThreadExecutor()
      try {
        val result=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,HandsFreeStreamingPcmSink({device}))}
        assertTrue(device.markerArmed.await(5,TimeUnit.SECONDS))
        assertFalse(result.isDone);assertEquals(2,device.queuedFrames)
        val failed=assertThrows(ExecutionException::class.java){result.get(5,TimeUnit.SECONDS)}
        assertTrue(failed.cause is java.util.concurrent.CancellationException)
        assertEquals(0,device.queuedFrames);assertTrue(device.closed)
      }finally{backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun realtimeFailureFallsBackOnceUsingCapturedWavBeforeExactlyOneChatTurn() {
    Fixture().use {fixture->
      val backend=fixture.backend();val trace=HandsFreeTurnLatency()
      val realtime=backend.beginCapture(trace)
      realtime.append(ShortArray(40000),40000);realtime.commit()
      val recorded=RecordingSink()
      val result=backend.execute(wav(),session,null,recorded,trace)
      assertTrue(result.playedAudio)
      assertEquals(1,fixture.requests.count{it.path=="/api/voice/transcriptions"})
      assertEquals(1,fixture.requests.count{it.path=="/api/chat/messages"})
      assertEquals(1,fixture.requests.count{it.path=="/api/voice/speech"})
      assertTrue(trace.report("played").getJSONObject("milestonesFromEndpointMs").has("stt_batch_fallback"))
    }
  }

  @Test fun finalizedSegmentsPlayBeforeTextEndsInOneContinuousNativeStream() {
    val firstPlayed=CountDownLatch(1);var textEnded=false
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=true)
    var devices=0
    val player=HandsFreePlayback { _ -> devices++;device }
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream") {
        val turn=JSONObject(request.text()).getString("turnId")
        fun segment(sequence:Int)=JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",sequence).put("content","Frase $sequence.").toString()+"\n"
        val first=segment(0);val remaining=segment(1)+JSONObject().put("type","done").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("voiceContinuation","continue").toString()+"\n"
        Reply(bytes=(first+remaining).toByteArray(),stream={out->
          out.write(first.toByteArray());out.flush();check(firstPlayed.await(5,TimeUnit.SECONDS));textEnded=true
          out.write(remaining.toByteArray());out.flush()
        })
      } else if(request.path=="/api/voice/speech/segments") Reply(bytes=byteArrayOf(1,2,3,4),headers=mapOf(
        "X-Aegis-Audio-Format" to "pcm_s16le","X-Aegis-Sample-Rate" to "24000","X-Aegis-Channels" to "1"))
      else normal
    }).use {fixture->
      val backend=fixture.backend()
      val native=player.openStream{true}
      val sink=object:HandsFreePcmSink by native {
        override fun write(bytes:ByteArray,offset:Int,count:Int) {
          if(firstPlayed.count>0)assertFalse(textEnded)
          native.write(bytes,offset,count);firstPlayed.countDown()
        }
      }
      val result=backend.execute(wav(),session,null,sink,HandsFreeTurnLatency(),incremental=true)
      assertTrue(result.continueListening);assertTrue(textEnded);assertEquals(1,devices)
      assertArrayEquals(byteArrayOf(1,2,3,4,1,2,3,4),device.recorded.toByteArray())
      val requests=fixture.requests.filter{it.path=="/api/voice/speech/segments"}.map{JSONObject(it.text())}
      assertEquals(listOf(0,1),requests.map{it.getInt("sequence")})
      assertEquals(2,requests.map{it.getString("speechRequestId")}.distinct().size)
      assertTrue(requests.all{!it.has("text") && !it.has("content")})
    }
  }

  @Test fun segmentPcmWakesWaitingPlayerBeforeHttpEof() {
    val playbackThread = Thread.currentThread()
    val firstPlayed = CountDownLatch(1)
    val device = NodeHandsFreePcmStreamTest.Device(autoPlay = true)
    val pcm = byteArrayOf(1, 2, 3, 4)
    Fixture(respond = { request, normal ->
      when (request.path) {
        "/api/chat/messages/stream" -> segmentedReply(request)
        "/api/voice/speech/segments" -> segmentPcmReply().copy(bytes = pcm, stream = { output ->
          // Send PCM only after the playback thread has blocked on the empty pipe.
          val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5)
          while (playbackThread.state != Thread.State.TIMED_WAITING ||
            playbackThread.stackTrace.none { it.className == "java.io.PipedInputStream" }) {
            check(System.nanoTime() < deadline) { "Player did not wait for segment PCM" }
            Thread.sleep(1)
          }
          output.write(pcm, 0, 2)
          output.flush()
          // Leave the response open. Without notification, the pipe waits one second
          // before noticing available bytes and this times out first.
          check(firstPlayed.await(500, TimeUnit.MILLISECONDS)) { "Segment PCM did not wake the player before HTTP EOF" }
          output.write(pcm, 2, 2)
        })
        else -> normal
      }
    }).use { fixture ->
      val native = HandsFreeStreamingPcmSink({ device })
      val sink = object : HandsFreePcmSink by native {
        override fun write(bytes: ByteArray, offset: Int, count: Int) {
          native.write(bytes, offset, count)
          if (device.playedFrames() > 0) firstPlayed.countDown()
        }
      }
      assertTrue(fixture.backend().execute(wav(), session, null, sink, trace = null, incremental = true).playedAudio)
      assertArrayEquals(pcm, device.recorded.toByteArray())
    }
  }

  @Test fun duplicateOrOutOfOrderSegmentsAbortTheRemainingAudioAndCannotContinue() {
    for(bad in listOf(0,2)) Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream") {
        val turn=JSONObject(request.text()).getString("turnId")
        val events=listOf(0,bad).map{sequence->JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",sequence).put("content","Frase.").toString()}
        Reply(bytes=(events.joinToString("\n")+"\n").toByteArray())
      } else if(request.path=="/api/voice/speech/segments") Reply(bytes=byteArrayOf(1,2),headers=mapOf(
        "X-Aegis-Audio-Format" to "pcm_s16le","X-Aegis-Sample-Rate" to "24000","X-Aegis-Channels" to "1"))
      else normal
    }).use{fixture->
      val sink=RecordingSink()
      assertThrows(Exception::class.java){fixture.backend().execute(wav(),session,null,sink,null,incremental=true)}
      assertTrue(sink.aborted);assertFalse(sink.finished)
      assertTrue(fixture.requests.count{it.path=="/api/voice/speech/segments"}<=1)
      assertTrue(fixture.requests.any{it.method=="DELETE" && it.path.startsWith("/api/chat/turns/")})
    }
  }

  @Test fun oneAheadSynthesisStartsDuringCurrentPlaybackButThirdWaitsAndCancellationAbortsBoth() {
    val secondStarted=CountDownLatch(1)
    val device=NodeHandsFreePcmStreamTest.Device(autoPlay=false,capacityFrames=2)
    Fixture(respond={request,normal->
      if(request.path=="/api/chat/messages/stream") {
        val turn=JSONObject(request.text()).getString("turnId")
        val segments=(0..2).joinToString("\n"){seq->JSONObject().put("type","final_segment").put("turnId",turn).put("conversationId",conversation)
          .put("assistantMessageId",message).put("segmentId",UUID.randomUUID().toString()).put("sequence",seq).put("content","Frase $seq.").toString()}
        val done=JSONObject().put("type","done").put("turnId",turn).put("conversationId",conversation).put("assistantMessageId",message).put("voiceContinuation","continue")
        Reply(bytes=(segments+"\n"+done.toString()+"\n").toByteArray())
      } else if(request.path=="/api/voice/speech/segments") {
        val seq=JSONObject(request.text()).getInt("sequence");if(seq==1)secondStarted.countDown()
        Reply(bytes=ByteArray(if(seq==0)100000 else 4){1},headers=mapOf(
          "X-Aegis-Audio-Format" to "pcm_s16le","X-Aegis-Sample-Rate" to "24000","X-Aegis-Channels" to "1"))
      }else normal
    }).use{fixture->
      val backend=fixture.backend();val executor=Executors.newSingleThreadExecutor()
      try {
        val running=executor.submit<HandsFreeTurn>{backend.execute(wav(),session,null,HandsFreeStreamingPcmSink({device}),null,incremental=true)}
        assertTrue(device.backpressured.await(5,TimeUnit.SECONDS));assertTrue(secondStarted.await(5,TimeUnit.SECONDS))
        assertFalse(running.isDone);assertEquals(0,device.playedFrames())
        assertEquals(2,fixture.requests.count{it.path=="/api/voice/speech/segments"})
        backend.requestCancellation()
        assertThrows(ExecutionException::class.java){running.get(5,TimeUnit.SECONDS)}
        assertEquals(0,device.queuedFrames);assertTrue(device.closed)
        assertEquals(2,fixture.requests.count{it.path=="/api/voice/speech/segments"})
      } finally {backend.cancel();executor.shutdownNow()}
    }
  }

  @Test fun manualAndHandsFreeResponsesDeliverTheIdenticalSavedPcmThroughTheSameNativePlayer() {
    Fixture().use{fixture->
      val devices=mutableListOf<NodeHandsFreePcmStreamTest.Device>()
      val player=HandsFreePlayback{_->NodeHandsFreePcmStreamTest.Device(autoPlay=true).also{devices.add(it)}}
      fixture.backend().execute(wav(),session,null,player.openStream{true})
      fixture.backend().speakExisting(UUID.randomUUID().toString(),message,UUID.randomUUID().toString(),player.openStream{true})
      assertEquals(2,devices.size)
      assertArrayEquals(devices[0].recorded.toByteArray(),devices[1].recorded.toByteArray())
      assertArrayEquals(byteArrayOf(1,2,3,4),devices[0].recorded.toByteArray())
      assertTrue(devices.all{it.closed})
      assertEquals(1,fixture.requests.count{it.path=="/api/chat/messages"})
    }
  }

  @Test fun batchTurnReportsItsRouteProviderHeaderAndFirstConnectionOfEachStage() {
    val trace = HandsFreeTurnLatency()
    Fixture(respond = { request, normal -> when (request.path) {
      "/api/voice/transcriptions" -> normal.copy(headers = normal.headers + ("X-Aegis-Stt-Route" to "fallback"))
      "/api/chat/messages/stream" -> segmentedReply(request)
      "/api/voice/speech/segments" -> segmentPcmReply()
      else -> normal
    } }).use { fixture ->
      fixture.backend().execute(wav(), session, null, RecordingSink(), trace, incremental = true)
      val report = trace.report("played", true)
      assertEquals("batch_direct", report.getString("sttRoute"))
      assertEquals("other", report.getString("sttRouteReason"))
      assertEquals("fallback", report.getString("sttProviderRoute"))
      for (stage in listOf("stt", "chat", "tts")) {
        assertFalse(report.getBoolean("${stage}ConnectionReused"))
        assertEquals("http/1.1", report.getString("${stage}Protocol"))
      }
    }
  }

  @Test fun playedSingleSegmentTurnReadsTheSessionVaultThisManyTimesBeforeFirstUsefulPcm() {
    val reads = AtomicInteger(0)
    val readsAtFirstPcm = AtomicInteger(-1)
    // Samples of 256 are above the useful-frame threshold, so the first chunk is the first useful delivery.
    val speech = Reply(bytes = ByteArray(2000) { if (it % 2 == 0) 0 else 1 }, headers = mapOf(
      "X-Aegis-Audio-Format" to "pcm_s16le", "X-Aegis-Sample-Rate" to "24000", "X-Aegis-Channels" to "1"))
    Fixture(respond = { request, normal -> when (request.path) {
      "/api/chat/messages/stream" -> segmentedReply(request)
      "/api/voice/speech/segments" -> speech
      else -> normal
    } }).use { fixture ->
      val sink = object : HandsFreePcmSink {
        override fun write(data: ByteArray, offset: Int, count: Int) { readsAtFirstPcm.compareAndSet(-1, reads.get()) }
        override fun finish() = Unit
        override fun abort() = Unit
        override fun close() = Unit
      }
      val turn = NodeHandsFreeBackend({ reads.incrementAndGet(); fixture.identity })
        .execute(wav(), session, null, sink, null, incremental = true)
      assertTrue(turn.playedAudio)
      println("VAULT_READS_BEFORE_FIRST_USEFUL_PCM=${readsAtFirstPcm.get()} TOTAL_READS_IN_TURN=${reads.get()}")
      assertTrue(readsAtFirstPcm.get() > 0)
    }
  }

  private data class Request(val method: String, val path: String, val bytes: ByteArray, val contentType: String, val authorization: String,val turnCorrelation:String,val latencyDetail:String="") {
    fun text() = String(bytes, Charsets.UTF_8)
  }
  private data class Reply(val status: Int = 200, val bytes: ByteArray = byteArrayOf(), val headers: Map<String, String> = emptyMap(),
                           val stream: ((OutputStream) -> Unit)? = null) {
    companion object { fun json(value: JSONObject) = Reply(bytes = value.toString().toByteArray(Charsets.UTF_8), headers = mapOf("Content-Type" to "application/json")) }
  }
  private inner class Fixture(
    val transcript: String = "Aegis, o que tem hoje?",
    val decision: String? = "continue",
    val respond: (Request, Reply) -> Reply = { _, response -> response }
  ) : AutoCloseable {
    val requests = CopyOnWriteArrayList<Request>()
    private val executor = Executors.newCachedThreadPool()
    private val server = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
    private val serverErrors = CopyOnWriteArrayList<Throwable>()
    @Volatile private var running = true
    private val acceptor = Thread({
      while (running) {
        try { val socket = server.accept(); executor.execute { serve(socket) } }
        catch (error: IOException) { if (running) serverErrors.add(error) }
      }
    }, "aegis-loopback-test").apply { isDaemon = true; start() }
    val identity = NodeNativeSession.Session("http://127.0.0.1:${server.localPort}", "synthetic-node", "synthetic-credential")
    private fun serve(socket: Socket) {
      socket.use {
        try {
          socket.soTimeout = 5000
          val input = BufferedInputStream(socket.getInputStream())
          // OkHttp may cancel a just-connected prefetched exchange before sending
          // any request byte. Partial headers still fail the strict parser below.
          input.mark(1)
          if(input.read()<0)return
          input.reset()
          fun line(): String {
            val bytes = ByteArrayOutputStream()
            while (true) {
              val next = input.read()
              check(next >= 0) { "Unexpected end of HTTP header" }
              if (next == 10) return String(bytes.toByteArray(), Charsets.US_ASCII).trimEnd('\r')
              check(bytes.size() < 8192)
              bytes.write(next)
            }
          }
          val start = line().split(' ')
          check(start.size == 3)
          val headers = mutableMapOf<String, String>()
          while (true) {
            val header = line(); if (header.isEmpty()) break
            check(headers.size < 64)
            val parts = header.split(':', limit = 2); check(parts.size == 2)
            headers[parts[0].lowercase(java.util.Locale.ROOT)] = parts[1].trim()
          }
          val length = headers["content-length"]?.toInt() ?: 0
          check(length in 0..3000000)
          val body = ByteArray(length)
          var offset = 0
          while (offset < length) { val count = input.read(body, offset, length - offset); check(count > 0); offset += count }
          val request = Request(start[0], start[1], body, headers["content-type"] ?: "", headers["authorization"] ?: "",headers["x-aegis-turn-id"]?:"",headers["x-aegis-latency-detail"]?:"")
          requests.add(request)
          val reply = respond(request, normal(request))
          val responseHeaders = buildString {
            append("HTTP/1.1 ${reply.status} Test\r\nContent-Length: ${reply.bytes.size}\r\nConnection: close\r\n")
            reply.headers.forEach { (key, value) -> append("$key: $value\r\n") }
            append("\r\n")
          }
          socket.getOutputStream().use { output ->
            output.write(responseHeaders.toByteArray(Charsets.US_ASCII)); output.flush()
            if (reply.stream != null) reply.stream.invoke(output) else output.write(reply.bytes)
            output.flush()
          }
        } catch (_: IOException) { /* Cancellation and size limits intentionally disconnect the client. */ }
        catch (error: Throwable) {
          serverErrors.add(error)
          try { socket.getOutputStream().write("HTTP/1.1 500 Error\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII)) } catch (_: IOException) { }
        }
      }
    }
    fun backend(ttsDeadlineMilliseconds:Long=300000,onChanged:(NodeNativeSession.Session,String)->Unit=NodeConversationChanges::changed,onStage: (String, Long) -> Unit = { _, _ -> },
                onVoiceSearchProgress:(NodeNativeSession.Session,JSONObject)->Unit={ _,_-> },
                onResearchDelegated:(NodeNativeSession.Session,String,String,String)->Unit={ _,_,_,_-> },
                preview:Boolean=false) =
      NodeHandsFreeBackend({ identity }, onStage,ttsDeadlineMilliseconds,onChanged,onVoiceSearchProgress,onResearchDelegated,preview)
    private fun normal(request: Request): Reply {
      if (request.method == "DELETE") return Reply.json(JSONObject())
      return when (request.path) {
        "/api/voice/transcriptions" -> Reply.json(JSONObject().put("text", transcript).put("transcriptionRequestId",
          Regex("name=\"transcriptionRequestId\"\\r\\n\\r\\n([^\\r\\n]+)").find(request.text())!!.groupValues[1]))
        "/api/chat/messages" -> Reply.json(JSONObject().put("conversationId", conversation).put("message",
          JSONObject().put("id", message).put("conversationId", conversation).put("role", "assistant")).apply {
            decision?.let { put("voiceContinuation", it) }
          })
        "/api/voice/speech" -> Reply(bytes = byteArrayOf(1, 2, 3, 4), headers = mapOf(
          "X-Aegis-Audio-Format" to "pcm_s16le", "X-Aegis-Sample-Rate" to "24000", "X-Aegis-Channels" to "1"))
        else -> Reply(404)
      }
    }
    override fun close() {
      running = false; server.close(); acceptor.join(1000); executor.shutdownNow()
      assertTrue("Loopback fixture failed: $serverErrors", serverErrors.isEmpty())
    }
  }
}
