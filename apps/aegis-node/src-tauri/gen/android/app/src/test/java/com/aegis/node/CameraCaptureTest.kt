package com.aegis.node

import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class CameraCaptureTest {
    @get:Rule val folder = TemporaryFolder()
    private val max = 1024L

    private fun dir(): File = folder.root

    private fun writeCamera(file: File, bytes: Int) = file.writeBytes(ByteArray(bytes) { 7 })

    @Test
    fun resultIsFoundAfterRecreation() {
        val dir = dir()
        val target = CameraCapture.begin(dir)
        writeCamera(target, 100)
        // A recreated activity has no memory of target; only the marker in the directory is left.
        val outcome = CameraCapture.finish(dir, saved = true, maxBytes = max)
        assertTrue(outcome is CameraCapture.Outcome.Photo)
        assertEquals(target, (outcome as CameraCapture.Outcome.Photo).file)
        assertTrue(target.isFile)
        assertFalse(File(dir, "pending.txt").exists())
    }

    @Test
    fun cancelledCaptureLeavesNothing() {
        val dir = dir()
        val target = CameraCapture.begin(dir)
        writeCamera(target, 50) // a camera may leave partial bytes before the user backs out
        assertEquals(CameraCapture.Outcome.Cancelled, CameraCapture.finish(dir, saved = false, maxBytes = max))
        assertFalse(target.exists())
        assertNull(CameraCapture.claim(dir))
    }

    @Test
    fun savedEmptyFileIsUnreadable() {
        val dir = dir()
        val target = CameraCapture.begin(dir)
        target.createNewFile()
        assertEquals(CameraCapture.Outcome.Unreadable, CameraCapture.finish(dir, saved = true, maxBytes = max))
        assertFalse(target.exists())
    }

    @Test
    fun twoCapturesInARowKeepBothPhotos() {
        val dir = dir()
        val first = CameraCapture.begin(dir)
        writeCamera(first, 10)
        val firstOutcome = CameraCapture.finish(dir, saved = true, maxBytes = max) as CameraCapture.Outcome.Photo
        val second = CameraCapture.begin(dir)
        writeCamera(second, 20)
        val secondOutcome = CameraCapture.finish(dir, saved = true, maxBytes = max) as CameraCapture.Outcome.Photo
        assertTrue(first != second)
        assertEquals(first, firstOutcome.file)
        assertEquals(second, secondOutcome.file)
        assertTrue(first.isFile && second.isFile)
    }

    @Test
    fun unfinishedCaptureIsReplacedAndRemoved() {
        val dir = dir()
        val abandoned = CameraCapture.begin(dir)
        writeCamera(abandoned, 5)
        CameraCapture.begin(dir)
        assertFalse(abandoned.exists())
    }

    @Test
    fun bigPhotoOverLimitIsRejectedAndDeleted() {
        val dir = dir()
        val target = CameraCapture.begin(dir)
        writeCamera(target, (max + 1).toInt())
        assertEquals(CameraCapture.Outcome.Unreadable, CameraCapture.finish(dir, saved = true, maxBytes = max))
        assertFalse(target.exists())
    }

    @Test
    fun forgedMarkerNameIsIgnored() {
        val dir = dir()
        File(dir, "pending.txt").writeText("../secret.jpg")
        assertNull(CameraCapture.claim(dir))
        assertFalse(File(dir, "pending.txt").exists())
    }

    @Test
    fun sweepRemovesStalePhotosButKeepsPendingOne() {
        val dir = dir()
        val stale = File(dir, "photo-00000000-0000-0000-0000-000000000001.jpg").apply { writeText("old") }
        val pending = CameraCapture.begin(dir)
        writeCamera(pending, 3)
        CameraCapture.sweep(dir)
        assertFalse(stale.exists())
        assertTrue(pending.exists())
    }

    private fun source(relative: String): String {
        val path = "src/main/$relative"
        return listOf(File(path), File("app/$path"), File("apps/aegis-node/src-tauri/gen/android/app/$path"))
            .first { it.isFile }.readText()
    }

    // The plugin singleton keeps its first activity forever; launching from it loses every photo after a recreation.
    @Test
    fun takePhotoLaunchesFromTheLiveActivity() {
        val plugin = source("java/com/aegis/node/NodeNotificationsPlugin.kt")
        val command = plugin.substringAfter("fun takePhoto").substringBefore("@Command fun takeSharedAttachments")
        assertTrue(command.contains("PluginManager.activity as MainActivity"))
        assertFalse(command.contains("activity as MainActivity)"))
        assertFalse(command.contains("getUriForFile(activity"))
    }

    // A double tap must not open two cameras: the second one would claim the first one's marker.
    @Test
    fun secondTapWhileTheCameraIsOpenDoesNothing() {
        val command = source("java/com/aegis/node/NodeNotificationsPlugin.kt")
            .substringAfter("fun takePhoto").substringBefore("@Command fun takeSharedAttachments")
        assertTrue(command.indexOf("if(live.photoOpen)") in 0 until command.indexOf("CameraCapture.begin"))
        assertTrue(source("java/com/aegis/node/MainActivity.kt").contains("photoOpen=false"))
    }

    // ACTION_IMAGE_CAPTURE fails with a security error if the app declares CAMERA without it being granted.
    @Test
    fun launcherIsRegisteredWithFixedKeyAtConstruction() {
        val main = source("java/com/aegis/node/MainActivity.kt")
        assertTrue(main.contains("val takePhotoLauncher = activityResultRegistry.register(\"aegis-take-photo\""))
        assertFalse(main.contains("registerForActivityResult(ActivityResultContracts.TakePicture"))
    }

    @Test
    fun manifestNeverDeclaresCameraPermission() {
        val manifest = source("AndroidManifest.xml")
        val camera = manifest.lines().filter { it.contains("permission.CAMERA") }
        assertTrue(camera.isNotEmpty() && camera.all { it.contains("tools:node=\"remove\"") })
        assertTrue(manifest.contains("android.media.action.IMAGE_CAPTURE"))
    }
}
