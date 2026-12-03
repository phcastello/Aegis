package com.aegis.node

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.location.LocationManager
import android.net.ConnectivityManager
import android.net.Network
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
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant
import java.time.ZoneId
import java.util.Locale

internal data class HomeQuietHours(val startMinutes: Int, val endMinutes: Int) {
  init { require(startMinutes in 0..1439 && endMinutes in 0..1439 && startMinutes != endMinutes) }

  private fun includes(minute: Int): Boolean = if (startMinutes < endMinutes) {
    minute in startMinutes until endMinutes
  } else {
    minute >= startMinutes || minute < endMinutes
  }

  fun requiresPrivateAudio(now: Instant, zone: ZoneId): Boolean {
    val end = now.plusSeconds(60)
    fun isQuiet(at: Instant): Boolean {
      val local = at.atZone(zone)
      return includes(local.hour * 60 + local.minute)
    }
    // The window covers the lifetime of the report plus the maximum playback time.
    if (isQuiet(now) || isQuiet(end)) return true
    // The range can skip or repeat local minutes at a time zone transition.
    val transition = zone.rules.nextTransition(now)?.instant ?: return false
    return transition <= end && (isQuiet(transition.minusNanos(1)) || isQuiet(transition))
  }

  companion object { val Default = HomeQuietHours(22 * 60, 7 * 60) }
}

internal class HomeWifiIdentity private constructor(ssid: String, bssid: String) {
  companion object {
    private val bssidPattern = Regex("([0-9a-f]{2}:){5}[0-9a-f]{2}")
    private val hiddenDisplayCharacters = Regex("[\\p{Cc}\\p{Cf}]")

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

  val networkId = NodeBackgroundWork.fingerprint(ssid)
  val displayName = ssid.replace(hiddenDisplayCharacters, "").trim().take(48)
  val key = "$networkId:${NodeBackgroundWork.fingerprint("$ssid\u0000$bssid")}"

  fun presence(registered: Set<String>): String = when {
    key in registered -> "home"
    registered.isEmpty() || registered.any { it.startsWith("$networkId:") } -> "unknown"
    else -> "away"
  }
}

internal fun hasHomeWifiRoute(internet: Boolean, wifi: Boolean, vpn: Boolean, underlyingWifi: () -> Boolean): Boolean =
  internet && (wifi || vpn && underlyingWifi())

internal object NodeHomeNetwork {
  const val MAX_OBSERVATION_AGE_MILLIS = 20_000L
  private const val MAX_ACCESS_POINTS = 16
  private const val SCOPE_KEY = "scope"
  private const val POINTS_KEY = "accessPoints"
  private const val NAMES_KEY = "networkNames"
  private const val QUIET_HOURS_KEY = "quietHours"
  private val networkIdPattern = Regex("[0-9a-f]{64}")
  private val lock = Any()

  private fun prefs(context: Context) = context.getSharedPreferences("aegis-home-wifi-v1", Context.MODE_PRIVATE)
  private fun points(context: Context, scope: String?): Set<String> {
    val prefs = prefs(context)
    return if (scope != null && prefs.getString(SCOPE_KEY, null) == scope)
      prefs.getStringSet(POINTS_KEY, null)?.toSet().orEmpty()
    else emptySet()
  }
  private fun scopedJson(context: Context, scope: String?, key: String): JSONObject {
    val prefs = prefs(context)
    return if (scope != null && prefs.getString(SCOPE_KEY, null) == scope)
      runCatching { JSONObject(prefs.getString(key, "{}") ?: "{}") }.getOrDefault(JSONObject())
    else JSONObject()
  }

  private fun quietHours(settings: JSONObject, networkId: String): HomeQuietHours? {
    if (!settings.has(networkId)) return HomeQuietHours.Default
    val stored = settings.optJSONObject(networkId) ?: return null
    return runCatching { HomeQuietHours(stored.getInt("start"), stored.getInt("end")) }.getOrNull()
  }

  private fun needsPrivateAudio(context: Context, scope: String, networkId: String): Boolean =
    runCatching {
      quietHours(scopedJson(context, scope, QUIET_HOURS_KEY), networkId)
        ?.requiresPrivateAudio(Instant.now(), ZoneId.systemDefault()) != false
    }.getOrDefault(true)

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

  @Suppress("DEPRECATION")
  private fun usesWifi(manager: ConnectivityManager, network: Network): Boolean {
    val capabilities = manager.getNetworkCapabilities(network) ?: return false
    return hasHomeWifiRoute(
      capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET),
      capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI),
      capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN),
    ) {
      // The default VPN can report its upstream here even if its transports omit Wi-Fi.
      manager.activeNetworkInfo?.let { it.type == ConnectivityManager.TYPE_WIFI && it.isConnected } == true
    }
  }

  // Only the current Internet-providing Wi-Fi connection of this app can prove home, including through a VPN.
  // The synchronous ConnectivityManager API redacts WifiInfo even with permission.
  // getConnectionInfo remains supported for compatibility and avoids waiting on a callback during audio checks.
  @Suppress("DEPRECATION")
  private fun current(context: Context): HomeWifiIdentity? = runCatching {
    if (!precise(context) || !locationEnabled(context)) return null
    val app = context.applicationContext
    val manager = app.getSystemService(ConnectivityManager::class.java)
    val network = manager.activeNetwork ?: return null
    if (!usesWifi(manager, network)) return null
    val wifi = app.getSystemService(WifiManager::class.java).connectionInfo ?: return null
    // A VPN keeps the same handle when switching from Wi-Fi to mobile data.
    if (wifi.supplicantState != SupplicantState.COMPLETED ||
      manager.activeNetwork != network || !usesWifi(manager, network)) return null
    HomeWifiIdentity.read(wifi.ssid, wifi.bssid)
  }.getOrNull()

  fun status(context: Context): JSONObject {
    val scope = NodeNativeSession.read(context)?.nodeId
    val registered = points(context, scope)
    val active = if (scope != null) current(context) else null
    val names = scopedJson(context, scope, NAMES_KEY)
    val schedules = scopedJson(context, scope, QUIET_HOURS_KEY)
    val networks = JSONArray()
    registered.groupingBy { it.substringBefore(':') }.eachCount().toSortedMap().forEach { (id, count) ->
      val label = names.optString(id).ifEmpty { active?.takeIf { it.networkId == id }?.displayName.orEmpty() }
      val schedule = quietHours(schedules, id) ?: HomeQuietHours.Default
      networks.put(JSONObject().put("id", id).put("name", label.takeIf(String::isNotEmpty) ?: JSONObject.NULL)
        .put("accessPointCount", count)
        .put("quietStartMinutes", schedule.startMinutes).put("quietEndMinutes", schedule.endMinutes))
    }
    return JSONObject()
      .put("supported", true)
      .put("paired", scope != null)
      .put("configured", registered.isNotEmpty())
      .put("wifiIdentified", active != null)
      .put("canSave", scope != null && active != null &&
        (registered.size < MAX_ACCESS_POINTS || active.key in registered))
      .put("preciseLocation", precise(context))
      .put("backgroundLocation", background(context))
      .put("locationEnabled", runCatching { locationEnabled(context) }.getOrDefault(false))
      .put("state", active?.presence(registered) ?: "unknown")
      .put("accessPointCount", registered.size)
      .put("networks", networks)
  }

  fun save(context: Context): JSONObject {
    val scope = NodeNativeSession.read(context)?.nodeId
    val active = if (scope != null) current(context) else null
    val saved = synchronized(lock) {
      if (scope == null || active == null || NodeNativeSession.read(context)?.nodeId != scope) false
      else {
        val updated = points(context, scope) + active.key
        val labels = scopedJson(context, scope, NAMES_KEY).put(active.networkId, active.displayName)
        val schedules = scopedJson(context, scope, QUIET_HOURS_KEY)
        updated.size <= MAX_ACCESS_POINTS &&
          prefs(context).edit().putString(SCOPE_KEY, scope).putStringSet(POINTS_KEY, updated)
            .putString(NAMES_KEY, labels.toString()).putString(QUIET_HOURS_KEY, schedules.toString()).commit()
      }
    }
    return status(context).put("saved", saved)
  }

  fun remove(context: Context, networkId: String): JSONObject {
    require(networkIdPattern.matches(networkId))
    val scope = NodeNativeSession.read(context)?.nodeId
    val removed = synchronized(lock) {
      if (scope == null || NodeNativeSession.read(context)?.nodeId != scope) false
      else {
        val registered = points(context, scope)
        val updated = registered.filterNot { it.startsWith("$networkId:") }.toSet()
        if (updated.size == registered.size) false
        else {
          val labels = scopedJson(context, scope, NAMES_KEY)
          val schedules = scopedJson(context, scope, QUIET_HOURS_KEY)
          labels.remove(networkId)
          schedules.remove(networkId)
          prefs(context).edit().putStringSet(POINTS_KEY, updated).putString(NAMES_KEY, labels.toString())
            .putString(QUIET_HOURS_KEY, schedules.toString()).commit()
        }
      }
    }
    return status(context).put("removed", removed)
  }

  fun setQuietHours(context: Context, networkId: String, schedule: HomeQuietHours): JSONObject {
    require(networkIdPattern.matches(networkId))
    val scope = NodeNativeSession.read(context)?.nodeId
    val saved = synchronized(lock) {
      if (scope == null || NodeNativeSession.read(context)?.nodeId != scope ||
        points(context, scope).none { it.startsWith("$networkId:") }) false
      else {
        val schedules = scopedJson(context, scope, QUIET_HOURS_KEY)
        schedules.put(networkId, JSONObject().put("start", schedule.startMinutes).put("end", schedule.endMinutes))
        prefs(context).edit().putString(QUIET_HOURS_KEY, schedules.toString()).commit()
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
    val active = current(context) ?: return false
    return synchronized(lock) {
      active.presence(points(context, scope)) == "home" && !needsPrivateAudio(context, scope, active.networkId)
    }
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
    if (NodeNativeSession.read(context)?.nodeId != scope) return
    val active = if (background(context)) current(context) else null
    val payload = synchronized(lock) {
      val registered = points(context, scope)
      if (registered.isEmpty()) return
      val state = active?.presence(registered) ?: "unknown"
      JSONObject().put("reminderId", reminderId).put("generation", generation).put("state", state).apply {
        if (active != null && state == "home") put("requiresPrivateAudio", needsPrivateAudio(context, scope, active.networkId))
      }
    }
    fun send() = NodeNativeSession.call(context, "POST", "/api/nodes/reminders/home-observation", payload,
      expectedScope = scope, connectTimeoutMillis = 3_000, readTimeoutMillis = 4_000)
    if (payload.getString("state") == "home") {
      val interactive = NodeReminderSpeech.sessionInUse(context)
      payload.put("phoneInteractive", interactive)
      if (interactive) MainActivity.recentInputAge()?.let { payload.put("phoneInputAgeMilliseconds", it) }
    }
    try {
      send()
    } catch (error: NodeNativeSession.HttpFailure) {
      // Servers from before the presence extension reject unknown JSON properties.
      if (error.status != 400 || !payload.has("phoneInteractive")) throw error
      payload.remove("phoneInteractive")
      payload.remove("phoneInputAgeMilliseconds")
      send()
    }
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
