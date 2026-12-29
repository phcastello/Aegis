package com.aegis.node
import android.Manifest
import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import app.tauri.PermissionState
import app.tauri.annotation.Command
import app.tauri.annotation.ActivityCallback
import androidx.activity.result.ActivityResult
import app.tauri.annotation.Permission
import app.tauri.annotation.PermissionCallback
import app.tauri.annotation.TauriPlugin
import app.tauri.plugin.Invoke
import app.tauri.plugin.Plugin
import app.tauri.plugin.JSObject

@TauriPlugin(permissions=[Permission(strings=[Manifest.permission.RECORD_AUDIO],alias="handsFreeAudio"),Permission(strings=[Manifest.permission.POST_NOTIFICATIONS],alias="notifications"),Permission(strings=[Manifest.permission.ACCESS_COARSE_LOCATION,Manifest.permission.ACCESS_FINE_LOCATION],alias="location"),Permission(strings=[Manifest.permission.ACCESS_COARSE_LOCATION],alias="approximateLocation"),Permission(strings=[Manifest.permission.ACCESS_BACKGROUND_LOCATION],alias="backgroundLocation")])
class NodeNotificationsPlugin(private val activity:Activity):Plugin(activity) {
 private val gmailThreadId = Regex("[A-Za-z0-9_-]{1,128}")

 @Command fun openGmailThread(invoke: Invoke) {
  val threadId = invoke.getArgs().optString("threadId")
  if (!gmailThreadId.matches(threadId)) {
   invoke.resolve(JSObject().put("opened", false))
   return
  }
  activity.runOnUiThread {
   // Gmail's app-to-app HTTPS handler uses DEFAULT without BROWSABLE.
   val intent = Intent(Intent.ACTION_VIEW, Uri.parse("https://mail.google.com/mail/#all/$threadId"))
    .setPackage("com.google.android.gm")
   val opened = try {
    activity.startActivity(intent)
    true
   } catch (_: ActivityNotFoundException) {
    false
   } catch (_: SecurityException) {
    false
   }
   invoke.resolve(JSObject().put("opened", opened))
  }
 }

 @Command override fun requestPermissions(invoke:Invoke) {
  val prefs=NodeNativeNotifications.prefs(activity)
  if(Build.VERSION.SDK_INT<33 || getPermissionState("notifications")==PermissionState.GRANTED || prefs.getBoolean("asked",false)) { invoke.resolve(); return }
  prefs.edit().putBoolean("asked",true).commit()
  requestPermissionForAlias("notifications",invoke,"permissionCallback")
 }
 @PermissionCallback private fun permissionCallback(invoke:Invoke) {invoke.resolve()}
 @Command fun locationPermissions(invoke:Invoke) { invoke.resolve(JSObject(NodeGeofenceRuntime.permissions(activity))) }
 @Command fun requestLocationPermission(invoke:Invoke) {
  val args=org.json.JSONObject(invoke.getArgs().toString())
  val background=args.optBoolean("background",false)
  if(background) {
   if(!NodeLocation.permissions(activity).getBoolean("foreground")) { invoke.reject("Permita localização em uso antes de habilitar lembretes por lugar.");return }
   if(Build.VERSION.SDK_INT>=30) activity.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,Uri.parse("package:${activity.packageName}")))
   else if(Build.VERSION.SDK_INT==29) {requestPermissionForAlias("backgroundLocation",invoke,"locationPermissionCallback");return}
   invoke.resolve(JSObject(NodeLocation.permissions(activity).toString()));return
  }
  requestPermissionForAlias(if(args.optBoolean("precise",false)) "location" else "approximateLocation",invoke,"locationPermissionCallback")
 }
 @PermissionCallback private fun locationPermissionCallback(invoke:Invoke) {invoke.resolve(JSObject(NodeLocation.permissions(activity).toString()))}
 @Command fun currentLocation(invoke:Invoke) {
  NodeGeofences.background { try{invoke.resolve(JSObject(NodeLocation.current(activity).toString()))}catch(_:Exception){invoke.reject("Não foi possível obter uma localização recente.")} }
 }
 @Command fun homeNetworkStatus(invoke:Invoke) { homeNetwork(invoke, NodeHomeNetwork::status) }
 @Command fun saveHomeNetwork(invoke:Invoke) { homeNetwork(invoke, NodeHomeNetwork::save) }
 @Command fun clearHomeNetwork(invoke:Invoke) { homeNetwork(invoke, NodeHomeNetwork::clear) }
 @Command fun removeHomeNetwork(invoke:Invoke) {
  homeNetwork(invoke) { context -> NodeHomeNetwork.remove(context, invoke.getArgs().getString("networkId")) }
 }
 @Command fun setHomeQuietHours(invoke:Invoke) {
  homeNetwork(invoke) { context ->
   val args = invoke.getArgs()
   val hours = HomeQuietHours(args.getInt("quietStartMinutes"), args.getInt("quietEndMinutes"))
   NodeHomeNetwork.setQuietHours(context, args.getString("networkId"), hours)
  }
 }
 private fun homeNetwork(invoke:Invoke, operation:(android.content.Context)->org.json.JSONObject) {
  NodeGeofences.background {
   try { invoke.resolve(JSObject(operation(activity.applicationContext).toString())) }
   catch(_:Exception) { invoke.reject("Não foi possível verificar o Wi-Fi de casa.") }
  }
 }
 @Command fun spokenPreference(invoke:Invoke) {
  val args=invoke.getArgs()
  homeNetwork(invoke) { context -> NodeSpokenReminder.preference(context, if(args.has("enabled")) args.getBoolean("enabled") else null) }
 }
 @Command fun spokenTest(invoke:Invoke) { homeNetwork(invoke, NodeSpokenReminder::test) }
 @Command fun syncGeofences(invoke:Invoke) {
  NodeGeofences.background {try{invoke.resolve(JSObject(NodeGeofences.sync(activity).toString()))}catch(_:Exception){invoke.reject("Sincronização pendente. Verifique a conexão e as permissões.")} }
 }
 @Command fun applyGeofenceCancellation(invoke:Invoke) {
  val args=org.json.JSONObject(invoke.getArgs().toString())
  NodeGeofences.background {
   var confirmed=false
   try {
    val scope=args.getString("scopeNodeId")
    val id=args.getString("ruleId");require(java.util.UUID.fromString(id).toString()==id && args.getLong("ruleRevision")>0)
    require(NodeNativeSession.read(activity)?.nodeId==scope)
    val state=NodeGeofences.sync(activity,flushOccurrences=false)
    val preferences=activity.getSharedPreferences("aegis-geofences-v1",android.content.Context.MODE_PRIVATE)
    val manifest=preferences.getString("manifest",null)?.let{org.json.JSONObject(it)}
    val excluded=manifest!=null && manifest.optString("observerNodeId")==scope && manifest.getJSONArray("rules").objects().none{it.getString("id")==id}
    confirmed=excluded && NodeNativeSession.read(activity)?.nodeId==scope && !preferences.getBoolean("needsInstall",true) && !state.optBoolean("syncPending",true) && state.optString("status") in setOf("installed","waiting_initial","active")
   }catch(_:Exception){NodeBackgroundWork.enqueue(activity)}
   if(!confirmed)NodeBackgroundWork.enqueue(activity)
   invoke.resolve(JSObject(org.json.JSONObject().put("state",if(confirmed)"confirmed" else "pending").put("message",if(confirmed)"Cancelamento confirmado neste Android." else "Cancelamento salvo; retirada no Android ainda pendente.").toString()))
  }
 }
 @Command fun geofenceDiagnostics(invoke:Invoke) {
  NodeGeofences.background {try{invoke.resolve(JSObject(NodeGeofenceRuntime.diagnostics(activity)))}catch(_:Exception){invoke.reject("Não foi possível consultar a presença neste celular.")} }
 }
 @Command fun verifyGeofencePresence(invoke:Invoke) {
  NodeGeofences.background {try{invoke.resolve(JSObject(NodeGeofenceRuntime.verifyPresence(activity)))}catch(_:Exception){invoke.reject("Localização indisponível. Tente novamente em instantes.")} }
 }
 @Command fun queueReminderAction(invoke:Invoke) {
  try{val args=invoke.getArgs();invoke.resolve(JSObject(NodeReminderActions.enqueueUi(activity,args.getString("reminderId"),args.getJSONObject("payload"),args.getString("scopeNodeId")).toString()))}catch(_:Exception){invoke.reject("Não foi possível guardar esta ação no aparelho.")}
 }
 @Command fun installUpdate(invoke:Invoke) {
  val args=org.json.JSONObject(invoke.getArgs().toString())
  NodeUpdates.background {try{invoke.resolve(JSObject(NodeUpdates.install(activity,args.getString("version"),args.getString("url"),args.getLong("versionCode"),args.getString("sha256"),args.optString("route","installer")).toString()))}catch(_:Exception){invoke.reject("update_installer_failed")} }
 }
 @Command fun updateControl(invoke:Invoke) {
  try{invoke.resolve(JSObject(NodeUpdateInstall.control(activity,org.json.JSONObject(invoke.getArgs().toString()).getString("action")).toString()))}catch(_:Exception){invoke.reject("update_installer_failed")}
 }
 @Command fun playNativeSpeech(invoke:Invoke) {
  val args=org.json.JSONObject(invoke.getArgs().toString())
  val turn=args.getString("turnId");val message=args.getString("assistantMessageId");val speech=args.getString("speechRequestId")
  try {for(id in listOf(turn,message,speech))require(java.util.UUID.fromString(id).toString()==id)}catch(_:Exception){invoke.reject("invalid_request");return}
  Thread({try{NodeManualSpeech.speak(activity.applicationContext,turn,message,speech);invoke.resolve(JSObject().put("played",true))}catch(_:Exception){invoke.reject("Não foi possível reproduzir a voz.")}},"AegisManualSpeech").apply{isDaemon=true;start()}
 }
 @Command fun stopNativeSpeech(invoke:Invoke) {
  val args=org.json.JSONObject(invoke.getArgs().toString())
  NodeManualSpeech.cancel(args.getString("speechRequestId"));invoke.resolve(JSObject().put("stopped",true))
 }
 @Command fun requestHandsFreePermission(invoke:Invoke) {
  if(getPermissionState("handsFreeAudio")==PermissionState.GRANTED){NodeHandsFree.runtime(activity).recoverFromSystem();invoke.resolve(JSObject(NodeHandsFree.state(activity)));return}
  requestPermissionForAlias("handsFreeAudio",invoke,"handsFreePermissionCallback")
 }
 @PermissionCallback private fun handsFreePermissionCallback(invoke:Invoke){NodeHandsFree.runtime(activity).recoverFromSystem();invoke.resolve(JSObject(NodeHandsFree.state(activity)))}
 // Tauri invokes the ActivityCallback with the original Invoke instance.
 private val mediaConsentRequests=java.util.WeakHashMap<Invoke,Long>()
 @Command fun requestHandsFreeMediaReference(invoke:Invoke) {
  if(Build.VERSION.SDK_INT<29 || !NodeHandsFree.externalReferenceAllowed(activity)){invoke.resolve(JSObject(NodeHandsFree.state(activity)));return}
  val id=NodeExternalPlaybackReference.beginConsent(activity)
  if(id==null){invoke.resolve(JSObject(NodeHandsFree.state(activity)));return}
  synchronized(mediaConsentRequests){mediaConsentRequests[invoke]=id}
  try {
   val manager=activity.getSystemService(android.media.projection.MediaProjectionManager::class.java)
   startActivityForResult(invoke,manager.createScreenCaptureIntent(),"handsFreeMediaReferenceCallback")
  }catch(_:RuntimeException){synchronized(mediaConsentRequests){mediaConsentRequests.remove(invoke)};NodeExternalPlaybackReference.finish(id,"unavailable");invoke.resolve(JSObject(NodeHandsFree.state(activity)))}
 }
 @ActivityCallback private fun handsFreeMediaReferenceCallback(invoke:Invoke,result:ActivityResult) {
  val id=synchronized(mediaConsentRequests){mediaConsentRequests.remove(invoke)}
  if(id!=null)NodeExternalPlaybackReference.finishConsent(activity,id,result.resultCode,result.data)
  invoke.resolve(JSObject(NodeHandsFree.state(activity)))
 }
 @Command fun stopHandsFreeMediaReference(invoke:Invoke) {
  synchronized(mediaConsentRequests){mediaConsentRequests.clear()}
  NodeExternalPlaybackReference.stop(activity)
  invoke.resolve(JSObject(NodeHandsFree.state(activity)))
 }
 @Command fun selectHandsFreeAssistant(invoke:Invoke) {
  val defaultApps = Intent(Settings.ACTION_MANAGE_DEFAULT_APPS_SETTINGS)
  val intent = if (Build.VERSION.SDK_INT >= 29 && !NodeHandsFree.selected(activity)) {
   val roles = activity.getSystemService(android.app.role.RoleManager::class.java)
   val assistant = android.app.role.RoleManager.ROLE_ASSISTANT
   if (roles.isRoleAvailable(assistant) && !roles.isRoleHeld(assistant)) roles.createRequestRoleIntent(assistant) else defaultApps
  } else defaultApps
  try {
   startActivityForResult(invoke, intent, "handsFreeAssistantCallback")
  } catch (_: ActivityNotFoundException) {
   // Some manufacturers do not expose the direct default-apps settings action.
   try {
    startActivityForResult(invoke, Intent(Settings.ACTION_SETTINGS), "handsFreeAssistantCallback")
   } catch (_: ActivityNotFoundException) {
    invoke.reject("Não foi possível abrir as configurações de assistente do Android.")
   }
  }
 }
 @ActivityCallback private fun handsFreeAssistantCallback(invoke:Invoke,result:ActivityResult){NodeHandsFree.runtime(activity).recoverFromSystem();invoke.resolve(JSObject(NodeHandsFree.state(activity)))}
 @Command fun importHandsFreeModel(invoke:Invoke) {
  val intent=Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_TITLE,"aegis.int8.tflite")
  startActivityForResult(invoke,intent,"handsFreeImportCallback")
 }
 @ActivityCallback private fun handsFreeImportCallback(invoke:Invoke,result:ActivityResult) {
  val uri=result.data?.data
  if(result.resultCode!=Activity.RESULT_OK || uri==null){invoke.resolve(JSObject(NodeHandsFree.state(activity)));return}
  handsFreeIo.execute{try{
    val runtime=NodeHandsFree.runtime(activity)
    activity.contentResolver.openInputStream(uri).use{input->require(input!=null);runtime.importModel(input)}
    invoke.resolve(JSObject(NodeHandsFree.state(activity)))
  }catch(_:Throwable){NodeHandsFree.runtime(activity).importFailed();invoke.reject("Não foi possível trocar o modelo. Desligue temporariamente o hands-free e selecione um modelo ou pacote privado válido.")}}
 }
 @Command fun exportHandsFreeBatteryMetrics(invoke:Invoke) {
  val stamp=java.time.LocalDateTime.now().format(java.time.format.DateTimeFormatter.ofPattern("yyyy-MM-dd_HH-mm-ss"))
  startActivityForResult(invoke,Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("application/json").putExtra(Intent.EXTRA_TITLE,"aegis-battery-"+stamp+".json"),"handsFreeBatteryExportCallback")
 }
 @ActivityCallback private fun handsFreeBatteryExportCallback(invoke:Invoke,result:ActivityResult) {
  val uri=result.data?.data
  if(result.resultCode!=Activity.RESULT_OK || uri==null){invoke.resolve(JSObject(NodeHandsFree.state(activity)));return}
  handsFreeIo.execute{try{
   val runtime=NodeHandsFree.runtime(activity)
   val report=runtime.exportMetrics()
   activity.contentResolver.openOutputStream(uri,"wt").use{output->require(output!=null);output.write(report.toByteArray(Charsets.UTF_8))}
   invoke.resolve(JSObject(NodeHandsFree.state(activity)))
  }catch(_:Exception){invoke.reject("Não foi possível exportar o relatório de bateria. Escolha outro destino.")}}
 }
 @Command fun exportHandsFreeMetrics(invoke:Invoke) {
  startActivityForResult(invoke,Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("application/zip").putExtra(Intent.EXTRA_TITLE,HandsFreeActivationCollection.exportName()),"handsFreeExportCallback")
 }
 @ActivityCallback private fun handsFreeExportCallback(invoke:Invoke,result:ActivityResult) {
  val uri=result.data?.data
  if(result.resultCode!=Activity.RESULT_OK || uri==null){invoke.resolve(JSObject(NodeHandsFree.state(activity)));return}
  handsFreeIo.execute{try{
    val runtime=NodeHandsFree.runtime(activity)
    activity.contentResolver.openOutputStream(uri,"wt").use{output->require(output!=null);runtime.collection.export(output){runtime.exportMetrics()}}
    invoke.resolve(JSObject(NodeHandsFree.state(activity)))
  }catch(_:Exception){invoke.reject("Não foi possível exportar o ZIP. Escolha outro destino.")}}
 }
 // Android photo picker (images and videos, no storage permission). Chosen files join the shared-file intake.
 @Command fun pickMedia(invoke:Invoke) {
   val intent=Intent("android.provider.action.PICK_IMAGES").putExtra("android.provider.extra.PICK_IMAGES_MAX",20)
   // No resolveActivity check: package visibility on Android 11+ can hide the system picker from it.
   try{startActivityForResult(invoke,intent,"pickMediaCallback")}catch(_:ActivityNotFoundException){invoke.reject("Não foi possível abrir a galeria.")}
 }
 @ActivityCallback private fun pickMediaCallback(invoke:Invoke,result:ActivityResult) {
   val data=result.data
   if(result.resultCode==Activity.RESULT_OK && data!=null){
     val uris=arrayListOf<Uri>()
     data.data?.let(uris::add)
     data.clipData?.let{clip->for(i in 0 until clip.itemCount) clip.getItemAt(i).uri?.let(uris::add)}
     if(uris.isNotEmpty()) SharedChatAttachments.accept(Intent(Intent.ACTION_SEND_MULTIPLE).putParcelableArrayListExtra(Intent.EXTRA_STREAM,uris))
   }
   invoke.resolve(JSObject())
 }
 // Native camera: the call is resolved when the camera returns (MainActivity); the photo joins the shared-file intake.
 // The plugin is a process-wide singleton: its constructor activity may be destroyed, so launch from the live one.
 @Command fun takePhoto(invoke:Invoke) {
   val context=activity.applicationContext
   val dir=CameraCapture.directory(context.cacheDir)
   try{
     val live=app.tauri.plugin.PluginManager.activity as MainActivity
     // A tap with the app in front means no camera is open: only a quick double tap is ignored, so a lost result never blocks the button.
     if(live.photoOpen && android.os.SystemClock.elapsedRealtime()-live.photoOpenedAt<1_500L){invoke.resolve(JSObject());return}
     val uri=androidx.core.content.FileProvider.getUriForFile(live,"${live.packageName}.fileprovider",CameraCapture.begin(dir))
     live.photoOpen=true;live.photoOpenedAt=android.os.SystemClock.elapsedRealtime()
     MainActivity.photoInvoke=invoke
     try{live.takePhotoLauncher.launch(uri)}catch(e:Exception){live.photoOpen=false;MainActivity.photoInvoke=null;throw e}
   }catch(_:Exception){CameraCapture.claim(dir)?.delete();invoke.reject("Não foi possível abrir a câmera.")}
 }
 @Command fun takeSharedAttachments(invoke:Invoke) {
   sharedFilesIo.execute {
     invoke.resolve(JSObject(SharedChatAttachments.take(activity.applicationContext).toString()))
   }
 }
 @Command fun sharedAttachment(invoke:Invoke) {
   val args=org.json.JSONObject(invoke.getArgs().toString())
   if (args.getString("operation")=="cancel") {
     SharedChatAttachments.cancel(args.getString("requestId"))
     invoke.resolve(JSObject())
     return
   }
   val requestId = if (args.getString("operation") == "upload") args.getString("requestId") else null
   if (requestId != null) SharedChatAttachments.begin(requestId)
   sharedFilesIo.execute {
     try {
       val response=JSObject()
       when (args.getString("operation")) {
         "upload" -> response.put("status", SharedChatAttachments.upload(args))
         "release" -> SharedChatAttachments.release(args.getString("handle"))
         else -> throw IllegalArgumentException()
       }
       invoke.resolve(response)
     } catch (_: Exception) {
       invoke.reject("Não foi possível enviar o arquivo compartilhado. Tente novamente.")
     } finally {
       if (requestId != null) SharedChatAttachments.finish(requestId)
     }
   }
 }
 companion object {
   private val sharedFilesIo=java.util.concurrent.Executors.newFixedThreadPool(2){r->Thread(r,"AegisSharedFiles").apply{isDaemon=true}}
   private val handsFreeIo=java.util.concurrent.Executors.newSingleThreadExecutor{r->Thread(r,"AegisHandsFreeFiles").apply{isDaemon=true}}}

}
