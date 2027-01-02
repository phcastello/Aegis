package com.aegis.node

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.BatteryManager
import android.os.PowerManager
import android.os.SystemClock
import android.app.KeyguardManager
import org.json.JSONArray
import org.json.JSONObject
import java.time.ZonedDateTime
import java.time.Instant
import java.time.ZoneId
import java.util.UUID
import java.util.concurrent.ThreadLocalRandom
import java.security.MessageDigest

/** No command text, audio, per-frame events, app usage or device screenshots. */
internal class HandsFreeMetrics internal constructor(
    saved:String?,
    private val save:(String)->Unit,
    private val elapsedClock:()->Long={SystemClock.elapsedRealtime()},
    private val wallClock:()->Long={System.currentTimeMillis()},
    private val zone:()->ZoneId={ZoneId.systemDefault()},
    val preview:Boolean=false,
    private val detailedTurnLatency:Boolean=preview,
    private val wakeRecordLimit:Int=if(preview)64 else WAKE_ACTIVATION_LIMIT,
    private val eventLimit:Int=if(preview)256 else 128,
    val turnMarkLimit:Int=if(preview)64 else 36
) {
    constructor(context:Context):this(
        context.getSharedPreferences("aegis-hands-free-metrics-v1",Context.MODE_PRIVATE).getString("aggregate",null),
        {value->context.getSharedPreferences("aegis-hands-free-metrics-v1",Context.MODE_PRIVATE).edit().putString("aggregate",value).apply()},
        preview=handsFreePreviewBuild(BuildConfig.VERSION_NAME,BuildConfig.DEBUG)
    )
    private val root=try{JSONObject(saved?:"{}")}catch(_:Exception){JSONObject()}
    private val days=root.optJSONObject("days")?:JSONObject().also{root.put("days",it)}
    private val events=root.optJSONArray("events")?:JSONArray().also{root.put("events",it)}
    private val identities=root.optJSONObject("identities")?:JSONObject().also{root.put("identities",it)}
    private val boundaries=root.optJSONArray("identityBoundaries")?:JSONArray().also{root.put("identityBoundaries",it)}
    private val previousWakeActivations=root.optJSONArray("wakeActivations")?:JSONArray()
    private val wakeActivations=ArrayDeque<WakeActivationEntry>()
    private var observedIdentity:JSONObject?=null
    private var activeIdentity:String?=null
    private var activeFingerprint:String?=null
    private var lastElapsed=elapsedClock()
    private var lastWall=wallClock()
    private var persistedAt=lastElapsed
    private var requested=false
    private var diagnostic=false
    private var dayKey=""
    private var dayStart=0L
    private var dayEnd=0L
    private var activeZone=zone()
    private var lastTick=lastElapsed
    private var currentState="unavailable"
    init {
        if(root.optInt("schema",1)<2) {
            // Old totals have no period-level identity. A last-observed version is not
            // evidence that all earlier days were produced by it. Keep the bytes' data.
            for(key in days.keys()) {
                val day=days.getJSONObject(key)
                if(!day.has("unattributedBeforeSchema2"))day.put("unattributedBeforeSchema2",JSONObject(day.toString()))
            }
        }
        root.put("schema",2).put("processId",UUID.randomUUID().toString())
            .put("identityScope","current observation only; historical periods use byIdentity; legacy attribution is unknown")
        root.remove("currentIdentityId")
        root.put("timezone",activeZone.id)
        if(saved!=null)event("process_restart_unknown_interval",JSONObject().put("since",root.optString("checkpointAt")).put("availability","unknown"))
        event("process_started")
    }
    private fun now()=Instant.ofEpochMilli(wallClock()).atZone(zone())
    private fun day(wall:Long=wallClock()):JSONObject {
        if(dayKey.isEmpty() || wall<dayStart || wall>=dayEnd) {
            val date=Instant.ofEpochMilli(wall).atZone(activeZone).toLocalDate()
            dayKey=date.toString();dayStart=date.atStartOfDay(activeZone).toInstant().toEpochMilli()
            dayEnd=date.plusDays(1).atStartOfDay(activeZone).toInstant().toEpochMilli()
        }
        if(!days.has(dayKey))days.put(dayKey,JSONObject())
        while(days.length()>14){days.keys().asSequence().filter{it!=dayKey}.sorted().firstOrNull()?.let{days.remove(it)}}
        return days.getJSONObject(dayKey)
    }
    private fun attributed(d:JSONObject,identity:String?=activeIdentity):JSONObject {
        val entries=d.optJSONObject("byIdentity")?:JSONObject().also{d.put("byIdentity",it)}
        val key=identity?.takeIf{identities.has(it) || it=="unknown_overflow"}?:"unknown"
        return entries.optJSONObject(key)?:JSONObject().also{entries.put(key,it)}
    }
    private fun increment(d:JSONObject,key:String,value:Long){d.put(key,d.optLong(key)+value.coerceAtLeast(0))}
    private fun addAt(key:String,value:Long,wall:Long) {
        val d=day(wall);increment(d,key,value);increment(attributed(d),key,value)
    }
    private fun incrementCapture(total:JSONObject,identity:JSONObject,key:String,value:Long) {
        increment(total,key,value);increment(identity,key,value)
    }
    @Synchronized fun capture(audioMs:Long,confirmedMs:Long,detecting:Boolean,locked:Boolean,interactive:Boolean) {
        // One observation has one timestamp and identity. Resolve the same JSON
        // buckets once instead of repeating clocks/lookups for every counter.
        val total=day();val identity=attributed(total)
        incrementCapture(total,identity,"captureAudioMs",audioMs)
        incrementCapture(total,identity,"captureConfirmedMs",confirmedMs)
        if(detecting)incrementCapture(total,identity,"detectionConfirmedMs",confirmedMs)
        if(locked)incrementCapture(total,identity,"captureLockedConfirmedMs",confirmedMs)
        if(!interactive)incrementCapture(total,identity,"captureScreenOffConfirmedMs",confirmedMs)
    }
    /** Sampled work on the capture thread, not total device CPU or an energy estimate. */
    @Synchronized fun detectorProfile(inputSamples:Int,wallNanos:Long,threadCpuNanos:Long) {
        // Optional diagnostics must not disrupt capture when a clock is unavailable.
        if(inputSamples<=0 || wallNanos<0 || threadCpuNanos<0)return
        val total=day();val identity=attributed(total)
        incrementCapture(total,identity,"detectorProfileSamples",1)
        incrementCapture(total,identity,"detectorProfileInputSamples",inputSamples.toLong())
        incrementCapture(total,identity,"detectorProfileWallNanos",wallNanos)
        incrementCapture(total,identity,"detectorProfileThreadCpuNanos",threadCpuNanos)
    }
    @Synchronized fun maybeTick(){if(elapsedClock()-lastTick>=10000){tick();lastTick=elapsedClock()}}
    @Synchronized fun add(key:String,value:Long=1) {addAt(key,value,wallClock())}
    @Synchronized fun identityToken():String?=activeIdentity
    /** A remote operation retains the identity/configuration observed when it began. */
    @Synchronized fun addForIdentity(key:String,value:Long,identity:String?) {
        val d=day();increment(d,key,value);increment(attributed(d,identity),key,value)
    }
    @Synchronized fun timing(stage:String,milliseconds:Long,identity:String?) {
        val total=day()
        for(d in listOf(total,attributed(total,identity))) {
            val duration=milliseconds.coerceAtLeast(0)
            increment(d,"${stage}Ms",duration);increment(d,"${stage}Count",1)
            d.put("${stage}MinMs",minOf(d.optLong("${stage}MinMs",duration),duration))
                .put("${stage}MaxMs",maxOf(d.optLong("${stage}MaxMs",duration),duration))
        }
    }
    @Synchronized fun turnLatency(trace:HandsFreeTurnLatency,outcome:String,identity:String?) {
        for((stage,duration) in trace.durations())timing(stage,duration,identity)
        event("turn_latency",trace.report(outcome,detailedTurnLatency).put("identityId",identity?:JSONObject.NULL))
        persist()
    }
    @Synchronized fun tick() {
        val elapsed=elapsedClock();val wall=wallClock();val delta=(elapsed-lastElapsed).coerceAtLeast(0)
        val observedZone=zone()
        if(observedZone!=activeZone) {
            event("timezone_changed",JSONObject().put("from",activeZone.id).put("to",observedZone.id)
                .put("previousObservationAt",Instant.ofEpochMilli(lastWall).atZone(activeZone).toString()))
            activeZone=observedZone;dayKey="";root.put("timezone",activeZone.id)
        }
        if(kotlin.math.abs((wall-lastWall)-delta)>60000)event("wall_clock_changed")
        // Attribute monotonic durations across local midnight; clock jumps are explicit events.
        var remaining=delta;var cursor=lastWall
        while(remaining>0) {
            day(cursor)
            val span=minOf(remaining,(dayEnd-cursor).coerceAtLeast(1))
            if(requested)addAt("requestedMs",span,cursor)
            addAt("state_${currentState}Ms",span,cursor)
            remaining-=span;cursor+=span
        }
        lastElapsed=elapsed;lastWall=wall
        if(elapsed-persistedAt>=60000)persist()
    }
    /** Process restoration is an observation, never a claim that the owner toggled the setting. */
    @Synchronized fun restoreRequested(value:Boolean,diagnosticValue:Boolean=false) {
        tick();requested=value;diagnostic=diagnosticValue
        root.put("requestedEnabled",value).put("diagnostic",diagnosticValue)
        selectIdentity()
        event("configuration_restored",JSONObject().put("enabled",value).put("diagnostic",diagnosticValue));persist()
    }
    @Synchronized fun enabled(value:Boolean){configure(value,diagnostic)}
    @Synchronized fun configure(value:Boolean,diagnosticValue:Boolean) {
        if(requested==value && diagnostic==diagnosticValue)return
        tick();val enabledChanged=requested!=value;requested=value;diagnostic=diagnosticValue
        root.put("requestedEnabled",value).put("diagnostic",diagnosticValue)
        selectIdentity()
        val at=now().toString();val d=day()
        val changes=d.optJSONArray("configurationTransitions")?:JSONArray().also{d.put("configurationTransitions",it)}
        changes.put(JSONObject().put("at",at).put("enabled",value).put("diagnostic",diagnosticValue))
        if(changes.length()>64){changes.remove(0);d.put("configurationTransitionsDropped",d.optLong("configurationTransitionsDropped")+1)}
        if(!d.has("configurationFirstChangedAt"))d.put("configurationFirstChangedAt",at)
        d.put("configurationLastChangedAt",at).put("configurationChanges",d.optLong("configurationChanges")+1)
            .put("configurationLastEnabled",value).put("configurationLastDiagnostic",diagnosticValue)
        event(if(enabledChanged){if(value)"enabled" else "disabled"}else "diagnostic_changed",
            JSONObject().put("enabled",value).put("diagnostic",diagnosticValue));persist()
    }
    /** persistNow=false defers the checkpoint to the next persist (turn end, next state, or the 60 s tick). */
    @Synchronized fun state(value:String,persistNow:Boolean=true){tick();if(currentState!=value){currentState=value;event("state",JSONObject().put("value",value));if(persistNow)persist()}}
    @Synchronized fun event(name:String,details:JSONObject=JSONObject()) {
        val event=JSONObject().put("at",now().toString()).put("elapsedMs",elapsedClock()).put("name",name).put("details",details)
        events.put(event)
        while(events.length()>eventLimit)evictEvent()
    }
    /** Preview keeps turn records for a long session: state events go first until turn records fill half the ring. */
    private fun evictEvent() {
        if(!preview){events.remove(0);return}
        fun isTurn(index:Int)=events.optJSONObject(index)?.optString("name")=="turn_latency"
        val turns=(0 until events.length()).count{isTurn(it)}
        val evictTurn=turns>eventLimit/2
        val index=(0 until events.length()).firstOrNull{isTurn(it)==evictTurn}?:0
        events.remove(index)
    }
    @Synchronized fun retainWakeActivation(trace:HandsFreeWakeLatency,outcome:String) {
        if(wakeActivations.size==wakeRecordLimit)wakeActivations.removeFirst()
        wakeActivations.addLast(WakeActivationEntry(trace,outcome,root.optString("appVersion","unknown"),root.optString("build","unknown")))
    }
    private fun snapshotWakeActivations():JSONArray {
        val report=JSONArray()
        val retainedPrevious=(wakeRecordLimit-wakeActivations.size).coerceAtMost(previousWakeActivations.length())
        for(index in previousWakeActivations.length()-retainedPrevious until previousWakeActivations.length()) {
            previousWakeActivations.optJSONObject(index)?.let{report.put(it)}
        }
        for(entry in wakeActivations)report.put(entry.trace.report().put("outcome",entry.outcome)
            .put("appVersion",entry.appVersion).put("build",entry.build))
        return report
    }
    private data class WakeActivationEntry(val trace:HandsFreeWakeLatency,val outcome:String,val appVersion:String,val build:String)
    @Synchronized fun device(locked:Boolean,interactive:Boolean,battery:Int?,charging:Boolean?) {
        tick()
        val at=now().toString();val percent=battery?.takeIf{it in 0..100}
        root.put("device",JSONObject().put("locked",locked).put("interactive",interactive).put("batteryPercent",percent?:JSONObject.NULL).put("charging",charging?:JSONObject.NULL).put("at",at))
        val total=day()
        for(d in listOf(total,attributed(total))) {
            if(percent!=null) {
                if(!d.has("batteryFirstPercent"))d.put("batteryFirstPercent",percent).put("batteryFirstAt",at)
                d.put("batteryLastPercent",percent).put("batteryLastAt",at)
                    .put("batteryMinPercent",minOf(d.optInt("batteryMinPercent",percent),percent))
                    .put("batteryMaxPercent",maxOf(d.optInt("batteryMaxPercent",percent),percent))
                    .put("batterySamples",d.optLong("batterySamples")+1)
            }
            if(charging!=null) {
                if(d.has("chargingLast") && d.getBoolean("chargingLast")!=charging)
                    d.put("chargingTransitions",d.optLong("chargingTransitions")+1)
                d.put("chargingLast",charging)
                val key=if(charging)"chargingSamples" else "notChargingSamples"
                d.put(key,d.optLong(key)+1)
            }
        }
    }
    @Synchronized fun identity(version:String,build:String,modelReady:Boolean,role:Boolean,permission:Boolean,
        modelVersion:String?=null,modelSha256:String?=null,
        detectorConfig:JSONObject=detectorConfiguration()) {
        tick()
        if(root.has("assistantSelected") && (root.optBoolean("assistantSelected")!=role || root.optBoolean("permissionGranted")!=permission))event("prerequisites_changed",JSONObject().put("assistantSelected",role).put("permissionGranted",permission))
        val config=JSONObject(detectorConfig.toString()).put("turnLatencyDetails",detailedTurnLatency)
        if(preview)config.put("previewDiagnostics",true).put("wakeRecordLimit",wakeRecordLimit).put("eventLimit",eventLimit).put("turnMarkLimit",turnMarkLimit)
        observedIdentity=JSONObject().put("appVersion",version).put("build",build).put("modelVersion",modelVersion?:JSONObject.NULL)
            .put("modelSha256",modelSha256?:JSONObject.NULL).put("config",JSONObject(config.toString()))
        root.put("appVersion",version).put("build",build).put("modelVersion",modelVersion?:JSONObject.NULL).put("modelSha256",modelSha256?:JSONObject.NULL)
          .put("config",JSONObject(config.toString()))
          .put("modelReady",modelReady).put("assistantSelected",role).put("permissionGranted",permission)
        selectIdentity()
    }
    private fun selectIdentity() {
        val identity=observedIdentity?.let{JSONObject(it.toString())}?:return
        identity.put("enabled",requested).put("diagnostic",diagnostic)
        // Canonical ordering is independent of JSONObject iteration order on Android/JVM.
        fun canonical(value:Any?):String=when(value) {
            is JSONObject->value.keys().asSequence().sorted().joinToString(",","{","}"){JSONObject.quote(it)+":"+canonical(value.get(it))}
            is JSONArray->(0 until value.length()).joinToString(",","[","]"){canonical(value.get(it))}
            is String->JSONObject.quote(value)
            is Number,is Boolean->value.toString()
            else->"null"
        }
        val key=MessageDigest.getInstance("SHA-256").digest(canonical(identity).toByteArray(Charsets.UTF_8))
            .take(12).joinToString(""){"%02x".format(it)}
        if(activeFingerprint==key)return
        activeFingerprint=key
        val selected=if(identities.has(key) || identities.length()<64)key else "unknown_overflow"
        if(selected==key && !identities.has(key))identities.put(key,identity)
        if(selected=="unknown_overflow")root.put("identityObservationsUnattributed",root.optLong("identityObservationsUnattributed")+1)
        activeIdentity=selected;root.put("currentIdentityId",selected)
        boundaries.put(JSONObject().put("at",now().toString()).put("elapsedMs",elapsedClock())
            .put("processId",root.getString("processId")).put("identityId",selected))
        while(boundaries.length()>128){boundaries.remove(0);root.put("identityBoundariesDropped",root.optLong("identityBoundariesDropped")+1)}
        event("identity_boundary",JSONObject().put("identityId",selected));persist()
    }
    companion object {
        const val DETECTOR_PROFILE_INTERVAL_MS=5000L
        private const val WAKE_ACTIVATION_LIMIT=24
        internal fun detectorConfiguration()=JSONObject().put("sampleRate",16000).put("featureStepMs",10).put("stride",3)
            .put("threshold",.5).put("scoreWindow",5).put("hysteresisFraction",.6).put("refractoryMs",1000)
            .put("detectorProfiling","thread-cpu-sample-5s-v1")
            .put("detectorProfileIntervalMs",DETECTOR_PROFILE_INTERVAL_MS)
            .put("endpointing",JSONObject().put("version",HandsFreeVad.VERSION).put("frameSamples",HandsFreeVad.FRAME_SAMPLES)
                .put("onsetSamples",HandsFreeVad.ONSET_SAMPLES).put("noSpeechSamples",HandsFreeVad.NO_SPEECH_SAMPLES))
            .put("stt","realtime_manual_commit_batch_fallback")
            .put("tts","pcm24k_final_segments_continuous")
            .put("responsePlayback","native_media_speech_unity")
            .put("turnLatency","vad-frame-to-useful-pcm-delivered-estimate-v1")
            .put("activationCue",HandsFreeCueSignal.VERSION)
    }
    @Synchronized fun persist() {
        root.put("checkpointAt",now().toString()).put("checkpointElapsedMs",elapsedClock())
        root.put("wakeActivations",snapshotWakeActivations())
        save(root.toString());persistedAt=elapsedClock()
    }
    @Synchronized fun export():String{tick();persist();return root.toString(2)}
}

/** Local observations for one candidate. Markers use Android's elapsed realtime clock. */
internal class HandsFreeWakeLatency(
    internal val decisionEstimateMs:Long,
    private val readSamples:Int,
    private val decisionOffsetSamples:Int,
    private val observedWallMs:Long,
    /** Preview-only diagnostics; a non-preview candidate collects none of them. */
    internal val diagnostics:Boolean=false,
    private val primaryScores:FloatArray?=null
) {
    internal val wakeId:String?=if(diagnostics)"%016x".format(ThreadLocalRandom.current().nextLong()) else null
    private val milestones=linkedMapOf<String,Long>()
    private var coordinator:HandsFreeWakeElection.CoordinatorTiming?=null
    private var transport:HandsFreeWakeElection.TransportTiming?=null
    private var cueResult:String?=null
    private var cueRoute:String?=null
    private var captureAgeMs:Long?=null
    private var captureFramesAhead=0L
    private var verifierScore:Float?=null
    private var verifierThreshold:Float?=null
    private var verificationCpuNs:Long?=null
    private var verificationPrefixCpuNs:Long?=null
    private var device:JSONObject?=null
    private var claimTransport:String?=null

    /** Verifier score of a terminal outcome; null when no verifier score was produced. */
    @Synchronized fun verifierScore(score:Float?){verifierScore=score}
    /** Threshold in use by this candidate's pending verification; null when there is none. */
    @Synchronized fun verifierThreshold(threshold:Float?){verifierThreshold=threshold}
    /** Thread CPU of the verification task, measured on its worker; null when unavailable or negative. */
    @Synchronized fun verificationCpu(nanos:Long?){verificationCpuNs=nanos?.takeIf{it>=0}}
    /** Thread CPU of the prefix verification task, which runs on the same worker before the final task. */
    @Synchronized fun verificationPrefixCpu(nanos:Long?){verificationPrefixCpuNs=nanos?.takeIf{it>=0}}
    /** Closed tokens and booleans only; see HandsFreeDeviceState. */
    @Synchronized fun device(state:JSONObject){device=state}

    @Synchronized fun mark(stage:String,atMs:Long?=SystemClock.elapsedRealtime()) {
        if(atMs!=null && !milestones.containsKey(stage))milestones[stage]=atMs-decisionEstimateMs
    }
    @Synchronized fun coordinator(election:HandsFreeWakeElection?) {
        coordinator=election?.coordinatorTiming
        transport=election?.transportTiming
        claimTransport=election?.claimTransport
        election?.preconnectStartedAtMs?.let{mark("claim_preconnect_started",it)}
        election?.preconnectConnectedAtMs?.let{mark("claim_preconnect_connected",it)}
    }
    /** Age of the audio the platform had captured when the app read it; both values are optional telemetry. */
    @Synchronized fun capture(framesAheadOfRead:Long,timestampAgeAtReadReturnMs:Long) {
        captureFramesAhead=framesAheadOfRead;captureAgeMs=timestampAgeAtReadReturnMs
    }
    /** presentedAtMs is a platform estimate of the first cue frame, not a measurement of sound. */
    @Synchronized fun cueFinished(result:String,workerAtMs:Long,playAtMs:Long?,headAtMs:Long?,finishedAtMs:Long,presentedAtMs:Long?=null,route:String?=null) {
        mark("cue_worker_started",workerAtMs)
        mark("cue_play_returned",playAtMs)
        mark("cue_first_head_observed",headAtMs)
        mark("cue_finished",finishedAtMs)
        mark("cue_first_frame_presented_estimate",presentedAtMs)
        cueResult=result
        cueRoute=route
    }
    @Synchronized fun report():JSONObject {
        val times=JSONObject()
        for((stage,duration) in milestones.entries.sortedBy{it.value})times.put(stage,duration)
        val network=JSONObject()
        coordinator?.let {
            network.put("serverElectionMs",it.serverWaitMs).put("outsideServerElectionMs",it.transportOverheadMs)
            it.authenticationMs?.let{ms->network.put("serverAuthenticationMs",ms)}
        }
        transport?.let {
            it.dnsMs?.let{ms->network.put("dnsMs",ms)}
            it.connectMs?.let{ms->network.put("connectIncludingTlsMs",ms)}
            it.tlsMs?.let{ms->network.put("tlsMs",ms)}
            it.requestToHeadersMs?.let{ms->network.put("requestToHeadersMs",ms)}
            it.responseBodyMs?.let{ms->network.put("responseBodyMs",ms)}
            it.reused?.let{reused->network.put("connectionReused",reused)}
        }
        claimTransport?.let{network.put("claimTransport",it)}
        return JSONObject().put("candidateObservedAt",Instant.ofEpochMilli(observedWallMs).toString())
            .put("candidateReadSamples",readSamples).put("candidateOffsetSamples",decisionOffsetSamples)
            .put("offsetBasis","primary_decision_sample_estimated_from_read_return")
            .put("offsetsMs",times).apply {
                if(network.length()>0)put("coordinator",network)
                cueResult?.let{put("cueResult",it)}
                captureAgeMs?.let{put("capture",JSONObject().put("timestampAgeAtReadReturnMs",it).put("framesAheadOfRead",captureFramesAhead))}
                if(diagnostics) {
                    wakeId?.let{put("wakeId",it)}
                    val scores=JSONObject()
                    verifierThreshold?.let{scores.put("verifierThreshold",score(it))}
                    primaryScores?.let{s->scores.put("primary",JSONArray(s.map{score(it)}))}
                    verifierScore?.let{scores.put("verifier",score(it))}
                    put("scores",scores)
                    // verificationCpuMs covers the final verification task; verificationPrefixCpuMs covers the prefix task.
                    verificationCpuNs?.let{put("verificationCpuMs",it/1_000_000.0)}
                    verificationPrefixCpuNs?.let{put("verificationPrefixCpuMs",it/1_000_000.0)}
                    device?.let{put("device",it)}
                    cueRoute?.let{put("cueRoute",it)}
                }
            }
    }
    private fun score(value:Float):Any=if(value.isFinite())value else JSONObject.NULL
}

/** Thread CPU time of one task on its worker. The clock is injected; a failed read or a negative span gives null. */
internal class HandsFreeThreadCpu(private val clock:()->Long) {
    private var startedNs=-1L
    fun start() { startedNs=try{clock()}catch(_:RuntimeException){-1L} }
    fun stop():Long? {
        val begin=startedNs
        if(begin<0)return null
        val end=try{clock()}catch(_:RuntimeException){return null}
        return (end-begin).takeIf{it>=0}
    }
}

/** Platform state for a preview wake record. Each query that fails or is unavailable leaves its key out. */
internal object HandsFreeDeviceState {
    /** interactive and locked come from the activation snapshot when it exists; otherwise they are read now. */
    fun read(context:Context,interactive:Boolean?,locked:Boolean?):JSONObject {
        val started=SystemClock.elapsedRealtimeNanos()
        val out=JSONObject()
        fun key(name:String,query:()->Any?) {
            try{query()?.let{out.put(name,it)}}catch(_:RuntimeException){}
        }
        val power=context.getSystemService(PowerManager::class.java)
        val connectivity=context.getSystemService(ConnectivityManager::class.java)
        fun caps():NetworkCapabilities? = connectivity?.let{cm->cm.activeNetwork?.let{cm.getNetworkCapabilities(it)}}
        key("interactive"){interactive ?: power?.isInteractive}
        key("locked"){locked ?: context.getSystemService(KeyguardManager::class.java)?.isKeyguardLocked}
        key("charging"){context.getSystemService(BatteryManager::class.java)?.isCharging}
        key("powerSave"){power?.isPowerSaveMode}
        key("deviceIdle"){power?.isDeviceIdleMode}
        key("network"){
            val c=caps()
            if(c==null)"none" else when {
                c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)->"wifi"
                c.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)->"cellular"
                c.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)->"ethernet"
                c.hasTransport(NetworkCapabilities.TRANSPORT_BLUETOOTH)->"bluetooth"
                else->"other"
            }
        }
        key("vpn"){caps()?.hasTransport(NetworkCapabilities.TRANSPORT_VPN)==true}
        key("metered"){connectivity?.isActiveNetworkMetered}
        // Cost of this read on the capture thread; not unit-tested (needs a Context), so the on-device value is the evidence.
        out.put("readMs",(SystemClock.elapsedRealtimeNanos()-started)/1_000_000.0)
        return out
    }
}

/** Preview = a debug build, or a version name X.Y.Z-unstable.N (NodeUpdateContract.supportedVersion). */
internal fun handsFreePreviewBuild(versionName:String?,debug:Boolean):Boolean =
    debug || (versionName!=null && NodeUpdateContract.supportedVersion(versionName) && versionName.substringAfter('-',"").startsWith("unstable."))

/** Platform capture timestamp at a candidate. Both results stay unclamped: negative values are evidence for the offline tool. */
internal object HandsFreeCaptureAge {
    fun framesAheadOfRead(timestampFramePosition:Long,framesRead:Long):Long=timestampFramePosition-framesRead
    /** nanoNow and timestampNanos are one clock; elapsedNowMs and readReturnedMs are the other. */
    fun ageAtReadReturnMs(nanoNow:Long,timestampNanos:Long,elapsedNowMs:Long,readReturnedMs:Long):Long =
        (nanoNow-timestampNanos)/1_000_000L-(elapsedNowMs-readReturnedMs)
}

/** One bounded record per active turn; all points use this process's nanoTime clock.
 * No text/audio is retained. VAD-frame time is estimated from sample position at
 * a blocking read's return; neither that nor AudioTrack.play() is speaker acoustics.
 */
internal class HandsFreeTurnLatency(
    val turnId:String=UUID.randomUUID().toString(),
    private val clock:()->Long={now()},
    private val kind:String?=null,
    private val markLimit:Int=36
) {
    private val points=linkedMapOf<String,Long>()
    private val refusedMarks=linkedSetOf<String>()
    private var wake:Pair<String,Long>?=null
    private var endpointElapsedMs:Long?=null
    private var transcriptionId:String?=null
    private var speechId:String?=null
    private val speechRequests=linkedSetOf<String>()
    private var firstUsefulFrame:Long?=null
    private var sttRoute:String?=null
    private var sttRouteReason:String?=null
    private var sttSkip:String?=null
    private var sttProviderRoute:String?=null
    private val connections=linkedMapOf<String,Pair<Boolean,String>>()
    private var serverStageTimings:JSONArray?=null
    @Synchronized fun mark(name:String){markAt(name,clock())}
    /** Server stage timings of the turn; a malformed list is dropped whole and never fails the turn. */
    @Synchronized fun serverStages(stages:JSONArray?){serverStageTimings=validServerStages(stages)}
    /** First decision wins. Route and reason are closed tokens; see HandsFreeSttTelemetry. */
    @Synchronized fun sttRouted(route:String,reason:String?=null){if(sttRoute==null){sttRoute=route;sttRouteReason=reason}}
    @Synchronized fun sttSkipped(reason:String){if(sttSkip==null)sttSkip=reason}
    @Synchronized fun sttSkipReason():String?=sttSkip
    @Synchronized fun sttProvider(header:String?){if(sttProviderRoute==null)sttProviderRoute=HandsFreeSttTelemetry.providerRoute(header)}
    /** Recorded once per stage: the first request of the stage, from the per-request event listener. */
    @Synchronized fun connection(stage:String,reused:Boolean,protocol:okhttp3.Protocol){if(!connections.containsKey(stage))connections[stage]=reused to HandsFreeSttTelemetry.protocol(protocol)}
    // Default 36: a played single-segment turn marks about 35 distinct points (counted from the call sites, not measured).
    @Synchronized fun markAt(name:String,at:Long){
        if(points.containsKey(name))return
        if(points.size<markLimit)points[name]=at else refusedMarks.add(name)
    }
    /** Set only for the turn of a granted wake activation; the decision is on the same elapsed-realtime clock as endpointElapsed. */
    @Synchronized fun wakeActivation(wakeId:String,decisionElapsedMs:Long){wake=wakeId to decisionElapsedMs}
    /** Read only for a turn with a wake activation, right after its endpoint mark. */
    @Synchronized fun endpointElapsed(elapsedMs:()->Long){if(wake!=null)endpointElapsedMs=elapsedMs()}
    @Synchronized fun transcription(id:String){transcriptionId=id}
    @Synchronized fun speech(id:String){if(speechId==null)speechId=id;if(speechRequests.size<128)speechRequests.add(id)}
    @Synchronized fun usefulFrame(index:Long){if(firstUsefulFrame==null)firstUsefulFrame=index}
    @Synchronized fun durations():Map<String,Long> {
        val result=linkedMapOf<String,Long>()
        fun span(name:String,start:String,end:String) {
            val a=points[start]?:return;val b=points[end]?:return
            if(b>=a)result[name]=b-a
        }
        span("vad_endpoint_estimate","last_vad_active_frame_estimated","endpoint_completed")
        span("wav_prepare","wav_prepare_started","wav_ready")
        span("stt_multipart_prepare","stt_multipart_started","stt_request_started")
        span("stt_upload","stt_upload_started","stt_upload_completed")
        span("stt_wait_response","stt_upload_completed","stt_response_received")
        span("stt_commit_residual","stt_commit_requested","stt_response_received")
        span("first_final_segment","chat_request_started","first_final_segment_received")
        span("chat_client","chat_request_started","chat_response_received")
        for(point in listOf("first_byte","first_pcm_available","first_useful_pcm_available","first_useful_pcm_delivered"))
            span("tts_$point","tts_request_started","tts_$point")
        span("vad_frame_to_first_useful_pcm_delivered_estimate","last_vad_active_frame_estimated","tts_first_useful_pcm_delivered")
        span("endpoint_to_first_useful_pcm_delivered","endpoint_completed","tts_first_useful_pcm_delivered")
        span("player_play_to_drained","player_play_called","player_drained")
        span("playback_handover","playback_prepare_started","player_play_called")
        span("playback_processing_retire","playback_prepare_started","playback_processing_retired")
        span("playback_mode_switch","playback_processing_retired","playback_mode_ready")
        span("playback_route_open","playback_mode_ready","playback_route_ready")
        span("playback_device_open","playback_route_ready","playback_device_ready")
        span("playback_ready_to_play","playback_device_ready","player_play_called")
        return result
    }
    @Synchronized fun report(outcome:String,includeMilestones:Boolean=true):JSONObject {
        val origin=points["endpoint_completed"]?:points.values.firstOrNull()?:clock()
        val relative=JSONObject();for((name,at) in points)relative.put(name,at-origin)
        val result=JSONObject().put("turnId",turnId).put("transcriptionRequestId",transcriptionId?:JSONObject.NULL)
            .put("speechRequestId",speechId?:JSONObject.NULL).put("speechRequestCount",speechRequests.size).put("outcome",outcome)
            .put("clock","process-local System.nanoTime; milliseconds relative to endpoint")
            .put("vadFrameEstimate","last active frame sample position mapped to blocking capture read return; capture buffering/scheduling uncertainty remains")
            .put("speakerAcousticsMeasured",false).put("firstUsefulPcmThreshold",64)
            .put("firstUsefulPcmFrame",firstUsefulFrame?:JSONObject.NULL)
            .put("detailProfiling",includeMilestones).put("durationsMs",JSONObject(durations()))
            .put("turnKind",HandsFreeTurnKind.token(kind))
        // Absent route means the turn ended before any transcription decision (cancelled or interrupted).
        val route=sttRoute?:"interrupted"
        result.put("sttRoute",route)
            .put("sttRouteReason",if(route=="realtime")JSONObject.NULL else HandsFreeSttTelemetry.reason(sttRouteReason?:"not_transcribed"))
            .put("sttProviderRoute",sttProviderRoute?:JSONObject.NULL)
        for(stage in listOf("stt","chat","tts")) {
            val seen=connections[stage]
            result.put("${stage}ConnectionReused",seen?.first?:JSONObject.NULL).put("${stage}Protocol",seen?.second?:JSONObject.NULL)
        }
        if(includeMilestones)result.put("milestonesFromEndpointMs",relative).put("speechRequestIds",JSONArray(speechRequests.toList()))
        wake?.let{(id,decision)->
            result.put("wakeId",id)
            endpointElapsedMs?.let{result.put("wakeDecisionToEndpointMs",it-decision)}
        }
        if(refusedMarks.isNotEmpty())result.put("marksDropped",refusedMarks.size)
        serverStageTimings?.let{result.put("serverStages",it)}
        return result
    }
    companion object {
        fun now()=System.nanoTime()/1_000_000L
        private val stageName=Regex("^[a-z][a-z_.]{0,47}$")
        private fun wholeNumber(stage:JSONObject,key:String,range:LongRange):Long? {
            val value=when(val raw=stage.opt(key)){is Int->raw.toLong();is Long->raw;else->return null}
            return value.takeIf{it in range}
        }
        /** All or nothing. Returns a fresh copy holding only the documented keys; never throws. */
        internal fun validServerStages(stages:JSONArray?):JSONArray? {
            try {
                if(stages==null || stages.length()>64) return null
                val out=JSONArray();val names=HashSet<String>()
                for(index in 0 until stages.length()) {
                    val stage=stages.optJSONObject(index)?:return null
                    val name=stage.opt("stage") as? String ?: return null
                    if(!stageName.matches(name) || !names.add(name)) return null
                    val endMs=wholeNumber(stage,"endMs",0L..600000L)?:return null
                    val totalMs=wholeNumber(stage,"totalMs",0L..600000L)?:return null
                    val n=wholeNumber(stage,"n",1L..1000000L)?:return null
                    val copy=JSONObject().put("stage",name).put("endMs",endMs).put("totalMs",totalMs).put("n",n)
                    if(stage.has("count")) copy.put("count",wholeNumber(stage,"count",0L..Long.MAX_VALUE)?:return null)
                    out.put(copy)
                }
                return out
            } catch(_:Exception) {
                return null
            }
        }
    }
}

/** How a turn started; the creation path passes one token. Absent or unlisted reports unknown. */
internal object HandsFreeTurnKind {
    val kinds=setOf("after_cue","continuation","assistant_activation","barge_in")
    fun token(kind:String?):String = kind?.takeIf{it in kinds} ?: "unknown"
    /** Wake-word path: a continuation has no wake word or cue; the assistant path is activateFromAssistant. */
    fun activation(continuation:Boolean,assistantActivation:Boolean):String = when {
        continuation -> "continuation"
        assistantActivation -> "assistant_activation"
        else -> "after_cue"
    }
}

/** Closed tokens only: raw causes, header values and transcript text never reach turn telemetry. */
internal object HandsFreeSttTelemetry {
    val reasons=setOf("speech_floor","capture_unavailable","prepared_interruption","pending_overflow","audio_limit",
        "empty_capture","commit_failed","server_error","protocol_error","socket_failure","socket_closed","final_timeout",
        "not_committed","closed","identity_unavailable","cancelled","not_transcribed","other")
    fun reason(cause:String):String = if(cause in reasons) cause else "other"
    /** An absent or unrecognized X-Aegis-Stt-Route header is unknown; its raw value is never kept. */
    fun providerRoute(header:String?):String = if(header=="primary"||header=="fallback") header else "unknown"
    fun protocol(value:okhttp3.Protocol):String = when(value) {
        okhttp3.Protocol.HTTP_1_1 -> "http/1.1"
        okhttp3.Protocol.HTTP_2 -> "h2"
        else -> "other"
    }
}
