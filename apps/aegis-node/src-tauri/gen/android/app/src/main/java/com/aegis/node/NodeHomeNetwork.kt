package com.aegis.node

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.location.LocationManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.wifi.SupplicantState
import android.net.wifi.WifiManager
import android.os.Build
import android.os.SystemClock
import androidx.core.content.ContextCompat
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.OutOfQuotaPolicy
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import androidx.work.workDataOf
import org.json.JSONObject
import java.util.Locale

internal class HomeWifiIdentity private constructor(ssid: String, bssid: String) {
  companion object {
    private val bssidPattern = Regex("([0-9a-f]{2}:){5}[0-9a-f]{2}")

    fun read(ssid: String?, bssid: String?): HomeWifiIdentity? {
      val name = ssid?.removeSurrounding("\"")?.takeIf {
        it.isNotEmpty() && it != WifiManager.UNKNOWN_SSID
      } ?: return null
      val accessPoint = bssid?.lowercase(Locale.ROOT)?.takeIf {
        bssidPattern.matches(it) && it !in setOf("00:00:00:00:00:00", "02:00:00:00:00:00", "ff:ff:ff:ff:ff:ff")
      } ?: return null
      return HomeWifiIdentity(name, accessPoint)
    }
  }

  private val networkFingerprint = NodeBackgroundWork.fingerprint(ssid)
  val key = "$networkFingerprint:${NodeBackgroundWork.fingerprint("$ssid\u0000$bssid")}"

  fun presence(registered: Set<String>): String = when {
    key in registered -> "home"
    registered.isEmpty() || registered.any { it.startsWith("$networkFingerprint:") } -> "unknown"
    else -> "away"
  }
}

internal object NodeHomeNetwork {
  const val MAX_OBSERVATION_AGE_MILLIS = 20_000L
  private const val MAX_ACCESS_POINTS = 16
  private const val SCOPE_KEY = "scope"
  private const val POINTS_KEY = "accessPoints"
  private val lock = Any()

  private fun prefs(context: Context) = context.getSharedPreferences("aegis-home-wifi-v1", Context.MODE_PRIVATE)
  private fun points(context: Context, scope: String?): Set<String> {
    val prefs = prefs(context)
    return if (scope != null && prefs.getString(SCOPE_KEY, null) == scope)
      prefs.getStringSet(POINTS_KEY, null)?.toSet().orEmpty()
    else emptySet()
  }

  private fun hasPermission(context: Context, permission: String): Boolean =
    ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED
  private fun precise(context: Context): Boolean = hasPermission(context, Manifest.permission.ACCESS_FINE_LOCATION)
  private fun background(context: Context): Boolean = precise(context) &&
    (Build.VERSION.SDK_INT < 29 || hasPermission(context, Manifest.permission.ACCESS_BACKGROUND_LOCATION))

  private fun locationEnabled(context: Context): Boolean {
    val manager = context.getSystemService(LocationManager::class.java)
    return if (Build.VERSION.SDK_INT >= 28) manager.isLocationEnabled
    else manager.isProviderEnabled(LocationManager.GPS_PROVIDER) || manager.isProviderEnabled(LocationManager.NETWORK_PROVIDER)
  }

  // Only the current Internet-providing Wi-Fi connection of this app can prove home.
  // The synchronous ConnectivityManager API redacts WifiInfo even with permission.
  // getConnectionInfo remains supported for compatibility and avoids waiting on a callback during audio checks.
  @Suppress("DEPRECATION")
  private fun current(context: Context): HomeWifiIdentity? = runCatching {
    if (!precise(context) || !locationEnabled(context)) return null
    val app = context.applicationContext
    val manager = app.getSystemService(ConnectivityManager::class.java)
    val network = manager.activeNetwork ?: return null
    val capabilities = manager.getNetworkCapabilities(network) ?: return null
    if (!capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
      !capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN) ||
      !capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) return null
    val wifi = app.getSystemService(WifiManager::class.java).connectionInfo ?: return null
    if (wifi.supplicantState != SupplicantState.COMPLETED || manager.activeNetwork != network) return null
    HomeWifiIdentity.read(wifi.ssid, wifi.bssid)
  }.getOrNull()

  fun status(context: Context): JSONObject {
    val scope = NodeNativeSession.read(context)?.nodeId
    val registered = points(context, scope)
    val active = if (scope != null) current(context) else null
    return JSONObject()
      .put("supported", true)
      .put("paired", scope != null)
      .put("configured", registered.isNotEmpty())
      .put("canSave", scope != null && active != null &&
        (registered.size < MAX_ACCESS_POINTS || active.key in registered))
      .put("preciseLocation", precise(context))
      .put("backgroundLocation", background(context))
      .put("locationEnabled", runCatching { locationEnabled(context) }.getOrDefault(false))
      .put("state", active?.presence(registered) ?: "unknown")
      .put("accessPointCount", registered.size)
  }

  fun save(context: Context): JSONObject {
    val scope = NodeNativeSession.read(context)?.nodeId
    val active = if (scope != null) current(context) else null
    val saved = synchronized(lock) {
      if (scope == null || active == null || NodeNativeSession.read(context)?.nodeId != scope) false
      else {
        val updated = points(context, scope) + active.key
        updated.size <= MAX_ACCESS_POINTS &&
          prefs(context).edit().putString(SCOPE_KEY, scope).putStringSet(POINTS_KEY, updated).commit()
      }
    }
    return status(context).put("saved", saved)
  }

  fun clear(context: Context): JSONObject {
    val cleared = synchronized(lock) { prefs(context).edit().clear().commit() }
    return status(context).put("cleared", cleared)
  }

  fun canSpeak(context: Context): Boolean {
    val scope = NodeNativeSession.read(context)?.nodeId ?: return false
    val registered = points(context, scope)
    return registered.isNotEmpty() && current(context)?.presence(registered) == "home"
  }

  fun enqueue(context: Context, scope: String, reminder: NodeReminderActions.Presentation) {
    if (points(context, scope).isEmpty() || reminder.generation !in 1L..Int.MAX_VALUE.toLong()) return
    val request = OneTimeWorkRequestBuilder<NodeHomeObservationWorker>()
      .setInputData(workDataOf(
        "scope" to scope,
        "reminderId" to reminder.id,
        "generation" to reminder.generation.toInt(),
        "requestedAt" to SystemClock.elapsedRealtime(),
      ))
    // High-priority FCM allows immediate expedited work. Older Android versions would show a second notification for it.
    if (Build.VERSION.SDK_INT >= 31) request.setExpedited(OutOfQuotaPolicy.RUN_AS_NON_EXPEDITED_WORK_REQUEST)
    WorkManager.getInstance(context).enqueueUniqueWork(
      "aegis-home-$scope-${reminder.id}-${reminder.generation}",
      ExistingWorkPolicy.KEEP,
      request.build(),
    )
  }

  fun observe(context: Context, scope: String, reminderId: String, generation: Int) {
    val registered = points(context, scope)
    if (registered.isEmpty() || NodeNativeSession.read(context)?.nodeId != scope) return
    val state = if (background(context)) current(context)?.presence(registered) ?: "unknown" else "unknown"
    NodeNativeSession.call(context, "POST", "/api/nodes/reminders/home-observation",
      JSONObject().put("reminderId", reminderId).put("generation", generation).put("state", state),
      expectedScope = scope, connectTimeoutMillis = 3_000, readTimeoutMillis = 4_000)
  }
}

class NodeHomeObservationWorker(context: Context, parameters: WorkerParameters) : Worker(context, parameters) {
  override fun doWork(): Result {
    val requestedAt = inputData.getLong("requestedAt", -1)
    val age = SystemClock.elapsedRealtime() - requestedAt
    if (requestedAt < 0 || age !in 0L..NodeHomeNetwork.MAX_OBSERVATION_AGE_MILLIS) return Result.success()
    val scope = inputData.getString("scope") ?: return Result.success()
    val reminderId = inputData.getString("reminderId") ?: return Result.success()
    val generation = inputData.getInt("generation", 0)
    if (generation < 1) return Result.success()
    return try {
      NodeHomeNetwork.observe(applicationContext, scope, reminderId, generation)
      Result.success()
    } catch (_: Exception) {
      // The visual has already been delivered. A late retry would no longer prove presence.
      Result.failure()
    }
  }
}
