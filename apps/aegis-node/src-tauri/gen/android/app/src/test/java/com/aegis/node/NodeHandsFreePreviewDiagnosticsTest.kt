package com.aegis.node

import android.media.AudioDeviceInfo
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.time.ZoneId
import java.time.ZonedDateTime

class NodeHandsFreePreviewDiagnosticsTest {
    private val wall=ZonedDateTime.parse("2026-12-15T12:00:00-03:00").toInstant().toEpochMilli()
    private val zone={ZoneId.of("America/Sao_Paulo")}

    private fun metrics(preview:Boolean)=HandsFreeMetrics(null,{},{1200L},{wall},zone,preview=preview)

    @Test fun previewDecisionIsDebugOrAnUnstableVersionOnly() {
        assertTrue(handsFreePreviewBuild("0.10.0-unstable.3",false))
        assertTrue(handsFreePreviewBuild("0.10.0",true))
        assertFalse(handsFreePreviewBuild("0.10.0",false))
        assertFalse(handsFreePreviewBuild("0.10.0-rollback.1",false))
        assertFalse(handsFreePreviewBuild("0.10.0-unstable.0",false))
        assertFalse(handsFreePreviewBuild("",false))
        assertFalse(handsFreePreviewBuild("garbage-unstable.1",false))
        assertFalse(handsFreePreviewBuild(null,false))
    }

    @Test fun previewLimitsKeepSixtyFourWakeRecordsAndTwoHundredFiftySixEvents() {
        val preview=metrics(true)
        repeat(65){preview.retainWakeActivation(HandsFreeWakeLatency(900L,3200,it,wall),"suppressed")}
        val kept=JSONObject(preview.export()).getJSONArray("wakeActivations")
        assertEquals(64,kept.length())
        assertEquals(1,kept.getJSONObject(0).getInt("candidateOffsetSamples"))
        assertEquals(64,kept.getJSONObject(63).getInt("candidateOffsetSamples"))
        repeat(300){preview.event("probe")}
        assertEquals(256,JSONObject(preview.export()).getJSONArray("events").length())

        val stable=metrics(false)
        repeat(65){stable.retainWakeActivation(HandsFreeWakeLatency(900L,3200,it,wall),"suppressed")}
        assertEquals(24,JSONObject(stable.export()).getJSONArray("wakeActivations").length())
        repeat(300){stable.event("probe")}
        assertEquals(128,JSONObject(stable.export()).getJSONArray("events").length())
    }

    @Test fun turnMarkCapCountsDistinctRefusedNamesOnly() {
        val preview=HandsFreeTurnLatency(markLimit=64)
        repeat(70){preview.markAt("mark_$it",it.toLong())}
        preview.markAt("mark_0",999L)
        val report=preview.report("played")
        assertEquals(64,report.getJSONObject("milestonesFromEndpointMs").length())
        assertEquals(6,report.getInt("marksDropped"))

        val standard=HandsFreeTurnLatency()
        repeat(40){standard.markAt("mark_$it",it.toLong())}
        assertEquals(36,standard.report("played").getJSONObject("milestonesFromEndpointMs").length())
        assertEquals(4,standard.report("played").getInt("marksDropped"))

        val few=HandsFreeTurnLatency()
        repeat(10){few.markAt("mark_$it",it.toLong())}
        assertFalse(few.report("played").has("marksDropped"))
    }

    @Test fun wakeRecordCarriesPreviewDiagnosticsOnlyWhenSupplied() {
        val preview=metrics(true)
        val full=HandsFreeWakeLatency(900L,3200,2400,wall,diagnostics=true,primaryScores=floatArrayOf(0.25f,0.75f))
        full.verifierScore(0.8f)
        full.verifierThreshold(0.25f)
        full.verificationCpu(1_500_000L)
        full.verificationPrefixCpu(700_000L)
        full.device(JSONObject().put("interactive",false).put("locked",true))
        full.cueFinished("completed",1100L,1160L,1180L,1200L,route="speaker")
        preview.retainWakeActivation(full,"activation_requested")
        val first=JSONObject(preview.export()).getJSONArray("wakeActivations").getJSONObject(0)
        assertTrue(Regex("[0-9a-f]{16}").matches(first.getString("wakeId")))
        val scores=first.getJSONObject("scores")
        assertEquals(0.25,scores.getJSONArray("primary").getDouble(0),1e-6)
        assertEquals(0.8,scores.getDouble("verifier"),1e-6)
        assertEquals(0.25,scores.getDouble("verifierThreshold"),1e-6)
        assertEquals(1.5,first.getDouble("verificationCpuMs"),1e-9)
        assertEquals(0.7,first.getDouble("verificationPrefixCpuMs"),1e-9)
        assertTrue(first.getJSONObject("device").getBoolean("locked"))
        assertEquals("speaker",first.getString("cueRoute"))

        val bare=HandsFreeWakeLatency(900L,3200,2400,wall,diagnostics=true)
        bare.verificationCpu(-1L)
        preview.retainWakeActivation(bare,"candidate_displaced")
        val second=JSONObject(preview.export()).getJSONArray("wakeActivations").getJSONObject(1)
        assertTrue(second.has("wakeId"))
        assertFalse(second.getJSONObject("scores").has("primary"))
        assertFalse(second.getJSONObject("scores").has("verifier"))
        assertFalse(second.getJSONObject("scores").has("verifierThreshold"))
        assertFalse(second.has("verificationCpuMs"))
        assertFalse(second.has("verificationPrefixCpuMs"))
        assertFalse(second.has("device"))
        assertFalse(second.has("cueRoute"))
    }

    @Test fun nonPreviewWakeRecordAndConfigurationHaveNoPreviewKeys() {
        val stable=metrics(false)
        stable.identity("0.10.0","1",true,true,true)
        val plain=HandsFreeWakeLatency(900L,3200,2400,wall)
        assertNull(plain.wakeId)
        plain.verifierScore(0.8f)
        plain.verifierThreshold(0.25f)
        plain.verificationCpu(1_500_000L)
        plain.verificationPrefixCpu(700_000L)
        plain.device(JSONObject().put("locked",true))
        plain.cueFinished("completed",1100L,1160L,1180L,1200L,route="speaker")
        stable.retainWakeActivation(plain,"activation_requested")
        val record=JSONObject(stable.export()).getJSONArray("wakeActivations").getJSONObject(0)
        for(key in listOf("wakeId","scores","verificationCpuMs","verificationPrefixCpuMs","device","cueRoute")) assertFalse(key,record.has(key))
        assertEquals("completed",record.getString("cueResult"))

        val config=JSONObject(stable.export()).getJSONObject("config")
        val expectedKeys=HandsFreeMetrics.detectorConfiguration().keys().asSequence().toSet()+"turnLatencyDetails"
        assertEquals(expectedKeys,config.keys().asSequence().toSet())
        assertFalse(config.getBoolean("turnLatencyDetails"))
    }

    @Test fun previewConfigurationRecordsTheDiagnosticsAndLimits() {
        val preview=metrics(true)
        preview.identity("0.10.0","1",true,true,true)
        val config=JSONObject(preview.export()).getJSONObject("config")
        assertTrue(config.getBoolean("previewDiagnostics"))
        assertTrue(config.getBoolean("turnLatencyDetails"))
        assertEquals(64,config.getInt("wakeRecordLimit"))
        assertEquals(256,config.getInt("eventLimit"))
        assertEquals(64,config.getInt("turnMarkLimit"))
    }

    @Test fun turnAfterGrantedActivationCarriesWakeIdAndEndpointInterval() {
        val trace=HandsFreeTurnLatency(kind="after_cue")
        trace.wakeActivation("0123456789abcdef",1000L)
        trace.markAt("endpoint_completed",500L)
        trace.endpointElapsed{1900L}
        val report=trace.report("played")
        assertEquals("0123456789abcdef",report.getString("wakeId"))
        assertEquals(900L,report.getLong("wakeDecisionToEndpointMs"))

        val continuation=HandsFreeTurnLatency(kind="continuation")
        continuation.markAt("endpoint_completed",500L)
        continuation.endpointElapsed{throw AssertionError("not read without a wake activation")}
        val other=continuation.report("played")
        assertFalse(other.has("wakeId"))
        assertFalse(other.has("wakeDecisionToEndpointMs"))
    }

    @Test fun threadCpuIsTheWorkerSpanAndAFailedOrNegativeReadGivesNothing() {
        var now=100L
        val cpu=HandsFreeThreadCpu{now}
        cpu.start();now=350L
        assertEquals(250L,cpu.stop())

        var reads=0
        val backwards=HandsFreeThreadCpu{if(reads++==0)500L else 400L}
        backwards.start()
        assertNull(backwards.stop())

        val failing=HandsFreeThreadCpu{throw IllegalStateException("no clock")}
        failing.start()
        assertNull(failing.stop())
        assertNull(HandsFreeThreadCpu{1L}.stop())
    }

    @Test fun cueRouteTokensAreClosedAndAMissingRouteIsUnknown() {
        assertEquals("unknown",HandsFreeCueRoute.token(null))
        assertEquals("speaker",HandsFreeCueRoute.token(AudioDeviceInfo.TYPE_BUILTIN_SPEAKER))
        assertEquals("earpiece",HandsFreeCueRoute.token(AudioDeviceInfo.TYPE_BUILTIN_EARPIECE))
        assertEquals("wired",HandsFreeCueRoute.token(AudioDeviceInfo.TYPE_WIRED_HEADSET))
        assertEquals("bluetooth",HandsFreeCueRoute.token(AudioDeviceInfo.TYPE_BLUETOOTH_A2DP))
        assertEquals("other",HandsFreeCueRoute.token(AudioDeviceInfo.TYPE_BLE_HEADSET))
    }
}
