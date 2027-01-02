package com.aegis.node

import java.io.IOException
import okhttp3.OkHttpClient
import okhttp3.Request

/** A failure with a sentence the owner can read as it is. */
internal class HandsFreeModelDownloadException(message:String):Exception(message)

/** Fetches the private detector bundle from the paired server; nothing is kept unless the pinned digest matches. */
internal object HandsFreeModelDownload {
    const val BUNDLE_SHA256="3502c2bf98200daaec17b772f273942064ba3fd7431d62b21fdd77fb9f33c719"
    fun fetch(origin:String,credential:String,client:OkHttpClient=NodeHandsFreeBackend.transport,digest:String=BUNDLE_SHA256):ByteArray {
        val request=Request.Builder().url(origin.trimEnd('/')+"/api/nodes/wake-model").header("Authorization","AegisNode "+credential).build()
        val bytes=try {
            client.newCall(request).execute().use { response->
                when {
                    response.code==404 -> throw HandsFreeModelDownloadException("O seu servidor ainda não tem o detector. Importe o arquivo.")
                    !response.isSuccessful -> throw HandsFreeModelDownloadException("O servidor não entregou o detector. Tente de novo ou importe o arquivo.")
                }
                response.body!!.byteStream().readBytesBounded(HandsFreeModelBundle.MAX_BYTES)
            }
        }catch(error:HandsFreeModelDownloadException){throw error}
        catch(_:IOException){throw HandsFreeModelDownloadException("Sem conexão com o seu servidor. Tente de novo ou importe o arquivo.")}
        catch(_:IllegalArgumentException){throw HandsFreeModelDownloadException("O detector recebido é grande demais. Importe o arquivo.")}
        if(handsFreeModelSha256(bytes)!=digest){bytes.fill(0);throw HandsFreeModelDownloadException("O detector recebido não confere. Importe o arquivo.")}
        return bytes
    }
}
