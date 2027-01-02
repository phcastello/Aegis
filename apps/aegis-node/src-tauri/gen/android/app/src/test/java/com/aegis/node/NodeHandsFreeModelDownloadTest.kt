package com.aegis.node

import okhttp3.OkHttpClient
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

class NodeHandsFreeModelDownloadTest {
    private fun serve(code:Int,body:ByteArray,block:(String)->Unit) {
        val seen=mutableListOf<String>()
        val server=java.net.ServerSocket(0,1,java.net.InetAddress.getByName("127.0.0.1"))
        val thread=Thread {
            try {
                server.accept().use { socket->
                    val lines=socket.getInputStream().bufferedReader().lineSequence().takeWhile{it.isNotEmpty()}.toList()
                    lines.firstOrNull{it.startsWith("Authorization:")}?.let{seen.add(it.substringAfter(": "))}
                    val head="HTTP/1.1 $code X\r\nContent-Length: ${body.size}\r\nConnection: close\r\n\r\n"
                    socket.getOutputStream().apply{write(head.toByteArray());write(body);flush()}
                }
            } catch (_:java.io.IOException) {}
        }.apply{isDaemon=true;start()}
        try{block("http://127.0.0.1:"+server.localPort+"/");thread.join(2000);assertEquals(listOf("AegisNode secret"),seen)}finally{server.close()}
    }
    private fun failure(origin:String,digest:String=HandsFreeModelDownload.BUNDLE_SHA256):String {
        try{HandsFreeModelDownload.fetch(origin,"secret",OkHttpClient(),digest);fail("expected a failure")}
        catch(error:HandsFreeModelDownloadException){return error.message!!}
        return ""
    }

    @Test fun `a bundle with the pinned digest is returned and sent with the node credential`() {
        val bundle=byteArrayOf(1,2,3,4)
        serve(200,bundle){origin->assertArrayEquals(bundle,HandsFreeModelDownload.fetch(origin,"secret",OkHttpClient(),handsFreeModelSha256(bundle)))}
    }
    @Test fun `a wrong digest is refused so nothing is installed`() =
        serve(200,byteArrayOf(1,2,3,4)){origin->assertTrue(failure(origin).contains("não confere"))}
    @Test fun `a server without the detector says so`() =
        serve(404,ByteArray(0)){origin->assertTrue(failure(origin).contains("ainda não tem"))}
    @Test fun `a bundle over the size cap is refused`() =
        serve(200,ByteArray(HandsFreeModelBundle.MAX_BYTES+1)){origin->assertTrue(failure(origin).contains("grande demais"))}
    @Test fun `an unreachable server is reported as offline`() {
        assertTrue(failure("http://127.0.0.1:1/").contains("Sem conexão"))
    }

    @Test fun turningListeningOnNeverFetchesOnTheCallingThreadAndListensAfterTheInstall() {
        val jobs=ArrayDeque<Runnable>();val events=mutableListOf<String>();var installs=true
        val flow=HandsFreeModelFetch({jobs.add(it)},{it.run()},{events.add("begin")},{events.add("fetch");installs},{events.add("listen:$it")})
        flow.start(false);flow.start(false)
        assertEquals(listOf("begin"),events);assertEquals(1,jobs.size)
        jobs.removeFirst().run();assertEquals(listOf("begin","fetch","listen:false"),events)
        events.clear();flow.start(false);flow.cancel();jobs.removeFirst().run()
        assertEquals("turned off during the download",listOf("begin","fetch"),events)
        events.clear();installs=false;flow.start(true);jobs.removeFirst().run()
        assertEquals("a failure leaves listening off",listOf("begin","fetch"),events)
    }
}
