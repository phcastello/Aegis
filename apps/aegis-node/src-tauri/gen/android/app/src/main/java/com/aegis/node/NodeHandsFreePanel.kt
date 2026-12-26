package com.aegis.node

import kotlin.math.exp
import kotlin.math.log10
import kotlin.math.sqrt

/** Fixed display scale, with no AGC and no feedback into wake word, VAD or STT. */
internal fun handsFreePanelLevel(samples:ShortArray,count:Int):Float {
    val length=count.coerceIn(0,samples.size)
    if(length==0)return 0f
    var energy=0.0
    for(index in 0 until length){val value=samples[index].toDouble();energy+=value*value}
    return handsFreePanelEnergy(energy,length)
}

private fun handsFreePanelEnergy(energy:Double,count:Int):Float {
    if(count<=0 || energy<=0.0)return 0f
    val rms=sqrt(energy/count)/32768.0
    if(rms<=0.0012589254)return 0f // -58 dBFS: no automatic amplification of quiet noise.
    return ((20.0*log10(rms)+58.0)/46.0).coerceIn(0.0,1.0).toFloat()
}

/** Presentation only: match the compact manual-recording bars without changing
 * measured PCM levels or letting wider panels stretch an individual bar. */
internal fun handsFreeInputBarHeight(level:Float,density:Float,availableHeight:Float):Float {
    val normalized=if(level.isFinite())level.coerceIn(0f,1f) else 0f
    return minOf(availableHeight,(3f+sqrt(normalized)*39f)*density).coerceAtLeast(0f)
}
internal fun handsFreeInputBarWidth(slot:Float,density:Float):Float =
    minOf(3f*density,slot*.75f).coerceAtLeast(0f)

/**
 * One audio producer, one visible UI consumer. Only energies/amplitudes and
 * timestamps are retained; PCM is read in place and never copied or retained.
 *
 * 20ms measurements are presented 200ms behind capture time. A 200ms microphone
 * delivery consequently supplies the next ten real presentation points instead
 * of stepping all bars together. 32 positions span 1.92s of that history.
 * Slots stay fixed in space. Interpolate their visual heights linearly between
 * discrete 60ms snapshots resampled from measured envelopes, never inventing PCM.
 *
 * The audio producer never acquires a UI lock. A volatile odd/even publication
 * sequence lets render copy a small fixed snapshot and discard a racing frame.
 */
internal object HandsFreePanelSignal {
    const val BAR_COUNT=32
    const val WINDOW_MS=20L
    const val BAR_STEP_MS=60L
    const val HISTORY_MS=BAR_COUNT*BAR_STEP_MS
    const val PRESENTATION_DELAY_MS=200L
    const val STALE_CLEAR_MS=1600L
    const val CAPACITY=112 // 2.24s includes visible history, delay and interpolation margin.
    const val ATTACK_MS=40.0
    const val RELEASE_MS=150.0
    private const val WINDOW_SAMPLES=320
    private const val SAMPLE_NS=62500L
    private const val NS_PER_MS=1000000L
    private const val QUIET=0.002f

    private class Observation(val owner:Any,val session:String,val boundaryNs:Long=Long.MIN_VALUE) {
        @Volatile var publication=0L
        @Volatile var listener:(()->Unit)?=null
        val amplitudes=FloatArray(CAPACITY)
        val times=LongArray(CAPACITY)
        // These scratch arrays belong exclusively to the UI consumer.
        val renderAmplitudes=FloatArray(CAPACITY)
        val renderTimes=LongArray(CAPACITY)
        var written=0L
        var partialCount=0
        var partialEnergy=0.0
        var lastCaptureMs=Long.MIN_VALUE
        var lastCaptureEndNs=Long.MIN_VALUE
        var lastWindowNs=Long.MIN_VALUE
        var envelope=0f
        var quietStart=0f
        var quietElapsedMs=0.0

        fun append(energy:Double,endNs:Long) {
            if(lastWindowNs!=Long.MIN_VALUE && endNs<=lastWindowNs)return
            val level=handsFreePanelEnergy(energy,WINDOW_SAMPLES)
            val elapsedMs=if(lastWindowNs==Long.MIN_VALUE)WINDOW_MS.toDouble()
                else ((endNs-lastWindowNs)/NS_PER_MS.toDouble()).coerceAtLeast(1.0)
            val stepMs=if(elapsedMs>60.0) {
                envelope*=exp(-(elapsedMs-WINDOW_MS)/RELEASE_MS).toFloat()
                quietElapsedMs=0.0
                WINDOW_MS.toDouble()
            } else elapsedMs
            val mixed=if(level==0f) {
                // Measured silence reaches exact zero in 150ms; exponential tails
                // must not leave old dots visible beyond the requested history.
                if(quietElapsedMs==0.0)quietStart=envelope
                quietElapsedMs=(quietElapsedMs+stepMs).coerceAtMost(RELEASE_MS)
                quietStart*(1.0-quietElapsedMs/RELEASE_MS).toFloat()
            } else {
                quietElapsedMs=0.0
                val tau=if(level>envelope)ATTACK_MS else RELEASE_MS
                level+(envelope-level)*exp(-stepMs/tau).toFloat()
            }
            envelope=if(mixed<QUIET)0f else mixed
            val index=(written%CAPACITY).toInt()
            amplitudes[index]=envelope;times[index]=endNs;written++
            lastWindowNs=endNs
        }
    }
    @Volatile private var observation:Observation?=null

    fun attach(owner:Any,session:String?){observation=session?.let{Observation(owner,it)}}
    fun detach(owner:Any){if(observation?.owner===owner)observation=null}
    fun setListener(owner:Any,listener:(()->Unit)?){observation?.takeIf{it.owner===owner}?.listener=listener}
    fun reset(owner:Any,nowMs:Long=Long.MIN_VALUE) {
        val previous=observation?.takeIf{it.owner===owner}?:return
        val boundary=if(nowMs==Long.MIN_VALUE)Long.MIN_VALUE else nowMs*NS_PER_MS
        val replacement=Observation(owner,previous.session,boundary).also{it.listener=previous.listener}
        if(observation===previous)observation=replacement
    }

    fun capture(session:String?,samples:ShortArray,count:Int,nowMs:Long) {
        val target=observation?.takeIf{it.session==session}?:return
        val length=count.coerceIn(0,samples.size)
        if(length==0 || nowMs<=target.lastCaptureMs)return
        target.publication++ // Odd: UI skips this snapshot instead of blocking capture.
        try {
            val endNs=nowMs*NS_PER_MS
            val startNs=endNs-length*SAMPLE_NS
            if(target.lastCaptureEndNs!=Long.MIN_VALUE) {
                val gap=startNs-target.lastCaptureEndNs
                if(gap>40*NS_PER_MS || gap< -20*NS_PER_MS) {
                    // Do not combine partial windows over capture gaps or late batches.
                    target.partialCount=0;target.partialEnergy=0.0
                }
            }
            for(index in 0 until length) {
                val sampleStart=startNs+index*SAMPLE_NS
                if(sampleStart<target.boundaryNs)continue
                val value=samples[index].toDouble()
                target.partialEnergy+=value*value;target.partialCount++
                if(target.partialCount==WINDOW_SAMPLES) {
                    target.append(target.partialEnergy,sampleStart+SAMPLE_NS)
                    target.partialCount=0;target.partialEnergy=0.0
                }
            }
            target.lastCaptureMs=nowMs;target.lastCaptureEndNs=endNs
        }finally{target.publication++}
        // One notification per existing microphone block, never one per 20ms window.
        if(observation===target)target.listener?.invoke()
    }

    /** Writes oldest-left/newest-right amplitudes into a caller-owned array. */
    fun render(owner:Any?,nowMs:Long,output:FloatArray,smooth:Boolean=true):Boolean {
        require(output.size>=BAR_COUNT)
        val target=observation?.takeIf{it.owner===owner}?:run{output.fill(0f);return false}
        val version=target.publication
        if(version and 1L!=0L)return true // Preserve the last complete visual frame.
        val written=target.written
        val count=minOf(written,CAPACITY.toLong()).toInt()
        val received=target.lastCaptureMs
        val oldest=written-count
        for(index in 0 until count) {
            val source=((oldest+index)%CAPACITY).toInt()
            target.renderAmplitudes[index]=target.amplitudes[source]
            target.renderTimes[index]=target.times[source]
        }
        if(target.publication!=version)return true
        if(observation!==target){output.fill(0f);return false}
        val age=if(received==Long.MIN_VALUE)Long.MAX_VALUE else nowMs-received
        if(count==0 || age<0 || age>=STALE_CLEAR_MS){output.fill(0f);return false}
        val headNs=(nowMs-PRESENTATION_DELAY_MS)*NS_PER_MS
        val slotNs=BAR_STEP_MS*NS_PER_MS
        // Without motion the View redraws only when a microphone batch arrives;
        // sampling its actual time (rather than a preceding grid boundary)
        // avoids displaying an empty first frame until the following batch.
        val snapshotHead=if(smooth)Math.floorDiv(headNs,slotNs)*slotNs else headNs
        val fraction=((headNs-snapshotHead).toDouble()/slotNs).toFloat()
        val blend=if(smooth)fraction else 0f
        // Capture dropout fades the whole history; it must not freeze on the last word.
        val missingFade=if(age<=400)1f else ((1400-age)/1000f).coerceIn(0f,1f).let{it*it}
        var active=false
        for(index in 0 until BAR_COUNT) {
            val at=snapshotHead-(BAR_COUNT-1-index)*slotNs
            val left=sample(target,at,count)
            val right=if(blend>0f)sample(target,at+slotNs,count) else left
            // Manual bars interpolate height, not their squared measurement.
            // Square-root visual scaling is applied at both measured endpoints
            // so the final bar height has the same linear transition.
            val from=sqrt(left)
            val visual=from+(sqrt(right)-from)*blend
            var level=(if(blend>0f)visual*visual else left)*missingFade
            if(level<QUIET)level=0f
            output[index]=level
            if(level>0f)active=true
        }
        // Pending measured speech wakes vsync before its delayed point becomes visible.
        if(!active)for(index in 0 until count) {
            if(target.renderTimes[index]>headNs && target.renderAmplitudes[index]>QUIET){active=true;break}
        }
        if(observation!==target){output.fill(0f);return false}
        return active
    }

    private fun sample(target:Observation,at:Long,count:Int):Float {
        val times=target.renderTimes;val values=target.renderAmplitudes
        val first=times[0]
        if(at<first) {
            val before=first-WINDOW_MS*NS_PER_MS
            return if(at<=before)0f else values[0]*((at-before).toDouble()/(first-before)).toFloat()
        }
        for(index in 1 until count)if(at<=times[index]) {
            val previous=times[index-1];val span=times[index]-previous
            if(span>60*NS_PER_MS) {
                // A capture gap is decay, not a bridge implying sustained unmeasured speech.
                val start=times[index]-WINDOW_MS*NS_PER_MS
                if(at<start)return values[index-1]*exp(-(at-previous)/NS_PER_MS.toDouble()/RELEASE_MS).toFloat()
                val before=values[index-1]*exp(-(start-previous)/NS_PER_MS.toDouble()/RELEASE_MS).toFloat()
                val fraction=((at-start).toDouble()/(times[index]-start)).coerceIn(0.0,1.0).toFloat()
                return before+(values[index]-before)*fraction
            }
            val fraction=((at-previous).toDouble()/span).coerceIn(0.0,1.0).toFloat()
            return values[index-1]+(values[index]-values[index-1])*fraction
        }
        return values[count-1]*exp(-(at-times[count-1])/NS_PER_MS.toDouble()/RELEASE_MS).toFloat()
    }
}

/** The status text deliberately excludes transport errors and operational diagnostics. */
internal enum class HandsFreePanelState(val label:String,val animated:Boolean=false) {
    CAPTURING("Estou ouvindo",true),CONTINUATION("Estou ouvindo",true),
    PROCESSING("Processando",true),SPEAKING("Aegis está falando",true),
    ERROR("Não consegui concluir. Tente novamente."),IDLE("Aegis");
    companion object {
        fun fromRuntime(status:String)=when(status) {
            "capturing"->CAPTURING
            "continuation"->CONTINUATION
            "processing"->PROCESSING
            "speaking"->SPEAKING
            "listening"->IDLE
            else->ERROR
        }
    }
}

internal const val HANDSFREE_BARGE_IN_LISTENING = "Ouvindo você…"
internal const val HANDSFREE_BARGE_IN_RESUMING = "Continuando…"

internal enum class HandsFreeBargeInPanelAvailability(val hint: String) {
    PREPARING("Preparando a escuta…"),
    VOICE("Fale por cima da resposta."),
    UNAVAILABLE("Interrupção indisponível agora.")
}

/** Prevent display timeout only for the current visible conversation panel. */
internal fun handsFreePanelKeepsScreenOn(state:HandsFreePanelState,visible:Boolean,hasSession:Boolean)=
    visible && hasSession && when(state) {
        HandsFreePanelState.CAPTURING,HandsFreePanelState.CONTINUATION,
        HandsFreePanelState.PROCESSING,HandsFreePanelState.SPEAKING->true
        else->false
    }

/** A terminal error survives a queued return-to-listening until dismissal or a new presentation. */
internal const val HANDSFREE_VOLUME_ZERO_NOTICE = "Volume zerado. Aumente para me ouvir."
/** The notice follows the hold, not the status: a hold before the first sound happens while still "processing". */
internal fun handsFreeVolumeNotice(state: HandsFreePanelState, outputHeld: Boolean): String? =
    if ((state == HandsFreePanelState.SPEAKING || state == HandsFreePanelState.PROCESSING) && outputHeld) HANDSFREE_VOLUME_ZERO_NOTICE else null

/** The runtime statuses whose panel must be refreshed when the hold starts or ends. */
internal fun handsFreeHoldRefreshStatus(status: String): String? = status.takeIf { it == "speaking" || it == "processing" }

/** Fixed reasons for a stop, shown under the visualizer (same words as the computers). */
internal const val HANDSFREE_REASON_STOPPED = "Parei porque você pediu."
internal const val HANDSFREE_REASON_NO_VOLUME = "Sem volume. A resposta está na conversa."
internal const val HANDSFREE_REASON_FAILED = "A resposta foi interrompida por uma falha. Ela está na conversa."
/** Long enough to read the longest reason. */
internal const val HANDSFREE_REASON_MS = 6000L

internal class HandsFreePanelPresentation {
    class Snapshot internal constructor(val session:String?)
    var outputHeld=false
    /** Why the answer stopped; it stays on screen until the panel closes. */
    var reason:String?=null
        private set
    @Volatile private var activeSnapshot:Snapshot?=null
    var state=HandsFreePanelState.IDLE
        private set
    private var terminalError=false
    fun begin(session:String?=null){activeSnapshot=Snapshot(session);terminalError=false;reason=null;outputHeld=false;state=HandsFreePanelState.IDLE}
    fun snapshot():Snapshot?=activeSnapshot
    fun isCurrent(snapshot:Snapshot)=activeSnapshot===snapshot
    fun end(){activeSnapshot=null}
    fun bargeInAccessibilityHint(token: String, availability: HandsFreeBargeInPanelAvailability): String? {
        if(activeSnapshot?.session!=token)return null
        return when(state) {
            HandsFreePanelState.SPEAKING->availability.hint
            HandsFreePanelState.PROCESSING->if(availability==HandsFreeBargeInPanelAvailability.VOICE)
                "Você pode corrigir o pedido por voz." else availability.hint
            else->null
        }
    }

    fun refresh(status:String):Boolean {
        if(terminalError)return false
        state=HandsFreePanelState.fromRuntime(status)
        return true
    }
    /** What the label under the visualizer says: a stop reason wins, then the error, then the volume notice. */
    fun label():String? = reason ?: if(state==HandsFreePanelState.ERROR)state.label else handsFreeVolumeNotice(state,outputHeld)
    fun delayClose(immediate:Boolean,failed:Boolean,why:String?=null):Boolean {
        if(immediate)return false
        if(failed){terminalError=true;state=HandsFreePanelState.ERROR}
        else if(why!=null){terminalError=true;state=HandsFreePanelState.IDLE}
        if(why!=null)reason=why
        return state==HandsFreePanelState.ERROR || reason!=null
    }
    fun dismissDelayMs()=if(reason!=null)HANDSFREE_REASON_MS else 3500L
}
