package com.aegis.node

import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.util.UUID
import java.util.concurrent.TimeUnit

class NodeHandsFreeSttRouteTest {
    private val client = OkHttpClient.Builder().retryOnConnectionFailure(false).build()

    @Test fun everyInternalCauseIsInTheClosedReasonList() {
        val causes = listOf("speech_floor", "capture_unavailable", "prepared_interruption", "pending_overflow", "audio_limit",
            "empty_capture", "commit_failed", "server_error", "protocol_error", "socket_failure", "socket_closed",
            "final_timeout", "not_committed", "closed", "identity_unavailable", "cancelled", "not_transcribed")
        for (cause in causes) {
            assertTrue(cause, cause in HandsFreeSttTelemetry.reasons)
            assertEquals(cause, HandsFreeSttTelemetry.reason(cause))
        }
        assertEquals("other", HandsFreeSttTelemetry.reason("some free text with spaces"))
        assertEquals("other", HandsFreeSttTelemetry.reason(""))
    }

    @Test fun causeMappingKeepsIdentityAndCancellationAndUsesCallSiteFallback() {
        assertEquals("identity_unavailable", sttFailureCause(NodeNativeSession.IdentityUnavailable(), "protocol_error"))
        assertEquals("cancelled", sttFailureCause(java.util.concurrent.CancellationException(), "protocol_error"))
        assertEquals("protocol_error", sttFailureCause(IllegalStateException("invalid_stt_event"), "protocol_error"))
        assertEquals("other", sttInterruptReason(IllegalStateException()))
        assertEquals("identity_unavailable", sttInterruptReason(NodeNativeSession.IdentityUnavailable()))
        assertEquals("cancelled", sttInterruptReason(java.util.concurrent.CancellationException()))
    }

    @Test fun providerHeaderAcceptsOnlyTheTwoRoutesAndNeverKeepsTheRawValue() {
        assertEquals("primary", HandsFreeSttTelemetry.providerRoute("primary"))
        assertEquals("fallback", HandsFreeSttTelemetry.providerRoute("fallback"))
        assertEquals("unknown", HandsFreeSttTelemetry.providerRoute(null))
        assertEquals("unknown", HandsFreeSttTelemetry.providerRoute(""))
        assertEquals("unknown", HandsFreeSttTelemetry.providerRoute("Primary"))
        assertEquals("unknown", HandsFreeSttTelemetry.providerRoute("garbage-value-42"))
    }

    @Test fun protocolTokensAreClosed() {
        assertEquals("http/1.1", HandsFreeSttTelemetry.protocol(Protocol.HTTP_1_1))
        assertEquals("h2", HandsFreeSttTelemetry.protocol(Protocol.HTTP_2))
        assertEquals("other", HandsFreeSttTelemetry.protocol(Protocol.HTTP_1_0))
    }

    @Test fun absentDecisionReportsInterruptedWithNullDetailsAndKeepsOldFields() {
        val trace = HandsFreeTurnLatency(clock = { 1_000_000L })
        trace.mark("endpoint_completed")
        val report = trace.report("cancelled", true)
        assertEquals("interrupted", report.getString("sttRoute"))
        assertEquals("not_transcribed", report.getString("sttRouteReason"))
        assertTrue(report.isNull("sttProviderRoute"))
        for (stage in listOf("stt", "chat", "tts")) {
            assertTrue(report.isNull("${stage}ConnectionReused"))
            assertTrue(report.isNull("${stage}Protocol"))
        }
        assertTrue(report.has("durationsMs"))
        assertEquals("cancelled", report.getString("outcome"))
        assertEquals("process-local System.nanoTime; milliseconds relative to endpoint", report.getString("clock"))
    }

    @Test fun batchFallbackRecordsFirstDecisionsAndNeverTheRawHeader() {
        val trace = HandsFreeTurnLatency(clock = { 1_000_000L })
        trace.sttSkipped("speech_floor")
        trace.sttRouted("batch_direct", trace.sttSkipReason())
        trace.sttRouted("realtime")
        trace.sttProvider("secret-raw-value")
        trace.sttProvider("primary")
        trace.connection("stt", true, Protocol.HTTP_1_1)
        trace.connection("stt", false, Protocol.HTTP_2)
        val report = trace.report("played", true)
        assertEquals("batch_direct", report.getString("sttRoute"))
        assertEquals("speech_floor", report.getString("sttRouteReason"))
        assertEquals("unknown", report.getString("sttProviderRoute"))
        assertTrue(report.getBoolean("sttConnectionReused"))
        assertEquals("http/1.1", report.getString("sttProtocol"))
        assertFalse(report.toString().contains("secret-raw-value"))
    }

    @Test fun realtimeRouteHasNoReasonAndUnknownCausesBecomeOther() {
        val trace = HandsFreeTurnLatency(clock = { 1_000_000L })
        trace.sttRouted("realtime")
        trace.connection("chat", false, Protocol.HTTP_2)
        val report = trace.report("played", false)
        assertEquals("realtime", report.getString("sttRoute"))
        assertTrue(report.isNull("sttRouteReason"))
        assertFalse(report.getBoolean("chatConnectionReused"))
        assertEquals("h2", report.getString("chatProtocol"))
        assertFalse(report.has("milestonesFromEndpointMs"))
        val recovery = HandsFreeTurnLatency(clock = { 1_000_000L })
        recovery.sttRouted("batch_recovery", "raw cause text")
        assertEquals("other", recovery.report("failed", true).getString("sttRouteReason"))
    }

    @Test fun pendingOverflowAndEmptyCaptureAreTheRealtimeCauses() {
        MockWebServer().use { server ->
            server.enqueue(MockResponse().withWebSocketUpgrade(object : WebSocketListener() {}))
            val overflow = HandsFreeRealtimeTranscription(client, identity(server), {})
            overflow.append(ShortArray(80001), 80001)
            assertEquals("pending_overflow", overflow.missReason())
            assertNull(overflow.awaitFinal())
            overflow.close()

            val empty = HandsFreeRealtimeTranscription(client, identity(server), {})
            empty.commit()
            assertEquals("empty_capture", empty.missReason())
            assertNull(empty.awaitFinal())
            empty.close()
        }
    }

    @Test fun serverErrorAndUncommittedCloseAreDistinguished() {
        MockWebServer().use { server ->
            val id = UUID.randomUUID().toString()
            server.enqueue(MockResponse().withWebSocketUpgrade(object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: okhttp3.Response) {
                    webSocket.send(JSONObject().put("type", "error").put("transcriptionRequestId", id).toString())
                }
            }))
            val attempt = HandsFreeRealtimeTranscription(client, identity(server), {}, requestId = id)
            assertNull(attempt.awaitFinal())
            assertEquals("server_error", attempt.missReason())
            attempt.close()
        }
        MockWebServer().use { server ->
            server.enqueue(MockResponse().withWebSocketUpgrade(object : WebSocketListener() {}))
            val neverCommitted = HandsFreeRealtimeTranscription(client, identity(server), {})
            neverCommitted.close()
            assertNull(neverCommitted.awaitFinal())
            assertEquals("not_committed", neverCommitted.missReason())
        }
    }

    private fun identity(server: MockWebServer) =
        NodeNativeSession.Session(server.url("/").toString().trimEnd('/'), "node", "test-secret")
}
