package com.aegis.node

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.Properties

/** Differential check: writes each fixture's score through the original score() entry point, as raw float bits. */
class NodeHandsFreeVerifierScoreDumpTest {
    @Test fun writesOneScoreLinePerFixtureWhenRequested() {
        val out=System.getenv("AEGIS_WAKE_VERIFIER_SCORE_DUMP")
        assumeTrue("Score dump skipped: set AEGIS_WAKE_VERIFIER_SCORE_DUMP=<file> to write fixture score bits",!out.isNullOrEmpty())
        val root=System.getenv("AEGIS_WAKE_VERIFIER_FIXTURES")?.let(::File)
        assumeTrue("Private verifier fixtures absent; supply AEGIS_WAKE_VERIFIER_FIXTURES",root?.isDirectory==true)
        val models=System.getenv("AEGIS_WAKE_VERIFIER_MODELS")?.let(::File)?:File(root!!.parentFile,"package-v1/model")
        val names=File(root!!,"cases.txt").readLines().filter(String::isNotBlank).sorted()
        val lines=HandsFreeWakeVerifier(File(models,"melspectrogram.onnx").readBytes(),
            File(models,"embedding_model.onnx").readBytes(),File(models,"aegis.onnx").readBytes(),
            File(models,"initial_features.f32le").readBytes()).use { detector->
            names.map { name->
                val details=Properties().apply{ File(root,"$name.properties").inputStream().use{load(it)} }
                val buffer=ByteBuffer.wrap(File(root,"$name.pcm").readBytes()).order(ByteOrder.LITTLE_ENDIAN).asShortBuffer()
                val samples=ShortArray(buffer.remaining()).also{buffer.get(it)}
                val score=detector.score(samples,samples.size,details.getProperty("candidateSample").toInt())
                "$name ${"%08x".format(score.toRawBits())}"
            }
        }
        File(out!!).writeText(lines.joinToString("\n",postfix="\n"))
    }
}
