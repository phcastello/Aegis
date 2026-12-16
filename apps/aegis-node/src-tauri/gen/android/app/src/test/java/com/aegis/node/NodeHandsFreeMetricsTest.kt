package com.aegis.node

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.time.ZoneId
import java.time.ZonedDateTime

class NodeHandsFreeMetricsTest {
    @Test fun wakeTimelineKeepsBuildAndLateFeedbackTogetherWhenIdentityCatalogIsFull() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{1200L},{wall},{ZoneId.of("America/Sao_Paulo")})
        repeat(64) { metrics.identity("test","old-$it",true,true,true) }
        metrics.identity("current","10000011",true,true,true)
        assertEquals("unknown_overflow",metrics.identityToken())
        val trace=HandsFreeWakeLatency(900L,3200,2400,wall)
        trace.mark("candidate_read_started",750L)
        trace.mark("candidate_read_returned",950L)
        trace.mark("cue_enqueued",1100L)
        metrics.retainWakeActivation(trace,"activation_requested")
        trace.mark("panel_first_draw",1150L)
        trace.mark("panel_first_draw",1190L)
        trace.cueFinished("completed",1100L,1160L,1180L,1200L)
        val activation=JSONObject(metrics.export()).getJSONArray("wakeActivations").getJSONObject(0)
        assertEquals("current",activation.getString("appVersion"))
        assertEquals("10000011",activation.getString("build"))
        assertEquals(2400,activation.getInt("candidateOffsetSamples"))
        assertEquals("activation_requested",activation.getString("outcome"))
        assertEquals("completed",activation.getString("cueResult"))
        val offsets=activation.getJSONObject("offsetsMs")
        assertEquals(-150L,offsets.getLong("candidate_read_started"))
        assertEquals(250L,offsets.getLong("panel_first_draw"))
        assertEquals(200L,offsets.getLong("cue_worker_started"))
        assertEquals(280L,offsets.getLong("cue_first_head_observed"))
        assertFalse(offsets.has("verification_finished"))
        assertFalse(activation.has("coordinator"))
    }

    @Test fun wakeTimelineIsBoundedAndRestoredWithoutReattributingPriorBuilds() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        var saved=""
        val original=HandsFreeMetrics(null,{saved=it},{1200L},{wall},{ZoneId.of("America/Sao_Paulo")})
        original.identity("test","1",true,true,true)
        repeat(50) { index ->
            original.retainWakeActivation(HandsFreeWakeLatency(900L,3200,index,wall),"suppressed")
        }
        val before=JSONObject(original.export()).getJSONArray("wakeActivations")
        assertEquals(24,before.length())
        assertEquals(26,before.getJSONObject(0).getInt("candidateOffsetSamples"))
        val restarted=HandsFreeMetrics(saved,{},{1201L},{wall},{ZoneId.of("America/Sao_Paulo")})
        restarted.identity("test","2",true,true,true)
        restarted.retainWakeActivation(HandsFreeWakeLatency(1201L,3200,2500,wall),"timed_out")
        val after=JSONObject(restarted.export()).getJSONArray("wakeActivations")
        assertEquals(24,after.length())
        assertEquals(27,after.getJSONObject(0).getInt("candidateOffsetSamples"))
        assertEquals("1",after.getJSONObject(22).getString("build"))
        val newest=after.getJSONObject(23)
        assertEquals("2",newest.getString("build"))
        assertEquals("timed_out",newest.getString("outcome"))
        assertFalse(newest.has("cueResult"))
        assertEquals(0,newest.getJSONObject("offsetsMs").length())
    }

    @Test fun prefetchCannotReplaceTheFirstSpeechCorrelationAndDetailedIdsRemainBounded() {
        val trace=HandsFreeTurnLatency()
        trace.speech("first");trace.speech("second")
        assertEquals("first",trace.report("played").getString("speechRequestId"))
        assertEquals(2,trace.report("played").getInt("speechRequestCount"))
        repeat(200){trace.speech("segment-$it")}
        assertEquals(128,trace.report("played").getJSONArray("speechRequestIds").length())
        assertFalse(trace.report("played",includeMilestones=false).has("speechRequestIds"))
    }

    @Test fun turnKindIsAClosedTokenAndAnUnkindedTraceReportsUnknown() {
        assertEquals(setOf("after_cue","continuation","assistant_activation","barge_in"),HandsFreeTurnKind.kinds)
        assertEquals("unknown",HandsFreeTurnLatency().report("played").getString("turnKind"))
        assertEquals("unknown",HandsFreeTurnLatency(kind="wake_word").report("played").getString("turnKind"))
        assertEquals("continuation",HandsFreeTurnLatency(kind="continuation").report("played").getString("turnKind"))
        assertEquals("continuation",HandsFreeTurnKind.activation(continuation=true,assistantActivation=false))
        assertEquals("assistant_activation",HandsFreeTurnKind.activation(continuation=false,assistantActivation=true))
        assertEquals("after_cue",HandsFreeTurnKind.activation(continuation=false,assistantActivation=false))
        assertEquals("played",HandsFreeTurnLatency(kind="after_cue").report("played").getString("outcome"))
    }

    private val zone=ZoneId.of("America/Sao_Paulo")
    @Test fun turnLatencyIncludesEndpointingAndKeepsClockAndAcousticLimitsExplicit() {
        var mono=1000L
        val trace=HandsFreeTurnLatency(clock={mono})
        trace.markAt("last_vad_active_frame_estimated",200)
        trace.mark("endpoint_completed");trace.mark("wav_prepare_started")
        mono=1003;trace.mark("wav_ready")
        mono=3500;trace.mark("tts_request_started")
        mono=3600;trace.mark("tts_first_byte");trace.mark("tts_first_pcm_available")
        mono=3700;trace.mark("tts_first_useful_pcm_available");trace.usefulFrame(2400)
        mono=3708;trace.mark("tts_first_useful_pcm_delivered")
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone},detailedTurnLatency=true)
        metrics.identity("test","1",true,true,true);val identity=metrics.identityToken()
        metrics.configure(true,true)
        metrics.turnLatency(trace,"played",identity)
        val report=JSONObject(metrics.export())
        val day=report.getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(3508,day.getLong("vad_frame_to_first_useful_pcm_delivered_estimateMs"))
        assertEquals(800,day.getLong("vad_endpoint_estimateMs"));assertEquals(3,day.getLong("wav_prepareMs"))
        assertEquals(1,day.getLong("vad_frame_to_first_useful_pcm_delivered_estimateCount"))
        assertEquals(3508,day.getJSONObject("byIdentity").getJSONObject(identity!!).getLong("vad_frame_to_first_useful_pcm_delivered_estimateMs"))
        val events=report.getJSONArray("events")
        val details=(0 until events.length()).map{events.getJSONObject(it)}.single{it.getString("name")=="turn_latency"}.getJSONObject("details")
        assertEquals(-800,details.getJSONObject("milestonesFromEndpointMs").getLong("last_vad_active_frame_estimated"))
        assertFalse(details.getBoolean("speakerAcousticsMeasured"));assertEquals(64,details.getInt("firstUsefulPcmThreshold"))
        assertEquals(2400,details.getLong("firstUsefulPcmFrame"))
    }
    @Test fun silenceOrFailedDeliveryCannotProduceTheUsefulLatencyMetric() {
        val trace=HandsFreeTurnLatency(clock={1000L})
        trace.markAt("last_vad_active_frame_estimated",200);trace.mark("endpoint_completed")
        trace.mark("tts_first_byte");trace.mark("tts_first_pcm_available")
        assertFalse(trace.durations().containsKey("vad_frame_to_first_useful_pcm_delivered_estimate"))
        trace.mark("tts_first_useful_pcm_available")
        assertFalse(trace.durations().containsKey("vad_frame_to_first_useful_pcm_delivered_estimate"))
        assertTrue(trace.report("cancelled").isNull("firstUsefulPcmFrame"))
    }
    @Test fun playbackHandoverSplitsAndSurvivesTheTurnPointCap() {
        val trace=HandsFreeTurnLatency(clock={0L})
        repeat(30){trace.markAt("filler_$it",it.toLong())}
        trace.markAt("playback_prepare_started",100);trace.markAt("playback_processing_retired",110)
        trace.markAt("playback_mode_ready",150);trace.markAt("playback_route_ready",170)
        trace.markAt("playback_device_ready",180);trace.markAt("player_play_called",200)
        val d=trace.durations()
        assertEquals(100L,d["playback_handover"]);assertEquals(10L,d["playback_processing_retire"])
        assertEquals(40L,d["playback_mode_switch"]);assertEquals(20L,d["playback_route_open"])
        assertEquals(10L,d["playback_device_open"]);assertEquals(20L,d["playback_ready_to_play"])
    }
    @Test fun playbackDurationsNeedBothEndsAndForwardOrder() {
        val missing=HandsFreeTurnLatency(clock={0L})
        missing.markAt("playback_prepare_started",100);missing.markAt("playback_processing_retired",110)
        assertEquals(10L,missing.durations()["playback_processing_retire"])
        assertFalse(missing.durations().containsKey("playback_handover"))
        val reversed=HandsFreeTurnLatency(clock={0L})
        reversed.markAt("playback_processing_retired",100);reversed.markAt("playback_mode_ready",90)
        assertFalse(reversed.durations().containsKey("playback_mode_switch"))
    }
    @Test fun beepStagesAreExportedInTheWakeTimeline() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{1200L},{wall},{zone})
        val trace=HandsFreeWakeLatency(900L,3200,2400,wall)
        trace.mark("cue_enqueued",1000L);trace.mark("cue_track_built",1010L);trace.mark("cue_pcm_written",1020L)
        trace.cueFinished("completed",1005L,1030L,1040L,1100L)
        metrics.retainWakeActivation(trace,"activation_requested")
        val offsets=JSONObject(metrics.export()).getJSONArray("wakeActivations").getJSONObject(0).getJSONObject("offsetsMs")
        assertEquals(100L,offsets.getLong("cue_enqueued"));assertEquals(110L,offsets.getLong("cue_track_built"))
        assertEquals(120L,offsets.getLong("cue_pcm_written"));assertEquals(140L,offsets.getLong("cue_first_head_observed"))
    }
    @Test fun cueFirstFramePresentationIsAnOptionalEstimateRelativeToThePlayInstant() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{1200L},{wall},{zone})
        val present=HandsFreeWakeLatency(900L,3200,2400,wall)
        present.cueFinished("completed",1005L,1030L,1040L,1100L,1055L)
        metrics.retainWakeActivation(present,"activation_requested")
        val absent=HandsFreeWakeLatency(900L,3200,2400,wall)
        absent.cueFinished("completed",1005L,1030L,1040L,1100L)
        metrics.retainWakeActivation(absent,"activation_requested")
        val activations=JSONObject(metrics.export()).getJSONArray("wakeActivations")
        assertEquals(155L,activations.getJSONObject(0).getJSONObject("offsetsMs").getLong("cue_first_frame_presented_estimate"))
        assertFalse(activations.getJSONObject(1).getJSONObject("offsetsMs").has("cue_first_frame_presented_estimate"))
        assertFalse(activations.getJSONObject(1).has("capture"))
    }
    @Test fun captureAgeArithmeticKeepsNegativeValuesUnclamped() {
        assertEquals(480L,HandsFreeCaptureAge.framesAheadOfRead(16480L,16000L))
        assertEquals(-320L,HandsFreeCaptureAge.framesAheadOfRead(15680L,16000L))
        // Timestamp 50 ms old at now; 12 ms passed between read return and now, so 38 ms at the read return.
        assertEquals(38L,HandsFreeCaptureAge.ageAtReadReturnMs(1_050_000_000L,1_000_000_000L,5012L,5000L))
        // A timestamp newer than the read is impossible and must stay negative.
        assertEquals(-7L,HandsFreeCaptureAge.ageAtReadReturnMs(1_000_000_000L,1_007_000_000L,5000L,5000L))
    }
    @Test fun captureObjectIsReportedOnlyWhenRecordedAndKeepsItsValues() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{1200L},{wall},{zone})
        val recorded=HandsFreeWakeLatency(900L,3200,2400,wall)
        recorded.capture(-320L,-7L)
        recorded.cueFinished("completed",1005L,1030L,1040L,1100L)
        metrics.retainWakeActivation(recorded,"activation_requested")
        val plain=HandsFreeWakeLatency(900L,3200,2400,wall)
        plain.cueFinished("completed",1005L,1030L,1040L,1100L)
        metrics.retainWakeActivation(plain,"activation_requested")
        val activations=JSONObject(metrics.export()).getJSONArray("wakeActivations")
        val capture=activations.getJSONObject(0).getJSONObject("capture")
        assertEquals(-7L,capture.getLong("timestampAgeAtReadReturnMs"))
        assertEquals(-320L,capture.getLong("framesAheadOfRead"))
        assertFalse(activations.getJSONObject(1).has("capture"))
    }
    @Test fun detailedTurnProfilingIsDisabledByDefaultButUsefulDurationRemains() {
        val trace=HandsFreeTurnLatency(clock={1000L})
        trace.markAt("last_vad_active_frame_estimated",200);trace.mark("endpoint_completed")
        trace.markAt("tts_first_useful_pcm_delivered",1500)
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone})
        metrics.turnLatency(trace,"played",null)
        val report=JSONObject(metrics.export());val events=report.getJSONArray("events")
        val details=(0 until events.length()).map{events.getJSONObject(it)}.single{it.getString("name")=="turn_latency"}.getJSONObject("details")
        assertFalse(details.getBoolean("detailProfiling"));assertFalse(details.has("milestonesFromEndpointMs"))
        assertEquals(trace.turnId,details.getString("turnId"))
        assertEquals(1300,details.getJSONObject("durationsMs").getLong("vad_frame_to_first_useful_pcm_delivered_estimate"))
    }
    @Test fun restartDoesNotBackfillConfirmedOrRequestedAvailability() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-10-31T12:00:00-03:00").toInstant().toEpochMilli();var saved=""
        val first=HandsFreeMetrics(null,{saved=it},{elapsed},{wall},{zone})
        first.enabled(true);first.capture(1000,1000,true,true,false)
        elapsed=60000;wall+=60000;first.tick()
        val restarted=HandsFreeMetrics(saved,{saved=it},{0L},{wall+3600000},{zone})
        restarted.enabled(true)
        val summary=JSONObject(restarted.export());val day=summary.getJSONObject("days").getJSONObject("2026-10-31")
        assertEquals(60000,day.getLong("requestedMs"));assertEquals(1000,day.getLong("captureConfirmedMs"))
        assertTrue(summary.getJSONArray("events").toString().contains("process_restart_unknown_interval"))
    }
    @Test fun monotonicDurationSplitsAtLocalMidnightWithoutCompletingMissingHours() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-10-31T23:59:59-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{elapsed},{wall},{zone});metrics.enabled(true)
        elapsed=2000;wall+=2000
        val days=JSONObject(metrics.export()).getJSONObject("days")
        assertEquals(1000,days.getJSONObject("2026-10-31").getLong("requestedMs"))
        assertEquals(1000,days.getJSONObject("2026-11-01").getLong("requestedMs"))
    }
    @Test fun clockJumpDoesNotCreateListeningTimeAndEventBufferRemainsLive() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{elapsed},{wall},{zone});metrics.enabled(true)
        elapsed=1000;wall+=86400000;metrics.tick()
        repeat(300){metrics.event("test_event")};metrics.event("last_event")
        val summary=JSONObject(metrics.export());val events=summary.getJSONArray("events")
        assertEquals(128,events.length());assertEquals("last_event",events.getJSONObject(127).getString("name"))
        val days=summary.getJSONObject("days");var requested=0L
        for(key in days.keys())requested+=days.getJSONObject(key).optLong("requestedMs")
        assertEquals(1000,requested)
    }
    @Test fun captureUsesOneObservationAcrossMidnightAndKeepsIdentityAttribution() {
        var wall=ZonedDateTime.parse("2026-10-31T23:59:59.999-03:00").toInstant().toEpochMilli()
        var clockReads=0
        val metrics=HandsFreeMetrics(null,{},{0L},{clockReads++;wall},{zone})
        metrics.identity("test","1",true,true,true)
        val firstIdentity=metrics.identityToken()!!
        clockReads=0
        metrics.capture(200,190,true,true,false)
        assertEquals(1,clockReads)
        wall+=1
        metrics.identity("test","2",true,true,true)
        val secondIdentity=metrics.identityToken()!!
        clockReads=0
        metrics.capture(300,280,false,false,true)
        assertEquals(1,clockReads)
        val days=JSONObject(metrics.export()).getJSONObject("days")
        val before=days.getJSONObject("2026-10-31")
        val after=days.getJSONObject("2026-11-01")
        for(bucket in listOf(before,before.getJSONObject("byIdentity").getJSONObject(firstIdentity))) {
            assertEquals(200,bucket.getLong("captureAudioMs"))
            for(key in listOf("captureConfirmedMs","detectionConfirmedMs","captureLockedConfirmedMs","captureScreenOffConfirmedMs"))
                assertEquals(190,bucket.getLong(key))
        }
        for(bucket in listOf(after,after.getJSONObject("byIdentity").getJSONObject(secondIdentity))) {
            assertEquals(300,bucket.getLong("captureAudioMs"));assertEquals(280,bucket.getLong("captureConfirmedMs"))
            assertFalse(bucket.has("detectionConfirmedMs"));assertFalse(bucket.has("captureLockedConfirmedMs"))
            assertFalse(bucket.has("captureScreenOffConfirmedMs"))
        }
        assertFalse(before.getJSONObject("byIdentity").has(secondIdentity))
        assertFalse(after.getJSONObject("byIdentity").has(firstIdentity))
    }

    @Test fun sampledDetectorWorkSurvivesPersistenceAndDoesNotMoveBetweenIdentities() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        var saved=""
        val metrics=HandsFreeMetrics(null,{saved=it},{0L},{wall},{zone})
        metrics.identity("test","1",true,true,true)
        val first=metrics.identityToken()!!
        metrics.detectorProfile(3200,4_000_000,3_000_000)
        metrics.identity("test","2",true,true,true)
        val second=metrics.identityToken()!!
        metrics.detectorProfile(1600,2_500_000,2_000_000)
        val report=JSONObject(metrics.export())
        val total=report.getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(2,total.getLong("detectorProfileSamples"))
        assertEquals(4800,total.getLong("detectorProfileInputSamples"))
        assertEquals(6_500_000,total.getLong("detectorProfileWallNanos"))
        assertEquals(5_000_000,total.getLong("detectorProfileThreadCpuNanos"))
        val by=total.getJSONObject("byIdentity")
        assertEquals(3200,by.getJSONObject(first).getLong("detectorProfileInputSamples"))
        assertEquals(3_000_000,by.getJSONObject(first).getLong("detectorProfileThreadCpuNanos"))
        assertEquals(1600,by.getJSONObject(second).getLong("detectorProfileInputSamples"))
        assertEquals(2_000_000,by.getJSONObject(second).getLong("detectorProfileThreadCpuNanos"))
        for(id in listOf(first,second)) {
            val config=report.getJSONObject("identities").getJSONObject(id).getJSONObject("config")
            assertEquals("thread-cpu-sample-5s-v1",config.getString("detectorProfiling"))
            assertEquals(5000,config.getLong("detectorProfileIntervalMs"))
        }
        val restored=JSONObject(HandsFreeMetrics(saved,{},{0L},{wall},{zone}).export())
        val restoredDay=restored.getJSONObject("days").getJSONObject("2026-11-01")
        for(key in listOf("detectorProfileSamples","detectorProfileInputSamples","detectorProfileWallNanos","detectorProfileThreadCpuNanos"))
            assertEquals(total.getLong(key),restoredDay.getLong(key))
        assertEquals(3_000_000,restoredDay.getJSONObject("byIdentity").getJSONObject(first).getLong("detectorProfileThreadCpuNanos"))
    }
    @Test fun unavailableDetectorClocksAndEmptyInputDoNotInventMeasurements() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone})
        metrics.detectorProfile(0,10,10);metrics.detectorProfile(-1,10,10)
        metrics.detectorProfile(3200,-1,10);metrics.detectorProfile(3200,10,-1)
        val day=JSONObject(metrics.export()).getJSONObject("days").optJSONObject("2026-11-01")
        assertTrue(day==null || !day.has("detectorProfileSamples"))
        // A valid measured zero is distinct from an unavailable clock.
        metrics.detectorProfile(3200,0,0)
        val valid=JSONObject(metrics.export()).getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(1,valid.getLong("detectorProfileSamples"))
        assertEquals(0,valid.getLong("detectorProfileThreadCpuNanos"))
    }

    @Test fun receivedAudioWhileProcessingIsNotReportedAsDetection() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone});metrics.enabled(true)
        metrics.capture(200,190,false,true,false)
        val day=JSONObject(metrics.export()).getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(190,day.getLong("captureConfirmedMs"));assertEquals(0,day.optLong("detectionConfirmedMs"))
        assertEquals(190,day.getLong("captureScreenOffConfirmedMs"))
    }
    @Test fun completedDaysKeepObservedBatteryRangesAndChargingSamples() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{elapsed},{wall},{zone})
        metrics.device(true,false,80,false)
        elapsed+=1000;wall+=1000;metrics.device(true,false,70,true)
        elapsed+=86400000;wall+=86400000;metrics.device(false,true,90,true)
        val days=JSONObject(metrics.export()).getJSONObject("days")
        val first=days.getJSONObject("2026-11-01")
        assertEquals(80,first.getInt("batteryFirstPercent"));assertEquals(70,first.getInt("batteryLastPercent"))
        assertEquals(70,first.getInt("batteryMinPercent"));assertEquals(80,first.getInt("batteryMaxPercent"))
        assertEquals(2,first.getInt("batterySamples"));assertEquals(1,first.getInt("chargingTransitions"))
        assertEquals(1,first.getInt("chargingSamples"));assertEquals(1,first.getInt("notChargingSamples"))
        assertEquals(90,days.getJSONObject("2026-11-02").getInt("batteryFirstPercent"))
    }
    @Test fun unknownBatteryAndChargeStateDoNotInventObservations() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone})
        metrics.device(false,true,null,null);metrics.device(false,true,-1,null)
        val d=JSONObject(metrics.export()).getJSONObject("days").getJSONObject("2026-11-01")
        assertFalse(d.has("batteryFirstPercent"));assertFalse(d.has("chargingSamples"));assertFalse(d.has("chargingLast"))
    }
    @Test fun timezoneChangeInvalidatesDayCacheAndRecordsBothOffsets() {
        var elapsed=0L;val wall=ZonedDateTime.parse("2026-11-01T23:30:00-03:00").toInstant().toEpochMilli()
        var currentZone=zone
        val metrics=HandsFreeMetrics(null,{},{elapsed},{wall+elapsed},{currentZone})
        metrics.capture(200,200,true,false,true)
        currentZone=ZoneId.of("Asia/Tokyo");elapsed=1000;metrics.tick()
        metrics.capture(300,300,true,false,true)
        val summary=JSONObject(metrics.export());val days=summary.getJSONObject("days")
        assertEquals(200,days.getJSONObject("2026-11-01").getLong("captureConfirmedMs"))
        assertEquals(300,days.getJSONObject("2026-11-02").getLong("captureConfirmedMs"))
        assertEquals("Asia/Tokyo",summary.getString("timezone"))
        val events=summary.getJSONArray("events")
        val change=(0 until events.length()).map{events.getJSONObject(it)}.single{it.getString("name")=="timezone_changed"}
        assertEquals("America/Sao_Paulo",change.getJSONObject("details").getString("from"))
        assertEquals("Asia/Tokyo",change.getJSONObject("details").getString("to"))
    }
    @Test fun actualConfigurationTimelineSurvivesEventEvictionAndPreferenceRestoration() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli();var saved=""
        val first=HandsFreeMetrics(null,{saved=it},{elapsed},{wall},{zone})
        first.restoreRequested(true,false)
        first.configure(true,false) // Same preference and mode are not a user change.
        elapsed+=1000;wall+=1000;first.configure(true,true) // Diagnostic only, no fake enable.
        elapsed+=1000;wall+=1000;first.configure(false,true)
        repeat(200){first.event("session_event")}
        val before=JSONObject(first.export());val day=before.getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(2,day.getInt("configurationChanges"));assertEquals(2,day.getJSONArray("configurationTransitions").length())
        assertTrue(day.getJSONArray("configurationTransitions").getJSONObject(0).getBoolean("diagnostic"))
        assertTrue(day.getJSONArray("configurationTransitions").getJSONObject(0).getBoolean("enabled"))
        assertFalse(day.getJSONArray("configurationTransitions").getJSONObject(1).getBoolean("enabled"))
        assertTrue(before.getBoolean("diagnostic"));assertFalse(before.getBoolean("requestedEnabled"))
        val restarted=HandsFreeMetrics(saved,{saved=it},{0L},{wall+3600000},{zone})
        restarted.restoreRequested(false,true)
        val after=JSONObject(restarted.export())
        assertEquals(2,after.getJSONObject("days").getJSONObject("2026-11-01").getInt("configurationChanges"))
        val events=after.getJSONArray("events")
        assertEquals("configuration_restored",events.getJSONObject(events.length()-1).getString("name"))
        assertEquals(2000,after.getJSONObject("days").getJSONObject("2026-11-01").getLong("requestedMs"))
    }
    @Test fun excessiveConfigurationChangesRemainBoundedAndReportDroppedTimestamps() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone});metrics.restoreRequested(false,false)
        repeat(70){metrics.configure(it%2==0,false)}
        val d=JSONObject(metrics.export()).getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(70,d.getInt("configurationChanges"));assertEquals(64,d.getJSONArray("configurationTransitions").length())
        assertEquals(6,d.getInt("configurationTransitionsDropped"));assertTrue(d.has("configurationFirstChangedAt"));assertTrue(d.has("configurationLastChangedAt"))
    }
    @Test fun legacyDaysSurviveUpgradeWithoutBeingRelabelledAsTheNewBuild() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli();var saved=""
        val legacy=JSONObject().put("schema",1).put("appVersion","0.8.0-unstable.2").put("build","8000002")
            .put("days",JSONObject().put("2026-10-31",JSONObject().put("requestedMs",9000).put("captureConfirmedMs",0))
                .put("2026-11-01",JSONObject().put("captureConfirmedMs",100)))
        val metrics=HandsFreeMetrics(legacy.toString(),{saved=it},{elapsed},{wall},{zone})
        metrics.restoreRequested(true,false);metrics.identity("0.8.0-unstable.3","8000003",false,false,false)
        metrics.capture(200,200,true,false,true);elapsed+=1000;wall+=1000
        val summary=JSONObject(metrics.export());val days=summary.getJSONObject("days")
        assertEquals(2,summary.getInt("schema"))
        assertEquals(9000,days.getJSONObject("2026-10-31").getLong("requestedMs"))
        assertEquals(0,days.getJSONObject("2026-10-31").getJSONObject("unattributedBeforeSchema2").getLong("captureConfirmedMs"))
        val today=days.getJSONObject("2026-11-01")
        assertEquals(300,today.getLong("captureConfirmedMs"))
        assertEquals(100,today.getJSONObject("unattributedBeforeSchema2").getLong("captureConfirmedMs"))
        val id=summary.getString("currentIdentityId")
        assertEquals(200,today.getJSONObject("byIdentity").getJSONObject(id).getLong("captureConfirmedMs"))
        assertEquals("8000003",summary.getJSONObject("identities").getJSONObject(id).getString("build"))
        val restarted=HandsFreeMetrics(saved,{},{0L},{wall+3600000},{zone})
        restarted.restoreRequested(true,false)
        assertFalse(JSONObject(restarted.export()).has("currentIdentityId"))
    }
    @Test fun sameDayBuildModelAndModeChangesSplitCountersAndElapsedPeriods() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{elapsed},{wall},{zone});metrics.restoreRequested(true,false)
        metrics.identity("0.8.0-unstable.3","8000003",true,true,true,
            modelVersion=HandsFreeModel.BASELINE.version,modelSha256=HandsFreeModel.BASELINE.sha256)
        metrics.capture(200,200,true,true,false);elapsed+=1000;wall+=1000
        metrics.identity("0.8.0-unstable.4","8000004",true,true,true,
            modelVersion=HandsFreeModel.BASELINE.version,modelSha256=HandsFreeModel.BASELINE.sha256)
        metrics.capture(300,300,true,true,false);elapsed+=2000;wall+=2000
        metrics.configure(true,true)
        metrics.capture(400,400,true,false,true);elapsed+=3000;wall+=3000
        metrics.identity("0.8.0-unstable.4","8000004",true,true,true,modelVersion="future-model",modelSha256="test-model-hash")
        metrics.add("activations");elapsed+=4000;wall+=4000
        val summary=JSONObject(metrics.export());val today=summary.getJSONObject("days").getJSONObject("2026-11-01")
        val by=today.getJSONObject("byIdentity");val ids=summary.getJSONObject("identities")
        assertEquals(900,today.getLong("captureConfirmedMs"));assertEquals(10000,today.getLong("requestedMs"))
        val periods=by.keys().asSequence().associate{it to by.getJSONObject(it)}
        assertEquals(4,ids.length())
        fun identity(build:String,diagnostic:Boolean,model:String="aegis-mww-fleurs-dev-2026-10-31") =
            ids.keys().asSequence().single{val item=ids.getJSONObject(it);item.getString("build")==build&&item.getBoolean("diagnostic")==diagnostic&&item.getString("modelVersion")==model}
        assertEquals(200,periods.getValue(identity("8000003",false)).getLong("captureConfirmedMs"))
        assertEquals(1000,periods.getValue(identity("8000003",false)).getLong("requestedMs"))
        assertEquals(300,periods.getValue(identity("8000004",false)).getLong("captureConfirmedMs"))
        assertEquals(2000,periods.getValue(identity("8000004",false)).getLong("requestedMs"))
        assertEquals(400,periods.getValue(identity("8000004",true)).getLong("captureConfirmedMs"))
        assertEquals(3000,periods.getValue(identity("8000004",true)).getLong("requestedMs"))
        assertEquals(4000,periods.getValue(identity("8000004",true,"future-model")).getLong("requestedMs"))
        assertEquals(4,summary.getJSONArray("identityBoundaries").length())
        metrics.identity("0.8.0-unstable.4","8000004",true,true,true,modelVersion="future-model",modelSha256="test-model-hash")
        assertEquals(4,JSONObject(metrics.export()).getJSONArray("identityBoundaries").length())
    }
    @Test fun realModelSwapAndRollbackKeepEarlierMetricsAttributedToTheirOwnWeights() {
        var elapsed=0L;var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        var saved=""
        val metrics=HandsFreeMetrics(null,{saved=it},{elapsed},{wall},{zone})
        metrics.restoreRequested(true,false)
        fun observe(model:HandsFreeModelIdentity)=metrics.identity("test","1",true,true,true,
            modelVersion=model.version,modelSha256=model.sha256)
        observe(HandsFreeModel.BASELINE);val old=metrics.identityToken()!!
        metrics.capture(100,100,true,false,true);elapsed+=1000;wall+=1000
        observe(HandsFreeModel.STRONG);val strong=metrics.identityToken()!!
        metrics.capture(200,200,true,false,true);metrics.add("activations");elapsed+=2000;wall+=2000
        observe(HandsFreeModel.BASELINE);metrics.capture(300,300,true,false,true)
        assertEquals(old,metrics.identityToken());assertNotEquals(old,strong)
        val summary=JSONObject(metrics.export());val day=summary.getJSONObject("days").getJSONObject("2026-11-01")
        val periods=day.getJSONObject("byIdentity");val identities=summary.getJSONObject("identities")
        assertEquals(400,periods.getJSONObject(old).getLong("captureConfirmedMs"))
        assertEquals(200,periods.getJSONObject(strong).getLong("captureConfirmedMs"))
        assertEquals(1,periods.getJSONObject(strong).getLong("activations"))
        assertEquals(HandsFreeModel.BASELINE.sha256,identities.getJSONObject(old).getString("modelSha256"))
        assertEquals(HandsFreeModel.STRONG.sha256,identities.getJSONObject(strong).getString("modelSha256"))
        val historicalStrong=identities.getJSONObject(strong).toString()
        val restored=HandsFreeMetrics(saved,{},{0L},{wall+1000},{zone})
        restored.identity("test","1",true,true,true,modelVersion=HandsFreeModel.BASELINE.version,modelSha256=HandsFreeModel.BASELINE.sha256)
        assertEquals(historicalStrong,JSONObject(restored.export()).getJSONObject("identities").getJSONObject(strong).toString())
    }
    @Test fun absentModelCannotBeMisreportedAsTheBaseline() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone})
        metrics.identity("test","1",false,false,false)
        val summary=JSONObject(metrics.export())
        assertTrue(summary.isNull("modelVersion"));assertTrue(summary.isNull("modelSha256"))
        val observed=summary.getJSONObject("identities").getJSONObject(summary.getString("currentIdentityId"))
        assertTrue(observed.isNull("modelVersion"));assertTrue(observed.isNull("modelSha256"))
    }
    @Test fun excessiveDistinctBuildsAreBoundedAndOverflowStaysExplicitlyUnknown() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone})
        repeat(70){metrics.identity("test.$it","$it",false,false,false);metrics.add("activations")}
        val summary=JSONObject(metrics.export())
        assertEquals(64,summary.getJSONObject("identities").length())
        assertEquals("unknown_overflow",summary.getString("currentIdentityId"))
        val day=summary.getJSONObject("days").getJSONObject("2026-11-01")
        assertEquals(70,day.getLong("activations"))
        assertEquals(6,day.getJSONObject("byIdentity").getJSONObject("unknown_overflow").getLong("activations"))
    }
    @Test fun lateTimingRetainsItsStartingConfigurationAndFirstAudioIsSeparateFromTotal() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{0L},{wall},{zone});metrics.restoreRequested(true,false)
        metrics.identity("0.8.0-unstable.3","8000003",true,true,true)
        val initial=metrics.identityToken()
        metrics.configure(true,true)
        metrics.timing("tts_first_audio",120,initial);metrics.timing("tts_total",2400,initial)
        metrics.addForIdentity("commands_transcribed",1,initial)
        val summary=JSONObject(metrics.export());val day=summary.getJSONObject("days").getJSONObject("2026-11-01")
        val by=day.getJSONObject("byIdentity");val before=by.getJSONObject(initial!!)
        assertEquals(120,before.getLong("tts_first_audioMs"));assertEquals(1,before.getLong("tts_first_audioCount"))
        assertEquals(2400,before.getLong("tts_totalMs"));assertEquals(1,before.getLong("commands_transcribed"))
        assertFalse(by.optJSONObject(summary.getString("currentIdentityId"))?.has("tts_totalMs")==true)
    }

    private fun stageAt(index:Int)=JSONObject().put("stage","${"abcdefghijklmnopqrstuvwxyz"[index/26]}${"abcdefghijklmnopqrstuvwxyz"[index%26]}")
        .put("endMs",1).put("totalMs",0).put("n",1)
    @Test fun serverStagesAreKeptWholeOnlyWhenEveryRuleHolds() {
        val valid=JSONArray("""[{"stage":"chat.enter","endMs":4,"totalMs":0,"n":1},{"stage":"tool","endMs":310,"totalMs":120,"n":2,"count":2}]""")
        assertEquals(valid.toString(),HandsFreeTurnLatency.validServerStages(valid)?.toString())
        assertNotNull(HandsFreeTurnLatency.validServerStages(JSONArray("""[{"stage":"a","endMs":600000,"totalMs":0,"n":1000000,"count":0}]""")))
        assertNotNull(HandsFreeTurnLatency.validServerStages(JSONArray()))
        val invalid=listOf(
            """[{"stage":"Chat.enter","endMs":4,"totalMs":0,"n":1}]""",
            """[{"stage":"","endMs":4,"totalMs":0,"n":1}]""",
            """[{"stage":"1tool","endMs":4,"totalMs":0,"n":1}]""",
            """[{"stage":"tool2","endMs":4,"totalMs":0,"n":1}]""",
            """[{"stage":"${"b".repeat(49)}","endMs":4,"totalMs":0,"n":1}]""",
            """[{"stage":7,"endMs":4,"totalMs":0,"n":1}]""",
            """[{"stage":"tool","endMs":-1,"totalMs":0,"n":1}]""",
            """[{"stage":"tool","endMs":600001,"totalMs":0,"n":1}]""",
            """[{"stage":"tool","endMs":"4","totalMs":0,"n":1}]""",
            """[{"stage":"tool","endMs":null,"totalMs":0,"n":1}]""",
            """[{"stage":"tool","endMs":4.5,"totalMs":0,"n":1}]""",
            """[{"stage":"tool","endMs":4,"totalMs":-1,"n":1}]""",
            """[{"stage":"tool","endMs":4,"totalMs":0}]""",
            """[{"stage":"tool","endMs":4,"totalMs":0,"n":0}]""",
            """[{"stage":"tool","endMs":4,"totalMs":0,"n":1000001}]""",
            """[{"stage":"tool","endMs":4,"totalMs":0,"n":1,"count":-1}]""",
            """[{"stage":"tool","endMs":4,"totalMs":0,"n":1,"count":"2"}]""",
            """[{"stage":"tool","endMs":4,"totalMs":0,"n":1},{"stage":"tool","endMs":5,"totalMs":0,"n":1}]""",
            """[4]"""
        )
        for(json in invalid) assertNull(json,HandsFreeTurnLatency.validServerStages(JSONArray(json)))
        assertNull(HandsFreeTurnLatency.validServerStages(null))
    }
    @Test fun serverStagesRejectAnOversizedListAsAWhole() {
        val sixtyFour=JSONArray();repeat(64){sixtyFour.put(stageAt(it))}
        assertEquals(64,HandsFreeTurnLatency.validServerStages(sixtyFour)?.length())
        sixtyFour.put(stageAt(64))
        assertNull(HandsFreeTurnLatency.validServerStages(sixtyFour))
    }
    @Test fun turnRecordExportsServerStagesOnlyWhenPresent() {
        val trace=HandsFreeTurnLatency(clock={0L})
        assertFalse(trace.report("played").has("serverStages"))
        trace.serverStages(JSONArray("""[{"stage":"chat.enter","endMs":4,"totalMs":0,"n":1},{"stage":"tool","endMs":310,"totalMs":120,"n":2,"count":2}]"""))
        val record=trace.report("played")
        assertEquals(2,record.getJSONArray("serverStages").length())
        assertEquals(310,record.getJSONArray("serverStages").getJSONObject(1).getInt("endMs"))
        println("SERVER_STAGES_TURN_RECORD=${record}")
        trace.serverStages(JSONArray("""[{"stage":"tool","endMs":4,"totalMs":0,"n":0}]"""))
        assertFalse(trace.report("played").has("serverStages"))
    }

    @Test fun deferredProcessingAndSpeakingCheckpointsKeepTheLastSaveAndSaveFewer() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        fun run(persistNow:Boolean):Pair<Int,String> {
            var saves=0;var last=""
            val metrics=HandsFreeMetrics(null,{saves++;last=it},{1000L},{wall},{zone})
            metrics.identity("test","1",true,true,true)
            repeat(2) {
                metrics.state("capturing")
                metrics.state("processing",persistNow)
                metrics.state("speaking",persistNow)
                metrics.turnLatency(HandsFreeTurnLatency(clock={0L}),"played",metrics.identityToken())
                metrics.state("idle")
            }
            // Each process has a random id, also copied into identity events; compare everything else.
            return saves to last.replace(Regex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"),"ID")
        }
        val (eager,eagerLast)=run(true)
        val (deferred,deferredLast)=run(false)
        assertEquals(eagerLast,deferredLast)
        assertEquals(4,eager-deferred)
    }

    @Test fun previewRingKeepsTurnRecordsThroughALongSession() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{1000L},{wall},{zone},preview=true)
        repeat(400){turn->
            metrics.event("turn_latency",JSONObject().put("turn",turn))
            repeat(3){metrics.event("state",JSONObject().put("value","s${turn}_$it"))}
        }
        val events=JSONObject(metrics.export()).getJSONArray("events")
        assertEquals(256,events.length())
        val names=(0 until events.length()).map{events.getJSONObject(it).getString("name")}
        assertTrue(names.count{it=="turn_latency"}>=128)
        assertEquals(399,events.getJSONObject(names.lastIndexOf("turn_latency")).getJSONObject("details").getInt("turn"))
        assertEquals("s399_2",events.getJSONObject(names.lastIndexOf("state")).getJSONObject("details").getString("value"))
    }

    @Test fun nonPreviewRingEvictsFirstInFirstOutForAMixedSequence() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        val metrics=HandsFreeMetrics(null,{},{1000L},{wall},{zone})
        repeat(300){seq->
            metrics.event(if(seq%3==0)"turn_latency" else "state",JSONObject().put("seq",seq))
        }
        val events=JSONObject(metrics.export()).getJSONArray("events")
        assertEquals(128,events.length())
        assertEquals((172 until 300).toList(),(0 until events.length()).map{events.getJSONObject(it).getJSONObject("details").getInt("seq")})
    }

    @Test fun deferredStateEventAppearsInTheNextCheckpoint() {
        val wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        var saves=0;var last=""
        val metrics=HandsFreeMetrics(null,{saves++;last=it},{1000L},{wall},{zone})
        metrics.state("processing",persistNow=false)
        assertEquals(0,saves)
        metrics.state("idle")
        assertEquals(1,saves)
        val events=JSONObject(last).getJSONArray("events")
        assertTrue((0 until events.length()).any{events.getJSONObject(it).getString("name")=="state" &&
            events.getJSONObject(it).getJSONObject("details").getString("value")=="processing"})
    }

    @Test fun checkpointTimingForDeferredProcessingAndSpeakingStates() {
        var wall=ZonedDateTime.parse("2026-11-01T12:00:00-03:00").toInstant().toEpochMilli()
        var sink=0
        val metrics=HandsFreeMetrics(null,{sink+=it.length},{1000L},{wall},{zone},preview=true)
        metrics.identity("test","1",true,true,true)
        val identity=metrics.identityToken()
        repeat(64){metrics.retainWakeActivation(HandsFreeWakeLatency(900L,3200,it,wall,diagnostics=true),"suppressed")}
        repeat(256){metrics.event("synthetic_$it")}
        repeat(14){day->
            wall+=86400000L
            repeat(10){metrics.add("synthetic_counter_$it",day.toLong()+1)}
            metrics.timing("stt",5,identity)
        }
        fun pair(persistNow:Boolean){metrics.state("processing",persistNow);metrics.state("speaking",persistNow)}
        fun timed(persistNow:Boolean,pairs:Int):DoubleArray {
            return DoubleArray(pairs){val t=System.nanoTime();pair(persistNow);(System.nanoTime()-t)/1000.0}
        }
        fun percentile(values:DoubleArray,p:Int):Double {val sorted=values.sorted();return sorted[(sorted.size*p+99)/100-1]}
        timed(true,30);val persisted=timed(true,200)
        timed(false,30);val deferred=timed(false,200)
        assertEquals(200,persisted.size);assertEquals(200,deferred.size);assertTrue(sink>0)
        println("CHECKPOINT_TIMING persistedMedianUs=%.1f persistedP95Us=%.1f deferredMedianUs=%.1f deferredP95Us=%.1f"
            .format(percentile(persisted,50),percentile(persisted,95),percentile(deferred,50),percentile(deferred,95)))
    }
}
