package com.aegis.node

import java.net.InetAddress
import java.net.ServerSocket
import java.net.UnknownHostException
import java.util.concurrent.atomic.AtomicInteger
import okhttp3.Dns
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class NodeHandsFreeWakeElectionTest {
    private val samples = ShortArray(24400) { if (it < 16000) 100 else 1000 }
    private val window = HandsFreeVerificationWindow(samples, 24000)

    @Test fun signalEstimateMatchesWindowsAndExcludesPostWakeCommand() {
        samples.fill(30000, 24000, samples.size)
        assertEquals(20.0, checkNotNull(HandsFreeWakeElection.signalToNoiseDb(window)), .00001)
        assertNull(HandsFreeWakeElection.signalToNoiseDb(HandsFreeVerificationWindow(samples, 23999)))
    }

    private class Coordinator(val timingHeaders: List<String> = emptyList(),
        val authHeaders: List<String> = emptyList(),
        val respond: (JSONObject) -> String) : AutoCloseable {
        private val socket = ServerSocket(0, 2, InetAddress.getByName("127.0.0.1"))
        private val worker = Executors.newSingleThreadExecutor()
        val session = NodeNativeSession.Session("http://127.0.0.1:${socket.localPort}", "node", "fixture")
        val payload = AtomicReference<JSONObject>()
        val requestHeaders = AtomicReference<Map<String, String>>()
        private val job = worker.submit {
            socket.accept().use { client ->
                client.soTimeout = 4000
                val input = client.getInputStream().bufferedReader(Charsets.UTF_8)
                assertEquals("POST /api/nodes/me/voice-activations/claim HTTP/1.1", input.readLine())
                val headers = generateSequence { input.readLine()?.takeIf { it.isNotEmpty() } }.associate {
                    it.substringBefore(':').lowercase() to it.substringAfter(':').trim()
                }
                assertEquals("AegisNode fixture", headers["authorization"])
                requestHeaders.set(headers)
                val chars = CharArray(headers.getValue("content-length").toInt())
                var read = 0
                while (read < chars.size) {
                    val n = input.read(chars, read, chars.size - read)
                    check(n > 0)
                    read += n
                }
                val request = JSONObject(String(chars))
                payload.set(request)
                val text = respond(request)
                val timing = timingHeaders.joinToString("") { "X-Aegis-Election-Wait-Ms: $it\r\n" } +
                    authHeaders.joinToString("") { "X-Aegis-Node-Auth-Ms: $it\r\n" }
                client.getOutputStream().write(("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" + timing +
                    "Connection: close\r\nContent-Length: ${text.toByteArray().size}\r\n\r\n$text").toByteArray())
            }
        }
        override fun close() {
            try { job.get(4, TimeUnit.SECONDS) } finally { socket.close(); worker.shutdownNow() }
        }
    }

    private fun result(request: JSONObject, decision: String, episodeId: Any? = null) =
        JSONObject().put("activationId", request.getString("activationId")).put("decision", decision)
            .put("episodeId", episodeId).toString()

    @Test fun grantIsPinnedToIdentityAndDeadlineAndOnlyScoresAreSent() {
        Coordinator { result(it, "granted") }.use { server ->
            val session = AtomicReference<NodeNativeSession.Session?>(server.session)
            val now = AtomicLong(1000)
            HandsFreeWakeElection(session::get, now::get, 3000, {true}, true).use { election ->
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .75f))
                val sent = server.payload.get()
                assertEquals(setOf("activationId", "confidence", "snrDb"), sent.keys().asSequence().toSet())
                assertEquals(.75, sent.getDouble("confidence"), .00001)
                assertEquals(20.0, sent.getDouble("snrDb"), .00001)
                assertEquals(election.activationId, sent.getString("activationId"))
                assertEquals("0", server.requestHeaders.get()["x-aegis-detection-age-ms"])
                assertNull(election.coordinatorTiming) // Older servers omit the timing header.
                assertNull(election.episodeId) // Older servers omit the optional episode.
                assertTrue(election.canActivate())
                session.set(server.session.copy(credential = "replacement"))
                assertFalse(election.canActivate())
                session.set(server.session)
                now.set(3000)
                assertFalse(election.canActivate())
            }
        }
    }

    @Test fun onlyTrustedDecisionsProvideAnEpisodeForDatasetGrouping() {
        val episodeId = "e602008a-7283-43ae-97a0-ab3238c731c9"
        val foreignActivationId = "694b4db4-ff99-44a2-8a08-21bd2e326bc5"
        for ((expected, remote, group) in listOf(
            Triple(HandsFreeWakeElection.Decision.GRANTED, "granted", episodeId),
            Triple(HandsFreeWakeElection.Decision.SUPPRESSED, "suppressed", episodeId),
            Triple(HandsFreeWakeElection.Decision.GRANTED, "granted", "0-0-0-0-1"),
            Triple(HandsFreeWakeElection.Decision.SUPPRESSED, "suppressed", "00000000-0000-0000-0000-000000000000"),
            Triple(HandsFreeWakeElection.Decision.SUPPRESSED, "suppressed", JSONObject.NULL),
            Triple(HandsFreeWakeElection.Decision.UNAVAILABLE, "unknown", episodeId)
        )) {
            Coordinator { result(it, remote, group) }.use { server ->
                HandsFreeWakeElection({ server.session }, { 1000L }, 3000, { true }, false).use { election ->
                    assertEquals(expected, election.claim(window, .75f))
                    assertEquals(episodeId.takeIf { group == it && expected != HandsFreeWakeElection.Decision.UNAVAILABLE }, election.episodeId)
                }
            }
        }
        Coordinator { request ->
            JSONObject(result(request, "granted", episodeId)).put("activationId", foreignActivationId).toString()
        }.use { server ->
            HandsFreeWakeElection({ server.session }, { 1000L }, 3000, { true }, false).use { election ->
                assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, election.claim(window, .75f))
                assertNull(election.episodeId)
            }
        }
    }

    @Test fun verifiedClaimCreditsOnlyElapsedMonotonicAgeAndSeparatesReportedServerTime() {
        val now = AtomicLong(1000)
        Coordinator(listOf("350")) { q ->
            now.set(1750)
            result(q, "granted")
        }.use { server ->
            HandsFreeWakeElection({server.session}, now::get, 2750, {true}, true).use { election ->
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .75f))
                assertEquals("250", server.requestHeaders.get()["x-aegis-detection-age-ms"])
                assertEquals(setOf("activationId", "confidence", "snrDb"), server.payload.get().keys().asSequence().toSet())
                assertEquals(HandsFreeWakeElection.CoordinatorTiming(350, 400), election.coordinatorTiming)
                assertTrue(election.canActivate())
            }
        }
    }

    @Test fun missingInvalidOrImplausibleTimingDoesNotInventMetricsOrDelayValidGrant() {
        val cases = listOf(emptyList(), listOf("-1"), listOf("1.5"), listOf("x"), listOf("2001"),
            listOf("999999999999999999999"), listOf("751"), listOf("100", "101"))
        for (timing in cases) {
            val now = AtomicLong(1000)
            Coordinator(timing) { q ->
                now.set(1750)
                result(q, "granted")
            }.use { server ->
                HandsFreeWakeElection({server.session}, now::get, 2750, {true}, false).use { election ->
                    assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .75f))
                    assertTrue(election.canActivate())
                    assertNull("invalid timing $timing", election.coordinatorTiming)
                }
            }
        }
    }

    @Test fun authenticationTimingIsOptionalBoundedAndIndependentOfGrant() {
        val cases = listOf(
            listOf("15") to HandsFreeWakeElection.CoordinatorTiming(0, 750, 15),
            listOf("15", "16") to HandsFreeWakeElection.CoordinatorTiming(0, 750),
            listOf("751") to HandsFreeWakeElection.CoordinatorTiming(0, 750),
            listOf("-5") to HandsFreeWakeElection.CoordinatorTiming(0, 750),
            emptyList<String>() to HandsFreeWakeElection.CoordinatorTiming(0, 750))
        for ((auth, expected) in cases) {
            val now = AtomicLong(1000)
            Coordinator(listOf("0"), auth) { q -> now.set(1750); result(q, "granted") }.use { server ->
                HandsFreeWakeElection({server.session}, now::get, 2750, {true}, true).use { election ->
                    assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .75f))
                    assertEquals(expected, election.coordinatorTiming)
                    assertEquals(false, election.transportTiming?.reused)
                    assertNotNull(election.transportTiming?.connectMs)
                    assertNotNull(election.transportTiming?.requestToHeadersMs)
                    assertTrue(election.canActivate())
                }
            }
        }
    }

    @Test fun transportObservationReusesTheSamePoolWithoutCreatingIdleTraffic() {
        val socket = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))
        val worker = Executors.newSingleThreadExecutor()
        val serverJob = worker.submit {
            socket.accept().use { client ->
                client.soTimeout = 4000
                val input = client.getInputStream().bufferedReader(Charsets.UTF_8)
                repeat(2) { index ->
                    assertEquals("POST /api/nodes/me/voice-activations/claim HTTP/1.1", input.readLine())
                    val headers = generateSequence { input.readLine()?.takeIf { it.isNotEmpty() } }.associate {
                        it.substringBefore(':').lowercase() to it.substringAfter(':').trim()
                    }
                    val chars = CharArray(headers.getValue("content-length").toInt())
                    var read = 0
                    while (read < chars.size) {
                        val n = input.read(chars, read, chars.size-read); check(n > 0); read += n
                    }
                    val text = result(JSONObject(String(chars)), "granted")
                    client.getOutputStream().write(("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
                        "Connection: ${if(index == 0) "keep-alive" else "close"}\r\n" +
                        "Content-Length: ${text.toByteArray().size}\r\n\r\n$text").toByteArray())
                }
            }
        }
        try {
            val session = NodeNativeSession.Session("http://127.0.0.1:${socket.localPort}", "node", "fixture")
            repeat(2) { index ->
                HandsFreeWakeElection({session}, {1000L}, 3000, {true}, false).use { election ->
                    assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .75f))
                    assertEquals(index == 1, election.transportTiming?.reused)
                }
            }
            serverJob.get(4, TimeUnit.SECONDS)
        } finally { socket.close(); worker.shutdownNow() }
    }

    @Test fun loserMalformedAndForeignDecisionsStaySilent() {
        val cases = listOf<Pair<(JSONObject) -> String, HandsFreeWakeElection.Decision>>(
            { q: JSONObject -> result(q, "suppressed") } to HandsFreeWakeElection.Decision.SUPPRESSED,
            { _: JSONObject -> """{"activationId":"other","decision":"granted"}""" } to HandsFreeWakeElection.Decision.UNAVAILABLE,
            { _: JSONObject -> "invalid" } to HandsFreeWakeElection.Decision.UNAVAILABLE
        )
        for ((response, expected) in cases) {
            val now = AtomicLong(1000)
            Coordinator(listOf("25")) { q -> now.set(1100); response(q) }.use { server ->
                HandsFreeWakeElection({server.session}, now::get, 3000, {true}, false).use { election ->
                    assertEquals(expected, election.claim(window, 1f))
                    assertFalse(server.payload.get().has("confidence"))
                    assertFalse(election.canActivate())
                    assertNull(election.coordinatorTiming)
                }
            }
        }
    }

    @Test fun unpairedOrExpiredCandidateCannotOpenAnElection() {
        val session = NodeNativeSession.Session("http://127.0.0.1:1", "node", "fixture")
        val expired = HandsFreeWakeElection({session}, {3000}, 3000, {true}, true)
        val unpaired = HandsFreeWakeElection({null}, {1000}, 3000, {true}, true)
        for (claim in listOf(expired, unpaired)) claim.use {
            assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, it.claim(window, .75f))
            assertFalse(it.canActivate())
        }
    }

    @Test fun grantedPrimaryOnlyCandidateRetainsSpeechFromOriginalBoundary() {
        val entered = CountDownLatch(1)
        val finish = CountDownLatch(1)
        val executor = Executors.newSingleThreadExecutor()
        try {
            Coordinator { q ->
                entered.countDown()
                assertTrue(finish.await(2, TimeUnit.SECONDS))
                result(q, "granted")
            }.use { server ->
                val election = HandsFreeWakeElection({server.session}, {1000}, 2900, {true}, false)
                val ring = HandsFreeRing(48000).apply { append(samples, samples.size) }
                val candidate = HandsFreeWakeCandidate(24000, 0, floatArrayOf())
                HandsFreePendingWakeVerification(candidate, ring, 24400, executor, 1000, {1000L},
                    { _, _ -> 1f }, threshold=1f, election=election, withLookahead=false).use { pending ->
                    assertTrue(entered.await(2, TimeUnit.SECONDS))
                    assertTrue(pending.append(shortArrayOf(101,102), 2))
                    finish.countDown()
                    executor.submit {}.get(2, TimeUnit.SECONDS)
                    assertEquals(HandsFreePendingWakeVerification.Status.ACCEPTED, pending.poll(1200).status)
                    val command = ShortArray(402)
                    assertEquals(402, pending.copyCommandTo(command))
                    assertArrayEquals(samples.copyOfRange(24000,24400) + shortArrayOf(101,102), command)
                }
            }
        } finally { finish.countDown(); executor.shutdownNow() }
    }

    @Test fun pendingElectionKeepsReadingAndRejectsGrantTooLateForAudioThread() {
        val entered = CountDownLatch(1)
        val finish = CountDownLatch(1)
        val now = AtomicLong(1000)
        val executor = Executors.newSingleThreadExecutor()
        try {
            Coordinator { q ->
                entered.countDown()
                assertTrue(finish.await(2, TimeUnit.SECONDS))
                result(q, "granted")
            }.use { server ->
                val election = HandsFreeWakeElection({server.session}, now::get, 2500, {true}, true)
                val ring = HandsFreeRing(48000).apply { append(samples, samples.size) }
                val candidate = HandsFreeWakeCandidate(24000, 0, floatArrayOf())
                HandsFreePendingWakeVerification(candidate, ring, 24400, executor, 1000, now::get,
                    { _, _ -> .8f }, election=election, withLookahead=false).use { pending ->
                    assertTrue(entered.await(2, TimeUnit.SECONDS))
                    assertEquals(HandsFreePendingWakeVerification.Status.WAITING, pending.poll(now.get()).status)
                    assertTrue(pending.append(shortArrayOf(101,102), 2))
                    finish.countDown()
                    executor.submit {}.get(2, TimeUnit.SECONDS)
                    now.set(2500)
                    assertEquals(HandsFreePendingWakeVerification.Status.COORDINATOR_UNAVAILABLE, pending.poll(now.get()).status)
                }
            }
        } finally { finish.countDown(); executor.shutdownNow() }
    }

    // Preconnect fixtures: every wait is bounded by awaitUntil, a latch timeout or a short fixed pause.
    private fun awaitUntil(timeoutMs: Long = 3000, condition: () -> Boolean): Boolean {
        val end = System.nanoTime() + timeoutMs * 1_000_000
        while (!condition()) {
            if (System.nanoTime() > end) return false
            Thread.sleep(5)
        }
        return true
    }

    private fun granting(received: CountDownLatch? = null, hold: CountDownLatch? = null, deleted: CountDownLatch? = null) =
        object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                if (request.method == "DELETE") {
                    deleted?.countDown()
                    return MockResponse().setResponseCode(200)
                }
                received?.countDown()
                hold?.await(3, TimeUnit.SECONDS)
                val activationId = JSONObject(request.body.clone().readUtf8()).getString("activationId")
                return MockResponse().setBody(JSONObject().put("activationId", activationId).put("decision", "granted").toString())
            }
        }

    private fun mockServer(protocols: List<Protocol> = listOf(Protocol.HTTP_1_1), dispatcher: Dispatcher = granting()) =
        MockWebServer().apply { this.protocols = protocols; this.dispatcher = dispatcher; start() }

    private fun sessionFor(server: MockWebServer, credential: String = "fixture") =
        NodeNativeSession.Session(server.url("/").toString().trimEnd('/'), "node", credential)

    private fun client(protocols: List<Protocol> = listOf(Protocol.HTTP_1_1), resolver: Dns? = null): OkHttpClient =
        OkHttpClient.Builder().protocols(protocols).retryOnConnectionFailure(false).dns(resolver ?: Dns.SYSTEM).build()

    private fun election(client: OkHttpClient, session: NodeNativeSession.Session, clock: AtomicLong = AtomicLong(1000),
        deadline: Long = 3000, readSession: () -> NodeNativeSession.Session? = { session }) =
        HandsFreeWakeElection(readSession, clock::get, deadline, {true}, false, client)

    private fun normalizedBody(request: RecordedRequest) =
        JSONObject(request.body.clone().readUtf8()).put("activationId", "<id>").toString()

    private fun sortedHeaders(request: RecordedRequest) =
        request.headers.map { it.first.lowercase() to it.second }.sortedWith(compareBy({ it.first }, { it.second }))

    private fun assertPreconnectedRequestEqualsDirect(protocols: List<Protocol>) {
        val server = mockServer(protocols)
        try {
            val session = sessionFor(server)
            election(client(protocols), session).use { assertEquals(HandsFreeWakeElection.Decision.GRANTED, it.claim(window, .9f))}
            val direct = checkNotNull(server.takeRequest(2, TimeUnit.SECONDS))
            election(client(protocols), session).use {
                assertTrue(it.preconnect())
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, it.claim(window, .9f))
            }
            val early = checkNotNull(server.takeRequest(2, TimeUnit.SECONDS))
            assertEquals(direct.method, early.method)
            assertEquals(direct.path, early.path)
            assertEquals(normalizedBody(direct), normalizedBody(early))
            assertEquals(sortedHeaders(direct), sortedHeaders(early))
        } finally { server.shutdown() }
    }

    @Test fun preconnectedClaimSendsTheDirectRequestOverHttp1() = assertPreconnectedRequestEqualsDirect(listOf(Protocol.HTTP_1_1))

    @Test fun preconnectedClaimSendsTheDirectRequestOverCleartextHttp2() =
        assertPreconnectedRequestEqualsDirect(listOf(Protocol.H2_PRIOR_KNOWLEDGE))

    private fun assertRejectedCandidateSendsNothing(protocols: List<Protocol>) {
        val server = mockServer(protocols)
        try {
            val election = election(client(protocols), sessionFor(server))
            assertTrue(election.preconnect())
            assertTrue(awaitUntil { election.preconnectConnectedAtMs != null })
            election.close()
            Thread.sleep(300)
            assertEquals(0, server.requestCount)
        } finally { server.shutdown() }
    }

    @Test fun rejectedCandidateSendsNothingOverHttp1() = assertRejectedCandidateSendsNothing(listOf(Protocol.HTTP_1_1))

    @Test fun rejectedCandidateSendsNothingOverCleartextHttp2() =
        assertRejectedCandidateSendsNothing(listOf(Protocol.H2_PRIOR_KNOWLEDGE))

    @Test fun placeholderCarriesNoCredentialBodyOrActivation() {
        val seen = AtomicReference<Request>()
        val server = mockServer()
        try {
            val client = client().newBuilder().addInterceptor { chain ->
                seen.compareAndSet(null, chain.request())
                chain.proceed(chain.request())
            }.build()
            val election = election(client, sessionFor(server))
            assertTrue(election.preconnect())
            assertTrue(awaitUntil { election.preconnectConnectedAtMs != null })
            election.close()
            val placeholder = checkNotNull(seen.get())
            assertEquals("GET", placeholder.method)
            assertNull(placeholder.header("Authorization"))
            assertNull(placeholder.body)
            assertNull(placeholder.header("X-Aegis-Detection-Age-Ms"))
            assertEquals(0, server.requestCount)
        } finally { server.shutdown() }
    }

    @Test fun releaseBeforeConnectionIsReadyWaitsForOneRequest() {
        val dnsEntered = CountDownLatch(1)
        val server = mockServer()
        try {
            val slowDns = object : Dns {
                override fun lookup(hostname: String): List<InetAddress> { dnsEntered.countDown(); Thread.sleep(150); return InetAddress.getAllByName(hostname).toList() }
            }
            election(client(resolver = slowDns), sessionFor(server)).use { election ->
                assertTrue(election.preconnect())
                assertTrue(dnsEntered.await(2, TimeUnit.SECONDS))
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .9f))
                assertEquals("preconnected_waited", election.claimTransport)
            }
            assertNotNull(server.takeRequest(2, TimeUnit.SECONDS))
            assertEquals(1, server.requestCount)
        } finally { server.shutdown() }
    }

    @Test fun failedPreconnectFallsBackToOneDirectRequest() {
        val lookups = AtomicInteger()
        val server = mockServer()
        try {
            val flakyDns = object : Dns {
                override fun lookup(hostname: String): List<InetAddress> {
                    if (lookups.incrementAndGet() == 1) throw UnknownHostException("preconnect")
                    return InetAddress.getAllByName(hostname).toList()
                }
            }
            election(client(resolver = flakyDns), sessionFor(server)).use { election ->
                assertTrue(election.preconnect())
                assertTrue(awaitUntil { lookups.get() >= 1 })
                Thread.sleep(200)
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .9f))
                assertEquals("preconnect_failed", election.claimTransport)
            }
            assertEquals(1, server.requestCount)
        } finally { server.shutdown() }
    }

    @Test fun sessionChangedBeforeClaimSendsOnlyToTheNewSession() {
        val serverA = mockServer()
        val serverB = mockServer()
        try {
            val sessionA = sessionFor(serverA, "credential-a")
            val sessionB = sessionFor(serverB, "credential-b")
            val reads = AtomicInteger()
            val preconnectRead = CountDownLatch(1)
            val readSession = {
                if (reads.incrementAndGet() == 1) { preconnectRead.countDown(); sessionA } else sessionB
            }
            election(client(), sessionA, readSession = readSession).use { election ->
                assertTrue(election.preconnect())
                assertTrue(preconnectRead.await(2, TimeUnit.SECONDS))
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .9f))
                assertEquals("preconnect_failed", election.claimTransport)
            }
            assertEquals(0, serverA.requestCount)
            assertEquals(1, serverB.requestCount)
            assertEquals("AegisNode credential-b", checkNotNull(serverB.takeRequest(2, TimeUnit.SECONDS)).getHeader("Authorization"))
        } finally { serverA.shutdown(); serverB.shutdown() }
    }

    @Test fun closeAfterReleaseWithdrawsOnceLikeTheDirectPath() {
        val received = CountDownLatch(1)
        val hold = CountDownLatch(1)
        val deleted = CountDownLatch(1)
        val server = mockServer(dispatcher = granting(received, hold, deleted))
        val executor = Executors.newSingleThreadExecutor()
        try {
            // IP literal: with retryOnConnectionFailure(false) the DELETE cannot fall back from a refused ::1.
            val session = NodeNativeSession.Session("http://127.0.0.1:${server.port}", "node", "fixture")
            val election = election(client(), session)
            assertTrue(election.preconnect())
            val claim = executor.submit<HandsFreeWakeElection.Decision> { election.claim(window, .9f) }
            assertTrue(received.await(2, TimeUnit.SECONDS))
            election.close()
            assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, claim.get(3, TimeUnit.SECONDS))
            assertTrue(deleted.await(2, TimeUnit.SECONDS))
            assertEquals("POST", checkNotNull(server.takeRequest(2, TimeUnit.SECONDS)).method)
            val withdrawal = checkNotNull(server.takeRequest(2, TimeUnit.SECONDS))
            assertEquals("DELETE", withdrawal.method)
            assertEquals("/api/nodes/me/voice-activations/${election.activationId}", withdrawal.path)
            assertEquals(2, server.requestCount)
        } finally { hold.countDown(); executor.shutdownNow(); server.shutdown() }
    }

    @Test fun abortAfterResponseCompletedReleasesItsConnection() {
        val server = mockServer()
        val client = client()
        val claimThread = AtomicReference<Thread?>()
        val calls = AtomicInteger()
        val parked = CountDownLatch(1)
        val unpark = CountDownLatch(1)
        // The 4th clock read on the claim thread follows the gate release and precedes the response wait.
        val clock = {
            if (Thread.currentThread() === claimThread.get() && calls.incrementAndGet() == 4) {
                parked.countDown()
                unpark.await(3, TimeUnit.SECONDS)
            }
            1000L
        }
        val election = HandsFreeWakeElection({ sessionFor(server) }, clock, 3000, { true }, false, client)
        val executor = Executors.newSingleThreadExecutor()
        try {
            assertTrue(election.preconnect())
            val claim = executor.submit<HandsFreeWakeElection.Decision> { claimThread.set(Thread.currentThread()); election.claim(window, .9f) }
            assertTrue(parked.await(3, TimeUnit.SECONDS))
            assertTrue(awaitUntil { server.requestCount >= 1 })
            Thread.sleep(200)
            election.close()
            assertTrue(awaitUntil { client.connectionPool.idleConnectionCount() == 1 || client.connectionPool.connectionCount() == 0 })
            unpark.countDown()
            assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, claim.get(3, TimeUnit.SECONDS))
        } finally { unpark.countDown(); executor.shutdownNow(); server.shutdown() }
    }

    @Test fun preconnectExpiredBeforeClaimSendsNothing() {
        val now = AtomicLong(1000)
        val server = mockServer()
        try {
            val election = election(client(), sessionFor(server), now)
            assertTrue(election.preconnect())
            now.set(3000)
            assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, election.claim(window, .9f))
            election.close()
            Thread.sleep(300)
            assertEquals(0, server.requestCount)
        } finally { server.shutdown() }
    }

    @Test fun idlePooledConnectionSkipsThePreconnect() {
        val server = mockServer()
        try {
            val shared = client()
            val session = sessionFor(server)
            election(shared, session).use { assertEquals(HandsFreeWakeElection.Decision.GRANTED, it.claim(window, .9f)) }
            election(shared, session).use {
                assertFalse(it.preconnect())
                assertEquals(HandsFreeWakeElection.Decision.GRANTED, it.claim(window, .9f))
                assertEquals(true, it.transportTiming?.reused)
            }
        } finally { server.shutdown() }
    }

    @Test fun preconnectReturnsWithoutWaitingForTheSessionRead() {
        val server = mockServer()
        val release = CountDownLatch(1)
        val readerThread = AtomicReference<Thread>()
        try {
            val session = sessionFor(server)
            election(client(), session, readSession = {
                readerThread.set(Thread.currentThread())
                release.await(5, TimeUnit.SECONDS)
                session
            }).use { election ->
                val started = System.nanoTime()
                assertTrue(election.preconnect())
                assertTrue((System.nanoTime() - started) / 1_000_000 < 100)
                assertTrue(awaitUntil { readerThread.get() != null })
                assertNotSame(Thread.currentThread(), readerThread.get())
                release.countDown()
            }
        } finally { release.countDown(); server.shutdown() }
    }

    @Test fun preconnectedClaimBeatsDirectClaimWhenTheConnectionIsSlow() {
        val server = mockServer()
        val slowDns = object : Dns {
            override fun lookup(hostname: String): List<InetAddress> { Thread.sleep(150); return InetAddress.getAllByName(hostname).toList() }
        }
        val direct = mutableListOf<Long>()
        val early = mutableListOf<Long>()
        try {
            repeat(15) {
                val session = sessionFor(server)
                election(client(resolver = slowDns), session).use { election ->
                    val started = System.nanoTime()
                    assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .9f))
                    direct += (System.nanoTime() - started) / 1_000_000
                }
                election(client(resolver = slowDns), session).use { election ->
                    assertTrue(election.preconnect())
                    Thread.sleep(250)
                    val started = System.nanoTime()
                    assertEquals(HandsFreeWakeElection.Decision.GRANTED, election.claim(window, .9f))
                    early += (System.nanoTime() - started) / 1_000_000
                }
            }
        } finally { server.shutdown() }
        val directMedian = direct.sorted()[direct.size / 2]
        val earlyMedian = early.sorted()[early.size / 2]
        println("T11 direct median=${directMedian}ms max=${direct.maxOrNull()}ms; preconnected median=${earlyMedian}ms max=${early.maxOrNull()}ms")
        assertTrue("preconnected median $earlyMedian vs direct $directMedian", earlyMedian + 100 <= directMedian)
    }

    private fun delayedGrant(delayMs: Long) = object : Dispatcher() {
        override fun dispatch(request: RecordedRequest): MockResponse {
            if (request.method == "DELETE") return MockResponse().setResponseCode(200)
            val activationId = JSONObject(request.body.clone().readUtf8()).getString("activationId")
            return MockResponse().setHeadersDelay(delayMs, TimeUnit.MILLISECONDS)
                .setBody(JSONObject().put("activationId", activationId).put("decision", "granted").toString())
        }
    }

    private fun realClock() = { System.nanoTime() / 1_000_000 }
    private fun inMs(ms: Long) = realClock()() + ms // the deadline is an absolute clock reading

    @Test fun lateResponseOnTheEarlyPathIsUnavailableWithinTheDeadlineMargin() {
        val server = mockServer(dispatcher = delayedGrant(1500))
        val shared = client()
        try {
            HandsFreeWakeElection({ sessionFor(server) }, realClock(), inMs(400), { true }, false, shared).use { election ->
                assertTrue(election.preconnect())
                assertTrue(awaitUntil { election.preconnectConnectedAtMs != null })
                val started = System.nanoTime()
                assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, election.claim(window, .9f))
                val tookMs = (System.nanoTime() - started) / 1_000_000
                println("T1 claim returned after ${tookMs}ms")
                assertTrue("claim took $tookMs ms", tookMs <= 800)
                assertEquals(1, server.requestCount)
                assertEquals("POST", checkNotNull(server.takeRequest(1, TimeUnit.SECONDS)).method)
                election.close()
            }
            assertTrue(awaitUntil { shared.connectionPool.connectionCount() == shared.connectionPool.idleConnectionCount() })
        } finally { server.shutdown() }
    }

    @Test fun grantedResponseArrivingAfterTheDeadlineIsRefusedOnTheEarlyPath() {
        val server = mockServer(dispatcher = delayedGrant(500))
        try {
            HandsFreeWakeElection({ sessionFor(server) }, realClock(), inMs(300), { true }, false, client()).use { election ->
                assertTrue(election.preconnect())
                assertTrue(awaitUntil { election.preconnectConnectedAtMs != null })
                assertEquals(HandsFreeWakeElection.Decision.UNAVAILABLE, election.claim(window, .9f))
                assertFalse(election.canActivate())
            }
        } finally { server.shutdown() }
    }

    @Test fun unclaimedUnclosedElectionReturnsItsConnectionAfterTheDeadline() {
        val server = mockServer()
        val shared = client()
        try {
            val election = HandsFreeWakeElection({ sessionFor(server) }, realClock(), inMs(300), { true }, false, shared)
            assertTrue(election.preconnect())
            assertTrue(awaitUntil { election.preconnectConnectedAtMs != null })
            assertTrue(awaitUntil(1300) { shared.connectionPool.connectionCount() == shared.connectionPool.idleConnectionCount() })
            assertEquals(0, server.requestCount)
            election.close()
            Thread.sleep(200)
            assertEquals(0, server.requestCount)
        } finally { server.shutdown() }
    }
}
