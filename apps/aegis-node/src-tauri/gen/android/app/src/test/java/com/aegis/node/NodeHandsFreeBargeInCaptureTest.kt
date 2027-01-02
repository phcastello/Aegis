package com.aegis.node

import org.junit.Assert.*
import org.junit.Test
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.abs
import com.aegis.node.HandsFreeBargeInEvidence.AMBIGUOUS
import com.aegis.node.HandsFreeBargeInEvidence.INDEPENDENT
import com.aegis.node.HandsFreeBargeInEvidence.UNAVAILABLE

class NodeHandsFreeBargeInCaptureTest {
    private fun frame(amplitude:Int)=ShortArray(320){if(it%2==0)amplitude.toShort() else (-amplitude).toShort()}
    private fun flatten(frames:List<ShortArray>):ShortArray {
        val result=ShortArray(frames.sumOf{it.size});var offset=0
        frames.forEach{it.copyInto(result,offset);offset+=it.size};return result
    }
    private class Classifier(
        private val voiced: (ShortArray) -> Boolean = { pcm -> pcm.any { abs(it.toInt()) >= 100 } }
    ):HandsFreeBargeInClassifier {
        val closes=AtomicInteger();val resets=AtomicInteger()
        override fun isSpeech(frame:ShortArray)=voiced(frame)
        override fun reset(){resets.incrementAndGet()}
        override fun close(){closes.incrementAndGet()}
    }
    private class Input(val pcm:ShortArray,val clock:AtomicLong,val chunk:Int=320):HandsFreeBargeInInput {
        val proceed=CountDownLatch(1);val exhausted=CountDownLatch(1)
        val stopped=CountDownLatch(1);val releasing=CountDownLatch(1)
        var releaseGate:CountDownLatch?=null
        var stopGate:CountDownLatch?=null
        var startGate:CountDownLatch?=null
        var silenced=false
        var takeSample:(Int,Short)->Short={_,sample->sample}
        var preprocess:(ShortArray)->Unit={}
        val starts=AtomicInteger();val stops=AtomicInteger();val closes=AtomicInteger()
        @Volatile var offset=0
        override fun start(){starts.incrementAndGet();startGate?.await()}
        override fun read(samples:ShortArray,offset:Int,count:Int):Int {
            proceed.await()
            if(stopped.count==0L)return -1
            if(this.offset>=pcm.size){exhausted.countDown();stopped.await();return -1}
            val n=minOf(count,chunk,pcm.size-this.offset)
            for(i in 0 until n) {
                val index=this.offset+i
                samples[offset+i]=takeSample(index,pcm[index])
            }
            this.offset+=n
            clock.set(this.offset*1000L/16000);return n
        }
        override fun preprocessFrame(frame: ShortArray) = preprocess(frame)
        override fun silenced()=silenced
        override fun stop(){stops.incrementAndGet();stopGate?.await();stopped.countDown();proceed.countDown()}
        override fun close(){releasing.countDown();releaseGate?.await();closes.incrementAndGet()}
    }
    private fun capture(input:Input,classifier:Classifier=Classifier(),head:()->Long?={24000L+input.offset*3L/2},
        current:()->Boolean={true},inspect:(ShortArray,Int,Long)->HandsFreeBargeInEvidence={_,_,_->INDEPENDENT},
        volume:()->Int={8},resetEvidence:()->Unit={},speech:()->Boolean={true},
        result: (String, Int, Int) -> Unit = { _, _, _ -> },
        onAvailabilityChanged: () -> Unit = {}, voicePathReady: () -> Boolean = { false },
        onCaptureSummary: (HandsFreeBargeInCaptureSummary) -> Unit = {}, beforePlayback:Boolean=false,
        sustainedSpeechFloor:Double?=null, outputHeld:()->Boolean={false}, speechVeto:()->Boolean={false},
        wordCheck:HandsFreeWordCheck?=null, longHost:HandsFreeLongSpeechHost?=null) =
        HandsFreeBargeInCapture(input,inspect,head,volume,resetEvidence,current,speech,{classifier},{input.clock.get()},
            result,onAvailabilityChanged,voicePathReady,onCaptureSummary=onCaptureSummary,beforePlayback=beforePlayback,
            sustainedSpeechFloor=sustainedSpeechFloor,outputHeld=outputHeld,speechVeto=speechVeto,wordCheck=wordCheck,longHost=longHost)
    private fun pcm(wav:ByteArray):ShortArray {
        val b=ByteBuffer.wrap(wav).order(ByteOrder.LITTLE_ENDIAN);b.position(44)
        return ShortArray((wav.size-44)/2){b.short}
    }
    private fun await(latch:CountDownLatch){assertTrue(latch.await(2,TimeUnit.SECONDS))}

    @Test(timeout=20000) fun otherPeoplesTalkAfterHisAcceptedPartNeverReachesTheCommandAudio() {
        // A quiet second, he speaks for 18 s, then other people do. Each is told apart by the level of the invented signal.
        val input=Input(flatten(List(50){frame(20)}+List(900){frame(2200)}+List(1700){frame(1500)}),AtomicLong())
        val answers=AtomicInteger()
        input.takeSample={index,sample->
            // The clock is the sample count: give each answer (two looks, two checks) the time it has on the phone.
            val due=when(index){7*16000->1;12*16000->2;19*16000->3;41*16000->4;else->0}
            if(due>0){while(answers.get()<due)Thread.sleep(2);Thread.sleep(100)}
            sample
        }
        val spoken=CountDownLatch(1)
        val capture=capture(input,beforePlayback=true,speech={spoken.countDown();true},longHost=object:HandsFreeLongSpeechHost {
            override fun transcribe(wav:ByteArray):String {
                val his=pcm(wav).count{abs(it.toInt())==2200};val total=(wav.size-44)/2
                if(total<240000&&answers.get()<2)answers.incrementAndGet()
                return if(his>total/2)"quero saber o tempo" else "ela falou que chega amanhã"
            }
            override fun judge(tail:String,before:String)=HandsFreeLongSpeech.Check(
                if(before.isEmpty())HandsFreeLongSpeech.Verdict.FOR_HER else HandsFreeLongSpeech.Verdict.NOT_FOR_HER,
                HandsFreeLongSpeech.wordsOf(tail),before.isNotEmpty()).also{answers.incrementAndGet()}
            override fun warn(){}
        })
        try {
            assertTrue(capture.start());input.proceed.countDown();await(spoken)
            val samples=pcm(checkNotNull(capture.awaitCommand()).wav)
            assertEquals(0,samples.count{abs(it.toInt())==1500})
            assertTrue("${samples.size}",samples.size in 15*16000..18*16000)
        } finally {capture.close()}
    }

    @Test(timeout=5000) fun classroomInterruptionEndsWithTheCloserSpeakerDespiteOngoingRoomSpeech() {
        val room=frame(500)
        val speaker=frame(2200)
        val input=Input(flatten(List(35){room}+List(22){speaker}+List(60){room}),AtomicLong())
        val spoken=CountDownLatch(1)
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,
            speech={spoken.countDown();true})
        try {
            assertTrue(capture.start())
            input.proceed.countDown()
            await(spoken)
            val command=checkNotNull(capture.awaitCommand())
            val samples=pcm(command.wav)
            assertEquals(22*320,samples.count{abs(it.toInt())==2200})
            assertEquals(6*320,samples.takeLastWhile{abs(it.toInt())==500}.size)
            assertEquals((35+22+40)*320,input.offset)
        } finally {
            capture.close()
        }
    }

    private class ScriptedCheck(val starts:List<HandsFreeCheckStart>,val polls:(Int)->HandsFreeWordGate.Step,
        val settleStep:HandsFreeWordGate.Step=HandsFreeWordGate.Step(HandsFreeWordGate.Action.CLOSE,"no_word"),
        val settlePolls:Int=1):HandsFreeWordCheck {
        val begins=AtomicInteger();val fed=AtomicInteger();val pollCount=AtomicInteger();val settles=AtomicInteger();val closes=AtomicInteger()
        @Volatile var pollsSinceBegin=0
        @Volatile var pollsSinceEnd=-1
        val feedVerdicts=java.util.concurrent.CopyOnWriteArrayList<Boolean>()
        val finals=AtomicInteger();val sustains=AtomicInteger();@Volatile var spacedNow=false
        val prefixSizes=java.util.concurrent.CopyOnWriteArrayList<Int>()
        @Volatile var sustainStep:HandsFreeWordGate.Step=HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
        override fun begin(prefix:ShortArray,independent:Boolean,final:Boolean):HandsFreeCheckStart {
            if(final)finals.incrementAndGet();prefixSizes.add(prefix.size)
            pollsSinceBegin=0;pollsSinceEnd=-1;return starts[minOf(begins.getAndIncrement(),starts.size-1)]
        }
        override fun spaced()=spacedNow
        override fun sustained():HandsFreeWordGate.Step{sustains.incrementAndGet();return sustainStep}
        override fun feed(frame:ShortArray,independent:Boolean){fed.incrementAndGet();feedVerdicts.add(independent)}
        override fun poll():HandsFreeWordGate.Step{
            pollCount.incrementAndGet()
            // After his sound ended the last word is awaited over several polls, never one blocking call.
            if(pollsSinceEnd>=0)return if(++pollsSinceEnd>=settlePolls)settleStep else HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
            return polls(++pollsSinceBegin)
        }
        override fun soundEnded(){settles.incrementAndGet();pollsSinceEnd=0}
        override fun close(){closes.incrementAndGet()}
    }
    private val none=HandsFreeWordGate.Step(HandsFreeWordGate.Action.NONE)
    private val pause=HandsFreeWordGate.Step(HandsFreeWordGate.Action.PAUSE,"word")
    private val close=HandsFreeWordGate.Step(HandsFreeWordGate.Action.CLOSE,"no_word")
    /** Wind: voiced gusts of 120 ms with 160 ms of non-voiced rumble between them, so the voiced share stays under half. */
    private fun gusts(frames:Int,tail:Int=60)=flatten(List(35){frame(500)}+List(frames){if(it%14<6)frame(2200) else frame(300)}+List(tail){frame(500)})
    private val gustClassifier={Classifier{pcm->pcm.any{abs(it.toInt())>=2000}}}
    private fun burst(speakerFrames:Int,tail:Int=60)=flatten(List(35){frame(500)}+List(speakerFrames){frame(2200)}+List(tail){frame(500)})

    @Test(timeout=5000) fun aVoiceLikeSoundDoesNotPauseHerUntilTheCheckSaysWordAndTheCommandKeepsTheAudioBeforeIt() {
        val input=Input(burst(40),AtomicLong());val spokenAt=AtomicInteger(-1);val spoken=CountDownLatch(1)
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{if(it<6)none else pause})
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,
            speech={spokenAt.set(input.offset);spoken.countDown();true})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(spoken)
            val command=checkNotNull(capture.awaitCommand())
            assertEquals(1,check.begins.get());assertEquals(6,check.pollCount.get())
            // The pause came 5 frames after the sound was taken for a voice, not at the onset itself.
            assertTrue(spokenAt.get()>=(35+3)*320)
            assertEquals(40*320,pcm(command.wav).count{abs(it.toInt())==2200})
            assertTrue(check.fed.get()>=6)
        } finally { capture.close() }
        assertEquals(1,check.closes.get())
    }

    @Test(timeout=5000) fun aCheckThatEndsWithoutAWordDiscardsTheSoundAndKeepsListeningForTheNextOne() {
        val input=Input(burst(30),AtomicLong());val spoken=AtomicInteger();val done=CountDownLatch(1)
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING,HandsFreeCheckStart.PAUSE),{close})
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,
            speech={spoken.incrementAndGet();done.countDown();true})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(done)
            checkNotNull(capture.awaitCommand())
            assertTrue(check.begins.get()>=2);assertEquals(1,spoken.get())
        } finally { capture.close() }
    }

    @Test(timeout=5000) fun anIgnoredShortSoundNeverPausesAndTheListenerKeepsRunning() {
        val input=Input(burst(12),AtomicLong());val spoken=AtomicInteger()
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.IGNORE),{none})
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,
            speech={spoken.incrementAndGet();true})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
            assertTrue(check.begins.get()>=1);assertEquals(0,spoken.get());assertEquals(0,check.pollCount.get())
        } finally { capture.close() }
    }

    @Test(timeout=5000) fun whenHisSoundEndsDuringTheCheckTheTranscriptionDecidesOnce() {
        val input=Input(burst(22),AtomicLong());val spoken=CountDownLatch(1)
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{none},settleStep=pause)
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,
            speech={spoken.countDown();true})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(spoken)
            checkNotNull(capture.awaitCommand());assertEquals(1,check.settles.get())
        } finally { capture.close() }
    }

    @Test(timeout=5000) fun withoutACheckTheOldImmediatePauseIsUnchanged() {
        val input=Input(burst(22),AtomicLong());val spokenAt=AtomicInteger(-1);val spoken=CountDownLatch(1)
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,
            speech={spokenAt.set(input.offset);spoken.countDown();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(spoken);assertTrue(spokenAt.get()<=(35+8)*320) }
        finally { capture.close() }
    }

    private class WordSource(val onText:(String)->Unit,val wordAfter:Int,val word:String,val ready:Boolean=true):HandsFreeWordSource {
        var total=0;var closed=false
        override fun append(samples:ShortArray,count:Int){total+=count}
        // Every commit is answered at once; the word comes with the first commit that covers wordAfter samples.
        override fun commit(){onText(if(total>=wordAfter)word else "")}
        override fun failed()=false
        override fun ready()=ready
        override fun close(){closed=true}
    }
    private fun realCheck(input:Input,word:String,records:MutableList<String>,ducks:MutableList<Boolean>,sources:MutableList<WordSource>,
        spokenText:String="o tempo hoje vai ficar bom",wordAfter:Int=4*320,ready:Boolean=true)=
        HandsFreeRealtimeWordCheck({input.offset*1000L/16000},{on->WordSource(on,wordAfter,word,ready).also{sources.add(it)}},{spokenText},
            {ducks.add(it)},{reason,_,_->records.add(reason)})

    @Test(timeout=8000) fun throughTheRealCheckWindWithNoWordNeverPausesAndHerVolumeComesBack() {
        val input=Input(gusts(160),AtomicLong());val spoken=AtomicInteger();val records=mutableListOf<String>();val ducks=mutableListOf<Boolean>()
        val sources=mutableListOf<WordSource>()
        val capture=capture(input,gustClassifier(),beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=realCheck(input,"",records,ducks,sources),
            speech={spoken.incrementAndGet();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(input.exhausted) } finally { capture.close() }
        assertEquals(0,spoken.get());assertEquals("no_word",records.first());assertEquals(listOf(true,false),ducks.take(2));assertTrue(sources.first().closed)
    }

    @Test(timeout=5000) fun throughTheRealCheckAWordPausesAtItsFirstCommit() {
        for ((word,pauses) in listOf("Para" to 1)) {
            val input=Input(burst(40),AtomicLong());val spoken=AtomicInteger();val records=mutableListOf<String>();val ducks=mutableListOf<Boolean>();val gate=CountDownLatch(1)
            val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,
                wordCheck=realCheck(input,word,records,ducks,mutableListOf()),speech={spoken.incrementAndGet();gate.countDown();true})
            try { assertTrue(capture.start());input.proceed.countDown();if(pauses==1){await(gate);checkNotNull(capture.awaitCommand())} else await(input.exhausted) } finally { capture.close() }
            assertEquals(word,pauses,spoken.get());assertEquals(if(pauses==1)"word" else "echo",records.first())
        }
    }

    private fun leakInput():Input { // 12 quiet frames, 60 voiced, 60 quiet
        return Input(flatten(List(12){frame(0)}+List(60){frame(2000)}+List(60){frame(0)}),AtomicLong())
    }

    @Test(timeout=8000) fun throughTheRealCaptureAnEchoLeakThatLooksLikeHisVoiceStillEndsAsEchoForOneWord() {
        val input=leakInput();val spoken=AtomicInteger();val records=mutableListOf<String>()
        val capture=capture(input,inspect={_,_,_->if(input.offset<=16*320)INDEPENDENT else AMBIGUOUS},
            wordCheck=realCheck(input,"chover",records,mutableListOf(),mutableListOf(),"agora vai chover forte",wordAfter=24*320),
            speech={spoken.incrementAndGet();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(input.exhausted) } finally { capture.close() }
        assertEquals(0,spoken.get());assertEquals("echo",records.first())
    }

    @Test(timeout=8000) fun throughTheRealCaptureHisParaStillWinsWhenSheSaysParaToo() {
        val input=leakInput();val spoken=CountDownLatch(1);val records=mutableListOf<String>()
        val capture=capture(input,inspect={_,_,_->INDEPENDENT},
            wordCheck=realCheck(input,"Para",records,mutableListOf(),mutableListOf(),"vai ter que parar, para agora",wordAfter=24*320),
            speech={spoken.countDown();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(spoken) } finally { capture.close() }
        assertEquals("word",records.first())
    }

    @Test(timeout=8000) fun throughTheRealCaptureAStalledConnectionPausesAtTheReadyBoundNotAtTheNoWordTick() {
        val input=Input(gusts(160),AtomicLong());val spokenAt=AtomicInteger(-1);val spoken=CountDownLatch(1);val records=mutableListOf<String>()
        val capture=capture(input,gustClassifier(),beforePlayback=true,sustainedSpeechFloor=1000.0,
            wordCheck=realCheck(input,"",records,mutableListOf(),mutableListOf(),ready=false),
            speech={spokenAt.set(input.offset);spoken.countDown();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(spoken) } finally { capture.close() }
        assertEquals("transcription_unavailable",records.first())
        // 1200 ms (60 frames) after the sound was taken for a voice, well before the 2.5 s tick.
        assertTrue(spokenAt.get()<=(35+8+65)*320)
    }

    @Test(timeout=5000) fun theMicrophoneKeepsBeingReadWhileTheLastWordIsAwaitedAndNewVoiceOpensTheNextCheck() {
        val input=Input(flatten(List(35){frame(500)}+List(22){frame(2200)}+List(45){frame(0)}+List(8){frame(2200)}+List(80){frame(0)}),AtomicLong())
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{none},settleStep=close,settlePolls=30)
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,speech={true})
        try { assertTrue(capture.start());input.proceed.countDown();await(input.exhausted) } finally { capture.close() }
        // The short second sound ended inside the wait: only a held lead-in can open its check.
        assertEquals(2,check.begins.get());assertEquals(2,check.settles.get())
    }

    @Test(timeout=5000) fun closingAfterTheAnswerEndedWaitsForARunningCheckAndLetsItsWordThrough() {
        val input=Input(burst(40),AtomicLong());val mid=CountDownLatch(1);val release=CountDownLatch(1);val spoken=CountDownLatch(1)
        val lateFlag=AtomicInteger(-1);val holder=arrayOfNulls<HandsFreeBargeInCapture>(1)
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{n->if(n==5){mid.countDown();release.await()};if(n>=6)pause else none})
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,
            speech={lateFlag.set(if(holder[0]!!.closeAfterCheck)1 else 0);spoken.countDown();true})
        holder[0]=capture
        try {
            assertTrue(capture.start());input.proceed.countDown();await(mid)
            assertTrue(capture.checkRunning)
            capture.closeWhenIdle()
            release.countDown();await(spoken)
            assertEquals(1,lateFlag.get())
            checkNotNull(capture.awaitCommand())
        } finally { capture.close() }
    }

    @Test(timeout=5000) fun closingAfterTheAnswerEndedClosesOnceTheRunningCheckFindsNoWord() {
        val input=Input(burst(40),AtomicLong());val mid=CountDownLatch(1);val release=CountDownLatch(1)
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{n->if(n==5){mid.countDown();release.await()};if(n>=6)close else none})
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,speech={true})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(mid)
            capture.closeWhenIdle()
            assertFalse(capture.awaitClosed(100))
            release.countDown()
            assertTrue(capture.awaitClosed(2000))
        } finally { capture.close() }
    }

    @Test fun onsetKeepsExact120msBeforeFirstSpeechAcrossRingWrap() {
        val classifier=Classifier();val onset=HandsFreeBargeInOnset(classifier)
        val quiet=(1..16).map{frame(it%5+1)};quiet.forEach{assertNull(onset.process(it,INDEPENDENT))}
        val speech=(0..3).map{frame(1000+it)}
        speech.take(3).forEach{assertNull(onset.process(it,INDEPENDENT))}
        val actual=onset.process(speech.last(),INDEPENDENT)
        assertArrayEquals(flatten(quiet.takeLast(6)+speech),actual)
        assertNull(onset.process(frame(1000),INDEPENDENT))
    }
    @Test fun unsafeReferenceBreaksConsecutiveOnsetAndErasesPreroll() {
        val classifier=Classifier();val onset=HandsFreeBargeInOnset(classifier){classifier.reset()}
        repeat(3){assertNull(onset.process(frame(1000),INDEPENDENT))}
        assertNull(onset.process(frame(1000),UNAVAILABLE))
        repeat(3){assertNull(onset.process(frame(2000),INDEPENDENT))}
        val actual=onset.process(frame(2000),INDEPENDENT)
        assertArrayEquals(flatten(List(4){frame(2000)}),actual)
        assertEquals(1,classifier.resets.get())
    }
    @Test fun isolatedClickAnd40msCueDoNotQualifySpeech() {
        val onset=HandsFreeBargeInOnset(Classifier())
        repeat(20){
            assertNull(onset.process(frame(3000),INDEPENDENT))
            assertNull(onset.process(frame(3000),INDEPENDENT))
            repeat(4){assertNull(onset.process(frame(0),INDEPENDENT))}
        }
    }
    @Test fun acceptedCommandPreservesEverySampleWithPartialReadsAndHeadDisappearing() {
        val quiet=List(12){frame(it%5+1)};val speech=List(22){frame(1000+it)}
        val frames=quiet+speech+List(40){frame(0)}
        val input=Input(flatten(frames),AtomicLong(),73);val approved=CountDownLatch(1)
        val classifier=Classifier();val calls=AtomicInteger()
        val capture=capture(input,classifier,head={if(approved.count>0)24000L+input.offset*3L/2 else null},speech={
            calls.incrementAndGet();approved.countDown();true
        })
        assertTrue(capture.start());input.proceed.countDown();await(approved)
        val command=checkNotNull(capture.awaitCommand())
        assertArrayEquals(flatten(quiet.takeLast(6)+speech+List(40){frame(0)}),pcm(command.wav))
        assertEquals(1,calls.get());assertEquals(1,classifier.closes.get())
        val marks=command.trace.report("complete").getJSONObject("milestonesFromEndpointMs")
        assertTrue(marks.has("barge_in_accepted"));assertFalse(marks.has("wake_accepted"))
        assertEquals("barge_in",command.trace.report("complete").getString("turnKind"))
        assertTrue(capture.awaitClosed(500));capture.close()
        assertEquals(1,input.stops.get());assertEquals(1,input.closes.get())
        assertNull(capture.awaitCommand())
    }

    @Test fun processingInterruptsWithoutPlaybackReferenceAndRetainsAllOfShortSpeech() {
        val quiet=List(12){frame(it%5+5)}
        val speech=List(6){frame(1400+it)}
        val tail=List(40){frame(0)}
        val input=Input(flatten(quiet+speech+tail),AtomicLong(),73)
        val accepted=CountDownLatch(1)
        val listener=capture(input,head={error("processing_has_no_playback_head")},
            inspect={_,_,_->error("processing_has_no_assistant_echo")},volume={error("processing_has_no_tts_volume")},
            beforePlayback=true,voicePathReady={true},speech={accepted.countDown();true})
        try {
            assertTrue(listener.start());input.proceed.countDown();await(accepted)
            val command=checkNotNull(listener.awaitCommand())
            assertArrayEquals(flatten(quiet+speech+tail),pcm(command.wav))
            assertTrue(listener.awaitClosed(1000))
        }finally{listener.close()}
    }

    @Test fun processingRejectsCalibrationNoiseAndSeparatedTransientClicksWithoutPlayback() {
        val stationary=List(20){frame(250+it%7)}
        val clicks=List(12){listOf(frame(2200),frame(2200))+List(6){frame(250)}}.flatten()
        val input=Input(flatten(stationary+clicks),AtomicLong())
        val approvals=AtomicInteger()
        val listener=capture(input,Classifier{true},head={null},beforePlayback=true,voicePathReady={true},
            speech={approvals.incrementAndGet();true})
        try {
            assertTrue(listener.start());input.proceed.countDown();await(input.exhausted)
            assertEquals(0,approvals.get())
            assertNull(listener.awaitCommand())
            assertTrue(listener.awaitClosed(1000))
        }finally{listener.close()}
    }

    @Test fun processingStartupDoesNotWaitForMicrophoneAndRetiredListenerCannotAccept() {
        val input=Input(flatten(List(12){frame(0)}+List(20){frame(1600)}),AtomicLong())
        val ready=CountDownLatch(1);input.startGate=ready
        val approvals=AtomicInteger()
        val listener=capture(input,beforePlayback=true,voicePathReady={true},speech={approvals.incrementAndGet();true})
        try {
            assertTrue(listener.startAsync()) // Recorder start is still gated.
            listener.close() // Playback won before the microphone was usable.
            ready.countDown();input.proceed.countDown()
            assertTrue(listener.awaitClosed(1000))
            assertEquals(0,approvals.get());assertNull(listener.awaitCommand())
            assertEquals(1,input.closes.get())
        }finally{ready.countDown();listener.close()}
    }
    @Test fun externalMediaPreprocessingRunsOnWholeFramesBeforeOwnEchoInspectionAndCommandCapture() {
        val quiet = List(12) { frame(200) }
        val speech = List(22) { frame(1400) }
        val tail = List(40) { frame(200) }
        val input = Input(flatten(quiet + speech + tail), AtomicLong(), 73)
        val inspected = AtomicInteger()
        val preprocessed = AtomicInteger()
        val approved = CountDownLatch(1)
        input.preprocess = { samples ->
            assertEquals(320, samples.size)
            preprocessed.incrementAndGet()
            for (i in samples.indices) samples[i] = (samples[i].toInt() / if (abs(samples[i].toInt()) >= 1000) 2 else 200).toShort()
        }
        val capture = capture(input, inspect = { samples, _, _ ->
            assertTrue(samples.all { abs(it.toInt()) in setOf(1, 700) })
            inspected.incrementAndGet()
            INDEPENDENT
        }, speech = { approved.countDown(); true })
        try {
            assertTrue(capture.start()); input.proceed.countDown(); await(approved)
            val result = checkNotNull(capture.awaitCommand())
            assertArrayEquals(flatten(List(6){frame(1)} + List(22){frame(700)} + List(40){frame(1)}), pcm(result.wav))
            assertTrue(preprocessed.get() > inspected.get()) // Also ran while capturing the new command.
        } finally { capture.close(); assertTrue(capture.awaitClosed(1000)) }
    }

    @Test fun confirmedInterruptedSpeechEndpointsAfterEightHundredMillisecondsWithoutNewVoice() {
        val warmup = List(12) { frame(0) }
        val speech = List(7) { frame(2000 + it) }
        val silence = List(150) { frame(0) }
        val input = Input(flatten(warmup + speech + silence), AtomicLong())
        val approved = CountDownLatch(1)
        val capture = capture(input, inspect = { _, _, _ ->
            val speechFrame = input.offset / 320 - warmup.size - 1
            if (speechFrame in setOf(1, 3, 5)) AMBIGUOUS else INDEPENDENT
        }, speech = {
            approved.countDown()
            true
        })
        try {
            assertTrue(capture.start())
            input.proceed.countDown()
            await(approved)
            val command = checkNotNull(capture.awaitCommand())
            val prefix = speech.mapIndexed { index, frame ->
                if (index % 2 == 0) frame else silence.first()
            }
            assertArrayEquals(flatten(warmup.takeLast(6) + prefix + silence.take(40)), pcm(command.wav))
            assertEquals((warmup.size + speech.size + 40) * 20L, input.clock.get())
        } finally {
            capture.close()
            assertTrue(capture.awaitClosed(1000))
        }
    }

    @Test fun stationaryBackgroundNeverConfirmsEvenWhenClassifierCallsEveryFrameSpeech() {
        for (amplitude in listOf(20, 50, 250)) {
            val input = Input(flatten(List(35) { frame(amplitude + it % 7) }),AtomicLong())
            val approvals = AtomicInteger()
            val capture = capture(input, Classifier { true },speech={approvals.incrementAndGet();true})
            try {
                assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
                assertEquals(0,approvals.get())
                assertNull(capture.awaitCommand())
            } finally { capture.close();assertTrue(capture.awaitClosed(1000)) }
        }
    }

    @Test fun ambiguousFramesCalibrateTheFloorWithoutQualifyingSpeech() {
        val input = Input(flatten(List(12){frame(120)}+List(6){frame(1000)}+
            List(25){frame(200)}), AtomicLong())
        val approved = AtomicInteger()
        val results = mutableListOf<Triple<String,Int,Int>>()
        val capture = capture(input, Classifier { true },
            inspect={_,_,_->if (input.offset <= 18*320) AMBIGUOUS else INDEPENDENT},
            speech={approved.incrementAndGet();true},
            result={reason,floor,peak->results.add(Triple(reason,floor,peak))})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
            assertEquals(0,approved.get())
            assertNull(capture.awaitCommand())
            assertTrue(capture.awaitClosed(1000))
            assertEquals(listOf(Triple("ambiguous",120,1000)),results)
        } finally { capture.close();assertTrue(capture.awaitClosed(1000)) }
    }

    @Test fun louderBackgroundRaisesTheFloorWithoutBlockingRealSpeech() {
        val frames = List(12){frame(25)}+List(80){frame(300)}+List(6){frame(500)}+
            List(23){frame(2000)}+List(40){frame(300)}
        val input = Input(flatten(frames), AtomicLong())
        val confirmedAt = AtomicInteger()
        val approved = CountDownLatch(1)
        val results = mutableListOf<Triple<String,Int,Int>>()
        val capture = capture(input, Classifier { it[0] >= 500 },
            speech={confirmedAt.set(input.offset);approved.countDown();true},
            result={reason,floor,peak->results.add(Triple(reason,floor,peak))})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(approved)
            assertNotNull(capture.awaitCommand())
            assertEquals((12+80+6+4)*320,confirmedAt.get())
            val (reason,floor,peak)=results.single()
            assertEquals("confirmed",reason)
            assertTrue(floor in 275..400)
            assertEquals(2000,peak)
        } finally { capture.close();assertTrue(capture.awaitClosed(1000)) }
    }

    @Test fun heldByZeroVolumeHisVoiceIsHeardWithoutAnyPlaybackReference() {
        // The device is paused: the head never advances and the reference is unavailable.
        val frames=List(12){frame(0)}+List(30){frame(2200)}+List(40){frame(0)}
        for(held in listOf(false,true)) {
            val input=Input(flatten(frames),AtomicLong());val calls=AtomicInteger();val approved=CountDownLatch(1)
            val capture=capture(input,head={null},inspect={_,_,_->UNAVAILABLE},volume={0},outputHeld={held},
                speech={calls.incrementAndGet();approved.countDown();true})
            assertTrue(capture.start());input.proceed.countDown()
            if(held)await(approved) else await(input.exhausted)
            assertEquals("held=$held",if(held)1 else 0,calls.get())
            capture.close();assertTrue(capture.awaitClosed(1000))
        }
    }

    @Test fun aVetoedSoundIsIgnoredAndTheListenerKeepsListeningForHisRealVoice() {
        val buzz=List(30){frame(2200)};val gap=List(40){frame(0)};val voice=List(30){frame(2400)}
        val input=Input(flatten(gap+buzz+gap+voice+List(40){frame(0)}),AtomicLong())
        val calls=AtomicInteger();val approved=CountDownLatch(1)
        val capture=capture(input,beforePlayback=true,speechVeto={input.offset<=(40+30+40)*320},
            speech={calls.incrementAndGet();approved.countDown();true})
        assertTrue(capture.start());input.proceed.countDown();await(approved)
        assertEquals(1,calls.get())
        assertTrue("accepted after the buzz, not on it",input.offset>(40+30+40)*320)
        capture.close();assertTrue(capture.awaitClosed(1000))
    }

    @Test fun stalePlaybackHeadCannotSupplyConsecutiveIndependentEvidence() {
        val frames=List(12){frame(0)}+List(40){frame(1800)}
        val input=Input(flatten(frames),AtomicLong())
        val calls=AtomicInteger()
        val capture=capture(input,head={24000L+minOf(input.offset,13*320)*3L/2},
            speech={calls.incrementAndGet();true})
        assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
        assertEquals(0,calls.get())
        capture.close();assertTrue(capture.awaitClosed(1000));assertNull(capture.awaitCommand())
    }

    @Test fun volumeChangeAtDecisionDiscardsOnsetAndResetsEchoEvidence() {
        val quiet=List(12){frame(0)}
        val speech=List(18){frame(2200+it)}
        val input=Input(flatten(quiet+speech+List(40){frame(0)}),AtomicLong())
        val calls=AtomicInteger();val resets=AtomicInteger();val confirmedAt=AtomicInteger()
        val approved=CountDownLatch(1)
        val capture=capture(input,volume={if(input.offset < 16*320)8 else 13},
            resetEvidence={resets.incrementAndGet()},
            speech={calls.incrementAndGet();confirmedAt.set(input.offset);approved.countDown();true})
        assertTrue(capture.start());input.proceed.countDown();await(approved)
        val actual=pcm(checkNotNull(capture.awaitCommand()).wav)
        assertArrayEquals(flatten(speech.drop(4)+List(40){frame(0)}),actual)
        assertEquals(20*320,confirmedAt.get())
        assertEquals(1,resets.get());assertEquals(1,calls.get())
    }

    @Test fun ambiguousEvidenceBreaksOnsetAndDoesNotLeakEchoIntoTheCommand() {
        val speech=List(20){frame(2200+it)}
        val frames=List(12){frame(0)}+List(3){frame(1700)}+List(6){frame(1800)}+speech+List(40){frame(0)}
        val input=Input(flatten(frames),AtomicLong())
        val approved=CountDownLatch(1)
        val calls=AtomicInteger()
        val capture=capture(input,inspect={_,_,_->
            if(input.offset in 16*320..21*320)AMBIGUOUS else INDEPENDENT
        },speech={calls.incrementAndGet();approved.countDown();true})
        assertTrue(capture.start());input.proceed.countDown();await(approved)
        val actual=pcm(checkNotNull(capture.awaitCommand()).wav)
        assertArrayEquals(flatten(List(6){frame(0)}+speech+List(40){frame(0)}),actual)
        assertEquals(1,calls.get())
    }

    @Test fun oneRepeatedHeadBetweenIndependentFramesDoesNotLoseAnInterruption() {
        val speech = List(24) { frame(2000) }
        val input = Input(flatten(List(24) { frame(20) } + speech + List(41) { frame(0) }), AtomicLong())
        val approved = CountDownLatch(1)
        val confirmedAt = AtomicInteger()
        val capture = capture(input, head = { 24000L + (input.offset / 640) * 960L },
            speech = { confirmedAt.set(input.offset); approved.countDown(); true })
        try {
            assertTrue(capture.start()); input.proceed.countDown(); await(approved)
            assertEquals(32 * 320, confirmedAt.get())
            assertNotNull(capture.awaitCommand())
        } finally {
            capture.close()
            assertTrue(capture.awaitClosed(1000))
        }
    }

    @Test fun voiceAvailabilityRequiresBothCalibrationAndUsableEchoPath() {
        val input = Input(flatten(List(15) { frame(20) }), AtomicLong())
        val observed = mutableListOf<Pair<Int, HandsFreeBargeInPanelAvailability>>()
        lateinit var capture: HandsFreeBargeInCapture
        capture = capture(input, voicePathReady = { input.offset in 7 * 320..12 * 320 },
            onAvailabilityChanged = { observed.add(input.offset to capture.panelAvailability()) })
        try {
            assertTrue(capture.start()); input.proceed.countDown(); await(input.exhausted)
        } finally {
            capture.close()
            assertTrue(capture.awaitClosed(1000))
        }
        assertEquals(listOf(
            3200 to HandsFreeBargeInPanelAvailability.VOICE,
            4160 to HandsFreeBargeInPanelAvailability.PREPARING,
            4800 to HandsFreeBargeInPanelAvailability.UNAVAILABLE
        ), observed)
    }

    @Test fun closingDuringAnIncompleteOnsetDoesNotSubmit() {
        val input=Input(flatten(List(12){frame(0)}+List(3){frame(1700)}),AtomicLong())
        val calls=AtomicInteger()
        val capture=capture(input,speech={calls.incrementAndGet();true})
        assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
        capture.close();assertTrue(capture.awaitClosed(1000))
        assertEquals(0,calls.get())
        assertNull(capture.awaitCommand())
    }

    @Test fun missingOrUnsafePlaybackReferenceNeverCallsOnSpeech() {
        for(missing in listOf(true,false)) {
            val input=Input(flatten(List(60){frame(2000)}),AtomicLong());val calls=AtomicInteger()
            val capture=capture(input,head={if(missing)null else 24000L},
                inspect={_,_,_->UNAVAILABLE},speech={calls.incrementAndGet();true})
            assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
            assertEquals(0,calls.get());capture.close();assertTrue(capture.awaitClosed(1000))
            assertNull(capture.awaitCommand())
        }
    }
    @Test fun rejectedOrStaleTurnNeverProducesCommand() {
        for(reject in listOf(true,false)) {
            val input=Input(flatten(List(12){frame(0)}+List(22){frame(2000)}),AtomicLong());val calls=AtomicInteger()
            val current={reject || input.offset<640}
            val capture=capture(input,current=current,speech={calls.incrementAndGet();false})
            assertTrue(capture.start());input.proceed.countDown()
            assertTrue(capture.awaitClosed(1000));assertNull(capture.awaitCommand())
            assertEquals(if(reject)1 else 0,calls.get())
            assertEquals(1,input.closes.get())
        }
    }
    @Test fun silencedRecorderNeverQualifiesSpeechAndReportsTheReason() {
        val input=Input(flatten(List(8){frame(2000)}),AtomicLong());input.silenced=true
        val calls = AtomicInteger()
        val reported = CountDownLatch(1)
        var summary: HandsFreeBargeInCaptureSummary? = null
        val capture = capture(input, speech = { calls.incrementAndGet(); true }, onCaptureSummary = {
            summary = it
            reported.countDown()
        })
        assertTrue(capture.start());input.proceed.countDown()
        await(reported)
        assertTrue(capture.awaitClosed(1000));assertNull(capture.awaitCommand());assertEquals(0,calls.get())
        val recorded = checkNotNull(summary)
        assertEquals(HandsFreeBargeInCaptureOutcome.RECORDER_SILENCED, recorded.outcome)
        assertFalse(recorded.accepted)
        assertEquals(0, recorded.commandFrames)
    }
    @Test fun maxCommandIs20SecondsIncludingPreroll() {
        val input=Input(flatten(List(12){frame(0)}+List(1100){frame(2000)}),AtomicLong());val approved=CountDownLatch(1)
        val capture=capture(input,speech={approved.countDown();true})
        assertTrue(capture.start());input.proceed.countDown();await(approved)
        val result=checkNotNull(capture.awaitCommand())
        assertEquals(320000,pcm(result.wav).size);assertTrue(capture.awaitClosed(500))
    }
    @Test fun closeNeverWaitsForStopAndClosedMeansActualRelease() {
        val input=Input(ShortArray(0),AtomicLong());val stopGate=CountDownLatch(1);val releaseGate=CountDownLatch(1)
        input.stopGate=stopGate;input.releaseGate=releaseGate
        val capture=capture(input);assertTrue(capture.start())
        val returned=CountDownLatch(1);Thread{capture.close();returned.countDown()}.start();await(returned)
        assertFalse(capture.awaitClosed(10));stopGate.countDown();await(input.releasing)
        assertFalse(capture.awaitClosed(10));releaseGate.countDown();assertTrue(capture.awaitClosed(1000))
        repeat(3){capture.close()}
        assertEquals(1,input.stops.get());assertEquals(1,input.closes.get())
    }
    @Test fun closeBeforeStartReleasesExactlyOnce() {
        val input=Input(ShortArray(0),AtomicLong());val capture=capture(input)
        capture.close();assertTrue(capture.awaitClosed(1000));assertFalse(capture.start());capture.close()
        assertEquals(0,input.starts.get());assertEquals(1,input.stops.get());assertEquals(1,input.closes.get())
    }
    @Test fun timedOutWaitDiscardsLateCommandPublication() {
        val input=Input(flatten(List(12){frame(0)}+List(24){frame(2000)}+List(40){frame(0)}),AtomicLong())
        val releaseGate=CountDownLatch(1);input.releaseGate=releaseGate
        val approved=CountDownLatch(1);val capture=capture(input,speech={approved.countDown();true})
        assertTrue(capture.start());input.proceed.countDown();await(approved);await(input.releasing)
        input.clock.set(100000L) // Endpoint WAV exists; final release/publication is deliberately blocked.
        assertNull(capture.awaitCommand());releaseGate.countDown()
        assertTrue(capture.awaitClosed(1000));assertNull(capture.awaitCommand())
        assertEquals(1,input.closes.get())
    }
    @Test fun realEchoFilterDoesNotInterruptOwnPcmButPreservesConcurrentSpeech() {
        for(withVoice in listOf(false,true)) {
            val blocks=if(withVoice)85 else 24
            val reference=ShortArray(12000+blocks*480+2){i->
                val t=i/24000.0
                (5000*kotlin.math.sin(2*Math.PI*211.3*t)+2800*kotlin.math.sin(2*Math.PI*627.7*t)+
                    1300*kotlin.math.sin(2*Math.PI*1171.9*t)).toInt().toShort()
            }
            val bytes=ByteArray(reference.size*2)
            reference.forEachIndexed{i,v->bytes[i*2]=v.toByte();bytes[i*2+1]=(v.toInt() shr 8).toByte()}
            val frames=List(blocks){block->ShortArray(320){i->
                if(withVoice && block>=45)0 else {
                    val half=(12000+(block+1)*480)*2-(320-i+160)*3
                    val at=half/2
                    val rendered=if(half%2==0)reference[at].toDouble() else (reference[at]+reference[at+1])*.5
                    val voice=if(withVoice && block>=14)8500*kotlin.math.sin(2*Math.PI*2781*(block*320+i)/16000.0) else 0.0
                    (rendered*.60+voice).toInt().toShort()
                }
            }}
            val input=Input(flatten(frames),AtomicLong());val filter=HandsFreeBargeInEcho()
            var acceptedAt:Int?=null
            val approved=CountDownLatch(1);val calls=AtomicInteger()
            input.takeSample={i,sample->
                if(acceptedAt?.let {i >= it}==true && i<45*320) {
                    (8500*kotlin.math.sin(2*Math.PI*2781*i/16000.0)).toInt().toShort()
                } else sample
            }
            val capture=capture(input,head={12000L+input.offset*3L/2},
                inspect={samples,count,head->
                    filter.offer(bytes,0,head.toInt()*2,0)
                    filter.inspect(samples,count,head)
                },speech={acceptedAt=input.offset;calls.incrementAndGet();approved.countDown();true})
            assertTrue(capture.start());input.proceed.countDown()
            if(withVoice) {
                await(approved);val result=checkNotNull(capture.awaitCommand())
                assertEquals(1,calls.get())
                assertTrue("foreground speech retained",pcm(result.wav).count{abs(it.toInt())>500}>1000)
            } else {
                await(input.exhausted);assertEquals(0,calls.get());capture.close()
                assertTrue(capture.awaitClosed(1000));assertNull(capture.awaitCommand())
            }
        }
    }

    @Test fun uncorrelatedSpeakerEchoNeverInterruptsOrReturnsACommand() {
        val base=12000L
        val reference=ByteArray((base.toInt()+48*480)*2)
        for(i in 0 until reference.size/2) {
            val value=(8000*kotlin.math.sin(2*Math.PI*311.2*i/24000)).toInt()
            reference[i*2]=value.toByte();reference[i*2+1]=(value shr 8).toByte()
        }
        val filter=HandsFreeBargeInEcho()
        // Distortion introduces harmonics absent from the render reference.
        val echo=ShortArray(36*320){i->
            val t=i/16000.0
            val phase=2*Math.PI*311.2*t
            val envelope=.65+.2*kotlin.math.sin(2*Math.PI*5.0*t)
            ((2600*kotlin.math.sin(2*phase)+600*kotlin.math.sin(3*phase))*envelope).toInt().toShort()
        }
        val input=Input(flatten(List(12){frame(20)}+listOf(echo)),AtomicLong())
        val calls=AtomicInteger();val ambiguous=AtomicInteger()
        val capture=capture(input,head={base+input.offset*3L/2},
            inspect={samples,count,head->
                filter.offer(reference,0,head.toInt()*2,0)
                filter.inspect(samples,count,head).also { if (it==AMBIGUOUS) ambiguous.incrementAndGet() }
            },speech={calls.incrementAndGet();true})
        assertTrue(capture.start());input.proceed.countDown();await(input.exhausted)
        assertTrue(ambiguous.get()>30)
        assertEquals(0,calls.get())
        capture.close();assertTrue(capture.awaitClosed(1000));assertNull(capture.awaitCommand())
    }

    @Test(timeout=5000) fun sustainedVoiceStopsHerWithoutAWordAndTheCommandStartsAtHisFirstSound() {
        val input=Input(burst(125),AtomicLong());val spoken=CountDownLatch(1)
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{none})
        check.sustainStep=HandsFreeWordGate.Step(HandsFreeWordGate.Action.PAUSE,"sustained_voice")
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,speech={spoken.countDown();true})
        try {
            assertTrue(capture.start());input.proceed.countDown();await(spoken)
            val command=checkNotNull(capture.awaitCommand())
            assertTrue(check.sustains.get()>=1)
            // A 2.5 s question: every voiced sample is in the command, none lost before the stop.
            assertEquals(125*320,pcm(command.wav).count{abs(it.toInt())==2200})
        } finally { capture.close() }
    }

    @Test(timeout=5000) fun aShortSoundNeverAsksForTheSustainedProof() {
        val input=Input(burst(12),AtomicLong());val spoken=AtomicInteger()
        val check=ScriptedCheck(listOf(HandsFreeCheckStart.CHECKING),{none})
        check.sustainStep=HandsFreeWordGate.Step(HandsFreeWordGate.Action.PAUSE,"sustained_voice")
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,wordCheck=check,speech={spoken.incrementAndGet();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(input.exhausted) } finally { capture.close() }
        assertEquals(0,spoken.get());assertEquals(0,check.sustains.get())
    }

    @Test(timeout=5000) fun throughTheRealCheckAnEmptyTranscriptionStillStopsHerOnSustainedVoice() {
        val input=Input(burst(60),AtomicLong());val spoken=CountDownLatch(1);val records=mutableListOf<String>()
        val capture=capture(input,Classifier{true},beforePlayback=true,sustainedSpeechFloor=1000.0,
            wordCheck=realCheck(input,"",records,mutableListOf(),mutableListOf()),speech={spoken.countDown();true})
        try { assertTrue(capture.start());input.proceed.countDown();await(spoken);checkNotNull(capture.awaitCommand()) } finally { capture.close() }
        assertEquals("sustained_voice",records.first())
    }

    /** A person talks over her all along: 35 room frames, then 365 loud frames. Playback head runs at 24 kHz from the first read. */
    private fun talkingAllAlong(protectedFrames:Long):Triple<Int,Int,Int> {
        val input=Input(flatten(List(35){frame(500)}+List(365){frame(2200)}+List(60){frame(500)}),AtomicLong())
        val spokenAt=AtomicInteger(-1);val spoken=CountDownLatch(1)
        val capture=HandsFreeBargeInCapture(input,{_,_,_->INDEPENDENT},{input.offset*3L/2+1},{8},{},{true},
            {spokenAt.compareAndSet(-1,input.offset);spoken.countDown();true},gustClassifier,{input.clock.get()},
            protectedFrames=protectedFrames)
        try {
            assertTrue(capture.start());input.proceed.countDown();await(spoken)
            val loud=pcm(checkNotNull(capture.awaitCommand()).wav).count{abs(it.toInt())==2200}
            return Triple(spokenAt.get(),loud,input.offset)
        } finally { capture.close() }
    }

    @Test(timeout=8000) fun herFirstThreeSecondsOnHerOwnAreNotInterruptedByVoiceAndNothingOfThemIsKept() {
        val (at,loud,_)=talkingAllAlong(HANDSFREE_OWN_RETURN_PROTECTED_FRAMES)
        // Played frames at 24 kHz reach 72000 when 48000 microphone samples were read; the interruption comes right after.
        assertTrue("accepted at $at",at>=48000 && at<=48000+20*320)
        // Voice before the 3 s was neither counted nor kept: the command holds at most what came after.
        assertTrue("kept $loud",loud<=(35+365-150+3)*320)
        assertTrue("kept $loud",talkingAllAlong(0).second>=360*320)
    }

    @Test(timeout=8000) fun anOrdinaryAnswerIsInterruptedFromTheStartAsToday() {
        val (at,_,_)=talkingAllAlong(0)
        assertTrue("accepted at $at",at<48000)
    }

    @Test fun herOwnReturnOpensNoMicrophoneWhileItsAudioIsPreparedAndAnAnswerToHimStillDoes() {
        // A research result is spoken at once: nobody talking before or during the preparation can hold it, there is nothing to hold it.
        assertFalse(opensProcessingCapture("research-job"))
        assertTrue(opensProcessingCapture(null))
    }
}
