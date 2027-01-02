package com.aegis.node

import java.io.File
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean

// Native camera captures. A marker file in the capture directory remembers the pending photo,
// so the result still finds its file after the activity is recreated.
internal object CameraCapture {
    sealed interface Outcome {
        object Cancelled : Outcome
        // A confirmed photo that could not be used; the code names the step (no personal data).
        class Failed(val code: String) : Outcome
        class Photo(val file: File) : Outcome
    }

    private const val MARKER = "pending.txt"
    private val NAME = Regex("photo-[0-9a-f-]{36}\\.jpg")
    private val swept = AtomicBoolean(false)

    fun directory(cacheDir: File): File = File(cacheDir, "camera-capture").apply { mkdirs() }

    // A new capture replaces an unfinished one; photos already attached stay until released.
    fun begin(dir: File): File {
        claim(dir)?.delete()
        val file = File(dir, "photo-${UUID.randomUUID()}.jpg")
        File(dir, MARKER).writeText(file.name)
        return file
    }

    // Returns the pending file once and clears the marker. The file may not exist (the camera wrote nothing).
    fun claim(dir: File): File? {
        val marker = File(dir, MARKER)
        if (!marker.isFile) return null
        val name = marker.readText().trim()
        marker.delete()
        return File(dir, name).takeIf { name.matches(NAME) }
    }

    // The written file decides, not the result code: some cameras answer RESULT_CANCELED after saving.
    // No file is never silent: a camera that lost the photo and a real cancel look the same here, so the code says which step ended it.
    // C cancelled answer and no photo.
    // M marker missing, A file absent, V file empty, R unreadable, T too large.
    fun finish(dir: File, resultOk: Boolean, maxBytes: Long, fromResult: (File) -> Unit = {}): Outcome {
        val file = claim(dir) ?: return if (resultOk) Outcome.Failed("M") else Outcome.Cancelled
        val existed = file.exists()
        if (file.length() == 0L) runCatching { fromResult(file) }
        if (file.length() == 0L) {
            file.delete()
            return Outcome.Failed(if (!resultOk) "C" else if (existed) "V" else "A")
        }
        if (!file.canRead()) { file.delete(); return Outcome.Failed("R") }
        if (file.length() > maxBytes) { file.delete(); return Outcome.Failed("T") }
        return Outcome.Photo(file)
    }

    // Deletes photos left by a previous process. The pending capture is kept: its result is still due.
    fun sweep(dir: File) {
        val pending = File(dir, MARKER).takeIf { it.isFile }?.readText()?.trim()
        dir.listFiles()?.forEach { if (it.name.matches(NAME) && it.name != pending) it.delete() }
    }

    // Once per process: a recreated activity in the same process still owns its photos.
    fun sweepOncePerProcess(dir: File) {
        if (swept.compareAndSet(false, true)) sweep(dir)
    }
}
