package com.aegis.node

import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.sqrt
import kotlin.math.PI
import kotlin.math.sin

/** One bounded ring; snapshots happen only at activation, never per PCM frame. */
internal class HandsFreeRing(private val capacity:Int=40000) {
    private val samples=ShortArray(capacity)
    private var head=0
    private var count=0
    val size:Int get()=count
    init {require(capacity>0)}
    fun append(source:ShortArray,length:Int) {
        require(length in 0..source.size)
        if(length==0)return
        // Only the last capacity samples survive an oversized append. Canonicalize
        // that full ring; ordinary microphone blocks need at most two bulk copies.
        if(length>=capacity) {
            source.copyInto(samples,0,length-capacity,length)
            head=0;count=capacity
            return
        }
        val first=minOf(length,capacity-head)
        source.copyInto(samples,head,0,first)
        if(first<length)source.copyInto(samples,0,first,length)
        head=if(first==capacity-head)length-first else head+length
        count+=minOf(length,capacity-count)
    }
    fun copyTo(destination:ShortArray):Int {
        return copyRangeTo(destination,0,count)
    }
    /** Range indexes refer to the oldest retained sample; no PCM outside it is copied. */
    fun copyRangeTo(destination:ShortArray,startFromOldest:Int,length:Int,destinationOffset:Int=0):Int {
        require(startFromOldest in 0..count && length in 0..count-startFromOldest)
        require(destinationOffset in 0..destination.size && length<=destination.size-destinationOffset)
        val start=(head-count+startFromOldest+capacity)%capacity
        val first=minOf(length,capacity-start)
        samples.copyInto(destination,destinationOffset,start,start+first)
        if(first<length)samples.copyInto(destination,destinationOffset+first,0,length-first)
        return length
    }

    /** False when there is too little audio before the speech to measure a floor at all (a null floor then means "not measured"). */
    fun hasFloorAudio(postSamples: Int): Boolean = (count - postSamples - 16000).coerceAtLeast(0) / HandsFreeVad.FRAME_SAMPLES >= 15

    /** A speech threshold derived from sustained pre-keyword audio. The recent
     * keyword and command are excluded so they cannot set their own gate. */
    fun sustainedSpeechFloor(postSamples: Int): Double? {
        val end = (count - postSamples - 16000).coerceAtLeast(0)
        val frameSize = HandsFreeVad.FRAME_SAMPLES
        val frameCount = end / frameSize
        if (!hasFloorAudio(postSamples)) return null
        val first = (head - count + capacity) % capacity
        val levels = DoubleArray(frameCount) { frame ->
            var sum = 0.0
            var squares = 0.0
            for (offset in 0 until frameSize) {
                val sample = samples[(first + frame * frameSize + offset) % capacity].toDouble()
                sum += sample
                squares += sample * sample
            }
            val mean = sum / frameSize
            sqrt((squares / frameSize - mean * mean).coerceAtLeast(0.0))
        }
        levels.sort()
        val floor = levels[levels.size / 4]
        val upper = levels[levels.size * 3 / 4]
        val peaks = levels[levels.size * 9 / 10]
        return if (floor >= 120 && upper <= floor * 6) maxOf(upper * 1.4, peaks * 1.25) else null
    }
    fun clear(){head=0;count=0;samples.fill(0)}
}

/** The detector reports the number of samples consumed when the decision became available.
 * It is a 10ms frontend boundary, not an estimate of keyword onset or the block's end.
 * The first command sample is at this zero-based stream index, after consumed PCM.
 */
internal class HandsFreeActivationBoundary(blockStartSample:Long,val blockCount:Int,val detectorSample:Long) {
    val offset:Int
    val postCount:Int get()=blockCount-offset
    init {
        require(blockStartSample>=0 && blockCount>=0)
        require(detectorSample>=blockStartSample && detectorSample-blockStartSample<=blockCount)
        offset=(detectorSample-blockStartSample).toInt()
    }
    fun copyPostTo(block:ShortArray,destination:ShortArray):Int {
        require(blockCount<=block.size && postCount<=destination.size)
        block.copyInto(destination,0,offset,blockCount)
        return postCount
    }
    /** Retain up to two seconds before the decision plus this read's short post margin. */
    fun context(ring:HandsFreeRing,beforeSamples:Int=32000):ShortArray {
        require(beforeSamples>=0 && ring.size>=postCount)
        val count=minOf(ring.size,beforeSamples+postCount)
        return ShortArray(count).also{ring.copyRangeTo(it,ring.size-count,count)}
    }
}

/** Prefix captured before explicit cancellation, mapped onto a 16kHz blocking read.
 * Millisecond clock granularity and hardware buffering remain timing uncertainties;
 * this never adds PCM, extends capture or draws from the diagnostic ring.
 */
internal fun handsFreeSamplesBeforeCancellation(count:Int,readReturnedAtMs:Long,cancelledAtMs:Long):Int {
    require(count>=0)
    val elapsed=if(cancelledAtMs>=readReturnedAtMs)0L else
        (readReturnedAtMs-cancelledAtMs).let{if(it<0)Long.MAX_VALUE else it}
    val excluded=elapsed.coerceAtMost((count+15L)/16)*16
    return (count.toLong()-excluded).coerceIn(0,count.toLong()).toInt()
}

/** Classifies one complete PCM16/16kHz/20ms frame. It does not own or change the PCM. */
internal fun interface HandsFreeSpeechClassifier { fun isSpeech(frame:ShortArray):Boolean }

/** Endpointing is independent of wake detection. A verified barge-in may supply speech evidence. */
internal class HandsFreeVad(
    private val classifier:HandsFreeSpeechClassifier,
    private val silenceSamples:Int=12800,
    var maxSamples:Int=320000,
    private val noSpeechSamples:Int=NO_SPEECH_SAMPLES,
    private val sustainedSpeechFloor: Double? = null,
    /**
     * After an interruption the learned noise floor may be far below the room (it was learned while the canceller
     * muted the microphone), so room noise the classifier likes would keep the command open until the cap. A frame
     * must also reach this share of the recent voice peak to count as speech. 0 keeps the plain rule.
     */
    private val relativeFloor: Double = 0.0
) {
    private var peak=0.0
    private val frame=ShortArray(FRAME_SAMPLES)
    private var pending=0
    private var voicedRun=0
    private var quiet=0
    private var noise=8.0
    var total=0;private set
    /** Samples since the last active frame: a short run of it is a dip between words. */
    val quietSamples:Int get()=quiet
    var hasSpeech=false;private set
    val hasVoiceStart:Boolean get()=hasSpeech
    var confirmedStartSample:Int?=null;private set
    var latestConfirmedSpeechEndSample:Int?=null;private set
    // Observation only: the end of the latest frame meeting the existing active rule.
    var lastActiveEndSample:Int?=null;private set
    val pendingStartSample:Int? get()=if(voicedRun>0)total-voicedRun else null
    var signalSamples=0;private set
    fun process(samples:ShortArray,count:Int):Boolean {
        require(count in 0..samples.size)
        var offset=0
        while(offset<count) {
            val n=minOf(FRAME_SAMPLES-pending,count-offset)
            samples.copyInto(frame,pending,offset,offset+n);pending+=n;offset+=n
            if(pending<FRAME_SAMPLES)continue
            pending=0;total+=FRAME_SAMPLES
            var sum=0.0;var square=0.0
            for(v in frame){sum+=v;square+=v.toDouble()*v}
            // DC and digital silence do not make a WebRTC hangover frame into fresh speech.
            val mean=sum/FRAME_SAMPLES
            val rms=sqrt(maxOf(0.0,square/FRAME_SAMPLES-mean*mean))
            if(rms>=8.0)signalSamples+=FRAME_SAMPLES
            val classified=classifier.isSpeech(frame)
            peak=if(classified && rms>peak)rms else peak*.995
            val active=classified && rms>=maxOf(sustainedSpeechFloor ?: 8.0,noise*1.4,peak*relativeFloor)
            if(active) {
                voicedRun+=FRAME_SAMPLES
                // An isolated loud syllable from the room cannot restart the hangover.
                if(sustainedSpeechFloor==null || voicedRun>=2*FRAME_SAMPLES) {
                    lastActiveEndSample=total
                    quiet=0
                } else quiet+=FRAME_SAMPLES
                if(voicedRun>=ONSET_SAMPLES) {
                    latestConfirmedSpeechEndSample=total
                    if(!hasSpeech) {
                        hasSpeech=true;confirmedStartSample=total-voicedRun
                    }
                }
            } else {
                voicedRun=0;quiet+=FRAME_SAMPLES
                // The floor can continue to adapt after confirmed speech. Wake state is irrelevant.
                if(!classified)noise=noise*.95+rms*.05
            }
        }
        return total>=maxSamples || (hasSpeech && quiet>=silenceSamples) || (!hasSpeech && total>=noSpeechSamples)
    }
    // The barge-in gate has already verified speech through the final frame of its prefix.
    fun confirmSpeechAtCurrentFrame(initialNoiseRms: Double = 8.0) {
        check(total > 0 && pending == 0)
        // A screened lead-in may contain inserted silence. Seed the real
        // microphone floor after that prefix has passed through the VAD.
        noise = maxOf(noise, initialNoiseRms.coerceIn(8.0, 300.0))
        hasSpeech = true
        lastActiveEndSample = total
        quiet = 0
    }

    companion object {
        const val FRAME_SAMPLES=320
        const val ONSET_SAMPLES=1280 // 80ms; one click or the 40ms local cue is insufficient.
        const val NO_SPEECH_SAMPLES=48000
        const val VERSION="libfvad-532ab666-mode2-onset80ms"
    }
}

/** The one way a command capture is started, for the first call, a reply and an assistant activation. The noise floor
 * comes from the audio before the speech (the reply itself never sets it). Only a reply too close to the start of its
 * listening to have enough audio to measure keeps the floor of the first request; a room that was measured and found
 * quiet or varying has no floor, the same as for a first call. */
internal fun handsFreeCommandCapture(command:ShortArray,length:Int,classifier:HandsFreeSpeechClassifier,ring:HandsFreeRing,
    retainedFloor:Double?,waitForActivationCue:Boolean)=HandsFreeCommandCapture(command,length,classifier,
    waitForActivationCue=waitForActivationCue,sustainedSpeechFloor=if(ring.hasFloorAudio(length))ring.sustainedSpeechFloor(length) else retainedFloor)

/** Same activation initialization used by the controller and regression tests. */
internal class HandsFreeCommandCapture(
    private var command:ShortArray,
    initialPostCount:Int,
    classifier:HandsFreeSpeechClassifier,
    private val initialSpeechConfirmed: Boolean = false,
    initialNoiseRms: Double = 8.0,
    private val waitForActivationCue: Boolean = false,
    val sustainedSpeechFloor: Double? = null,
    relativeFloor: Double = 0.0
) {
    private val vad=HandsFreeVad(classifier,maxSamples=320000,noSpeechSamples=initialPostCount+HandsFreeVad.NO_SPEECH_SAMPLES,
        sustainedSpeechFloor = sustainedSpeechFloor, relativeFloor = relativeFloor)
    private var afterActivation=0
    /** Where the command ends by length. 20 s until a long speech check allows more (see HandsFreeLongSpeech). */
    var limit=320000;private set
    /** The command PCM; it changes only when the limit grows. */
    val pcm:ShortArray get()=command
    val quietSamples:Int get()=vad.quietSamples
    fun extendLimit(samples:Int) {
        if(samples<=limit)return
        if(samples>command.size){val old=command;command=old.copyOf(samples);old.fill(0)}
        limit=samples;vad.maxSamples=samples
    }
    private var postCueSample:Int?=null
    private var postCueTimeMs=0L
    private var postCueSpeech=false
    private val uncertainInitialAudio:Boolean
    var length=initialPostCount;private set
    val hasSpeech:Boolean get()=vad.hasSpeech
    val lastActiveEndSample:Int? get()=vad.lastActiveEndSample
    // The initial suffix contains only PCM at/after the activation boundary. Preserve
    // uncertain short requests; the local diagnostic context never enters this buffer.
    val hasUsefulAudio:Boolean get()=vad.hasSpeech || uncertainInitialAudio
    val transcriptionStart: Int get() =
        if (sustainedSpeechFloor == null || initialSpeechConfirmed) 0
        else ((vad.confirmedStartSample ?: 0) - TRANSCRIPTION_CONTEXT_SAMPLES).coerceAtLeast(0)
    val transcriptionLength: Int get() =
        if (sustainedSpeechFloor == null) length
        else minOf(length, (vad.lastActiveEndSample ?: length) + TRANSCRIPTION_CONTEXT_SAMPLES) - transcriptionStart
    init {
        require(initialPostCount in 0..minOf(command.size,320000))
        vad.process(command,initialPostCount)
        if (initialSpeechConfirmed) vad.confirmSpeechAtCurrentFrame(initialNoiseRms)
        uncertainInitialAudio=sustainedSpeechFloor==null && vad.signalSamples>=640 // At least40ms of variable initial post audio.
    }
    fun append(samples:ShortArray,count:Int,activationCueCompleted:Boolean=false,readReturnedAtMs:Long=0L):Boolean {
        require(count in 0..samples.size)
        val accepted=minOf(count,command.size-length)
        samples.copyInto(command,length,0,accepted);length+=accepted;afterActivation+=accepted
        val previousConfirmedEnd=vad.latestConfirmedSpeechEndSample
        val endpoint=vad.process(samples,accepted)
        if(length==command.size || afterActivation>=limit)return true
        if(waitForActivationCue) {
            val readySample=postCueSample
            if(readySample==null) {
                if(activationCueCompleted) {
                    // The completion may have occurred inside this read. Anchor at
                    // its end so no earlier buffered PCM spends the listening window.
                    postCueSample=length
                    postCueTimeMs=readReturnedAtMs
                }
                return false
            }
            // A confirmed wake-word tail or the cue's acoustic tail must not
            // turn the initial listening window into the 800ms speech endpoint.
            // All PCM, including an unpaused command, remains in the same buffer.
            val confirmedEnd=vad.latestConfirmedSpeechEndSample
            val freshOnsetSamples=CUE_TAIL_SAMPLES+HandsFreeVad.ONSET_SAMPLES
            // A queued AudioRecord block may arrive faster than real time.
            // Require a newly observed active speech frame beyond both boundaries.
            if(confirmedEnd!=null && confirmedEnd!=previousConfirmedEnd &&
                confirmedEnd>=readySample+freshOnsetSamples &&
                readReturnedAtMs-(length-confirmedEnd)/16L>=postCueTimeMs+freshOnsetSamples/16L)
                postCueSpeech=true
            if(!postCueSpeech) {
                val expired=length-readySample>=HandsFreeVad.NO_SPEECH_SAMPLES &&
                    readReturnedAtMs-postCueTimeMs>=HandsFreeVad.NO_SPEECH_SAMPLES/16L
                if(!expired)return false
                val pending=vad.pendingStartSample
                // Retain an onset that began just before the no-speech deadline
                // but needs the next frame(s) to be confirmed.
                return pending==null || pending>=readySample+HandsFreeVad.NO_SPEECH_SAMPLES
            }
        }
        return afterActivation>=3200 && endpoint
    }

    companion object {
        private const val CUE_TAIL_SAMPLES = 1920 // 120ms for acoustic settling; PCM is still retained.
        private const val TRANSCRIPTION_CONTEXT_SAMPLES = 1920
    }
}

/** A start inside2s may be confirmed afterwards; a start after the boundary is never accepted. */
internal class HandsFreeContinuationGate(classifier:HandsFreeSpeechClassifier) {
    private val vad=HandsFreeVad(classifier)
    private var received=0
    private var boundary:Int?=null
    val confirmedStartSample:Int? get()=vad.confirmedStartSample
    fun process(samples:ShortArray,count:Int,beforeDeadlineSamples:Int,deadlineReached:Boolean):Decision {
        require(beforeDeadlineSamples in 0..count)
        if(boundary==null && (deadlineReached || beforeDeadlineSamples<count))boundary=received+beforeDeadlineSamples
        vad.process(samples,count);received+=count
        val start=vad.confirmedStartSample
        if(start!=null)return if(boundary==null || start<boundary!!)Decision.STARTED else Decision.TIMED_OUT
        val limit=boundary?:return Decision.WAIT
        val pending=vad.pendingStartSample
        return if(pending!=null && pending<limit && received-pending<=HandsFreeVad.ONSET_SAMPLES+HandsFreeVad.FRAME_SAMPLES)
            Decision.WAIT else Decision.TIMED_OUT
    }
    enum class Decision { WAIT, STARTED, TIMED_OUT }
}

/** Cached 40ms rising two-note cue: local PCM, no TTS/network and no microphone mute window. */
internal object HandsFreeCueSignal {
    const val SAMPLE_RATE=16000
    const val VERSION="aegis-dual-note-40ms-v1-gain1"
    // Keep the approved PCM unchanged. The old player gain of .18 attenuated it
    // by another 14.9dB; unity still leaves 16.3dB of digital peak headroom.
    const val PLAYER_GAIN=1.0f
    val samples:ShortArray=ShortArray(640).also { pcm->
        fun note(start:Int,frequency:Double) {
            val size=256 //16ms, separated by8ms; totalactive audio32ms.
            for(i in 0 until size) {
                val envelope=sin(PI*i/(size-1))
                pcm[start+i]=(5000.0*envelope*sin(2*PI*frequency*i/SAMPLE_RATE)).toInt().toShort()
            }
        }
        note(0,1046.5);note(384,1568.0)
    }
}

internal fun handsFreeWav(samples:ShortArray,count:Int,start:Int=0):ByteArray {
    require(start in 0..samples.size && count in 0..minOf(samples.size-start,HandsFreeLongSpeech.ABSOLUTE_SAMPLES))
    val buffer=ByteBuffer.allocate(44+count*2).order(ByteOrder.LITTLE_ENDIAN)
    buffer.put("RIFF".toByteArray());buffer.putInt(36+count*2);buffer.put("WAVEfmt ".toByteArray())
    buffer.putInt(16);buffer.putShort(1);buffer.putShort(1);buffer.putInt(16000);buffer.putInt(32000);buffer.putShort(2);buffer.putShort(16)
    buffer.put("data".toByteArray());buffer.putInt(count*2)
    for(i in start until start+count)buffer.putShort(samples[i])
    return buffer.array()
}

/** Applied when the command ends, before the final commit: when what came after his accepted speech was not for her ([HandsFreeLongSpeech.cutAt]),
 * the stream keeps only the accepted text. Returns how many samples of the command, from its transcription start, go to the WAV. */
internal fun handsFreeKeepAccepted(capture:HandsFreeCommandCapture,speech:HandsFreeLongSpeech?,realtime:HandsFreeRealtimeTranscription?):Int {
    val cutAt=speech?.cutAt ?: return capture.transcriptionLength
    realtime?.keepOnly(speech.acceptedText)
    return minOf(capture.transcriptionLength,(cutAt-capture.transcriptionStart).coerceAtLeast(0))
}

/** A correction received while the first command is still being transcribed.
 * Preserve both utterances for one new transcription, without carrying any
 * generated assistant audio or changing the normal command-capture limit. */
internal fun handsFreeJoinUntranscribedCommands(previous:ByteArray,latest:ByteArray):ByteArray {
    val maximumPcmBytes=16000*2*90
    val gapBytes=16000*2/4 // 250ms separator; both utterances remain PCM16 mono.
    fun checkedData(wav:ByteArray):Int {
        require(wav.size in 46..(44+maximumPcmBytes) && (wav.size-44)%2==0)
        val header=ByteBuffer.wrap(wav).order(ByteOrder.LITTLE_ENDIAN)
        require(header.getInt(4)==wav.size-8 && header.getInt(40)==wav.size-44 &&
            header.getInt(24)==16000 && header.getShort(22).toInt()==1 && header.getShort(34).toInt()==16)
        return wav.size-44
    }
    val oldCount=checkedData(previous)
    val newCount=checkedData(latest)
    val keptOld=minOf(oldCount,(maximumPcmBytes-newCount-gapBytes).coerceAtLeast(0))
    val gap=if(keptOld>0)gapBytes else 0
    val output=ByteArray(44+keptOld+gap+newCount)
    latest.copyInto(output,0,0,44)
    previous.copyInto(output,44,previous.size-keptOld,previous.size)
    latest.copyInto(output,44+keptOld+gap,44,latest.size)
    ByteBuffer.wrap(output).order(ByteOrder.LITTLE_ENDIAN).apply {
        putInt(4,output.size-8);putInt(40,output.size-44)
    }
    return output
}

/** JNI batches 200ms AudioRecord blocks; feature stride remains internal 10ms / 3 frames. */
internal object MicroWakeWordNative {
    init {System.loadLibrary("aegis_microwakeword")}
    external fun create(model:ByteArray):Long
    external fun destroy(handle:Long)
    external fun reset(handle:Long):Boolean
    external fun process(handle:Long,samples:ShortArray,count:Int):Long
    /** Instantaneous score and five-score decision mean at the first returned event; NaN if absent. */
    external fun activationScores(handle:Long):FloatArray
    /** Highest five-score mean since the last reset: what the detector's decision compares with its threshold. */
    external fun peakScore(handle:Long):Float
}
