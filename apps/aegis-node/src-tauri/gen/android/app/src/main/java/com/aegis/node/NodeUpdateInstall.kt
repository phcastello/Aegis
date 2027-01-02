package com.aegis.node

import android.app.Activity
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import android.os.Handler
import android.os.Looper
import androidx.work.WorkManager
import org.json.JSONObject
import java.io.File

/**
 * Installs the verified APK through a PackageInstaller session (the supported route), keeps the
 * state of the attempt for the page and the diagnostics, and gives the process back its services.
 */
object NodeUpdateInstall {
 private val lock=Any()
 private var started=false
 @Volatile private var callback:PackageInstaller.SessionCallback?=null
 private fun prefs(c:Context)=c.applicationContext.getSharedPreferences("aegis-update-v1",Context.MODE_PRIVATE)
 private fun load(c:Context)=NodeUpdateState.parse(prefs(c).getString("state",null))
 private fun save(c:Context,s:NodeUpdateState):NodeUpdateState {
  check(prefs(c).edit().putString("state",s.json().toString()).commit())
  if(!s.active)unregister(c)
  return s
 }
 private fun update(c:Context,f:(NodeUpdateState)->NodeUpdateState)=synchronized(lock){save(c,f(load(c)))}
 private fun services(c:Context):NodeUpdateServices {
  val app=c.applicationContext
  return NodeUpdateServices(
   read={
    val hf=app.getSharedPreferences("aegis-hands-free-v1",Context.MODE_PRIVATE)
    NodeUpdateSnapshot(hf.getBoolean("enabled",false),hf.getBoolean("diagnostic",false),NodeNativeNotifications.prefs(app).getBoolean("actionsRetryScheduled",false),NodeMonitoringService.running)
   },
   load={prefs(app).getString("snapshot",null)},
   store={check(prefs(app).edit().apply{if(it==null)remove("snapshot") else putString("snapshot",it)}.commit())},
   stop={
    if(it.handsFree)NodeHandsFree.runtime(app).configure(false,false)
    val work=WorkManager.getInstance(app)
    work.cancelUniqueWork("aegis-native-sync");work.cancelUniqueWork("aegis-native-renewal")
    app.stopService(Intent(app,NodeMonitoringService::class.java));app.stopService(Intent(app,NodeSpokenReminderService::class.java))
   },
   start={
    if(it.handsFree)NodeHandsFree.runtime(app).configure(true,it.diagnostic)
    if(it.retry)NodeBackgroundWork.enqueue(app)
    // Started again explicitly, and only when it was running and its sessions are still open.
    if(it.monitoring&&NodeMonitoringSessions.hasActive(app))runCatching{
     val i=Intent(app,NodeMonitoringService::class.java).putExtra("owner",NodeMonitoringSessions.serviceOwner())
     if(Build.VERSION.SDK_INT>=26)app.startForegroundService(i) else app.startService(i)
    }
    NodeBackgroundWork.scheduleRenewal(app)
   })
 }
 private fun installedCode(c:Context):Long {
  val info=c.packageManager.getPackageInfo(c.packageName,0)
  return if(Build.VERSION.SDK_INT>=28)info.longVersionCode else @Suppress("DEPRECATION") info.versionCode.toLong()
 }
 /** False when another attempt is running. */
 fun begin(c:Context,target:Long,route:String):Boolean=synchronized(lock){
  val before=load(c)
  val next=NodeUpdateMachine.begin(before,target,System.currentTimeMillis(),route)?:return false
  // A retry after the hand-over keeps the record: it is one story.
  if(before.phase!="handed_off"&&before.phase!="not_finished")NodeUpdateTrace.clear(c)
  save(c,next);true
 }
 fun phase(c:Context,phase:String){update(c){NodeUpdateMachine.phase(it,phase)}}
 /** Failure before Android answered: the services come back as they were. */
 fun fail(c:Context,code:String){synchronized(lock){update(c){NodeUpdateMachine.failed(it,code,System.currentTimeMillis())};services(c).restore()}}
 fun release(c:Context){synchronized(lock){update(c){NodeUpdateMachine.released(it)};services(c).restore()}}

 fun commit(c:Context,file:File) {
  val app=c.applicationContext
  val installer=app.packageManager.packageInstaller
  // The copy runs outside the lock: the page polls the state from the main thread meanwhile.
  installer.mySessions.forEach{runCatching{installer.abandonSession(it.sessionId)}}
  val params=PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
  params.setAppPackageName(app.packageName)
  params.setSize(file.length())
  val id=installer.createSession(params)
  try {
   check(prefs(app).edit().putInt("session",id).commit())
   installer.openSession(id).use{session->
    file.inputStream().use{input->session.openWrite("aegis-update.apk",0,file.length()).use{out->input.copyTo(out);session.fsync(out)}}
    synchronized(lock) {
     register(app,installer,id)
     // Android asks first; the services stop when the question comes or the work starts.
     update(app){NodeUpdateMachine.committed(it,System.currentTimeMillis())}
     val flags=PendingIntent.FLAG_UPDATE_CURRENT or (if(Build.VERSION.SDK_INT>=31)PendingIntent.FLAG_MUTABLE else 0)
     session.commit(PendingIntent.getBroadcast(app,id,Intent(app,NodeUpdateStatusReceiver::class.java),flags).intentSender)
     armDeadline(app,NodeUpdateMachine.SILENCE_MILLIS)
    }
   }
  }catch(failure:Exception){runCatching{installer.abandonSession(id)};throw failure}
 }
 /** Settles a silent or abandoned attempt without the page: the state ends and the services come back. */
 private fun settle(app:Context)=synchronized(lock){
  val after=save(app,NodeUpdateMachine.tick(load(app),System.currentTimeMillis()))
  // handed_off keeps them stopped until the app is back (onResume); success is the end of this process.
  if(!after.active&&after.phase!="handed_off"&&after.phase!="success")services(app).restore()
  after
 }
 private fun armDeadline(app:Context,millis:Long){Handler(Looper.getMainLooper()).postDelayed({NodeUpdates.background{runCatching{settle(app)}}},millis+1_000)}
 private fun register(app:Context,installer:PackageInstaller,id:Int) {
  unregister(app)
  val cb=object:PackageInstaller.SessionCallback() {
   override fun onCreated(sessionId:Int){}
   override fun onBadgingChanged(sessionId:Int){}
   override fun onFinished(sessionId:Int,success:Boolean){}
   // Work after the question was answered; before it, the machine ignores these.
   override fun onActiveChanged(sessionId:Int,active:Boolean){if(sessionId==id&&active)confirm(app)}
   override fun onProgressChanged(sessionId:Int,progress:Float){if(sessionId==id&&progress>0f)confirm(app)}
  }
  callback=cb
  installer.registerSessionCallback(cb,Handler(Looper.getMainLooper()))
 }
 private fun confirm(app:Context)=synchronized(lock){
  if(update(app){NodeUpdateMachine.confirmed(it,System.currentTimeMillis())}.phase=="installing"){services(app).quiesce();armDeadline(app,NodeUpdateMachine.SILENCE_MILLIS)}
 }
 private fun unregister(c:Context){callback?.let{runCatching{c.applicationContext.packageManager.packageInstaller.unregisterSessionCallback(it)}};callback=null}

 fun onStatus(c:Context,intent:Intent) {
  val app=c.applicationContext
  synchronized(lock) {
   if(intent.getIntExtra(PackageInstaller.EXTRA_SESSION_ID,-1)!=prefs(app).getInt("session",-2))return
   val status=intent.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE)
   save(app,NodeUpdateMachine.result(load(app),status,System.currentTimeMillis()))
   if(status==PackageInstaller.STATUS_PENDING_USER_ACTION) {
    services(app).quiesce()
    armDeadline(app,NodeUpdateMachine.CONFIRM_MILLIS)
    try {
     @Suppress("DEPRECATION") val question=if(Build.VERSION.SDK_INT>=33)intent.getParcelableExtra(Intent.EXTRA_INTENT,Intent::class.java) else intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)
     app.startActivity(question!!.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }catch(_:Exception){fail(app,"update_installer_failed")}
   }else if(status!=PackageInstaller.STATUS_SUCCESS)services(app).restore()
  }
 }

 /** Once per process: settle an attempt left by a dead process, then return the services. */
 fun onStart(c:Context) {
  val app=c.applicationContext
  synchronized(lock) {
   if(!started){
    started=true
    val p=load(app).phase
    if(p=="handed_off"||p=="not_finished"||p in NodeUpdateState.ACTIVE)NodeUpdateTrace.add(app,"process_start")
    update(app){NodeUpdateMachine.restarted(it,installedCode(app),System.currentTimeMillis())}
   }
   if(!load(app).active)services(app).restore()
  }
 }

 fun control(activity:Activity,action:String):JSONObject = when(action) {
  "status"->synchronized(lock){
   // Whenever the attempt is not running, the services come back (restore does nothing twice).
   settle(activity).json().put("trace",NodeUpdateTrace.read(activity))
  }
  "restart"->restart(activity)
  else->throw IllegalArgumentException()
 }
 /** Prepares the old route: ends our sessions, stops the services and marks the hand-off. Null when no attempt is running. */
 fun openInstaller(c:Context,file:File):Intent? {
  val app=c.applicationContext
  synchronized(lock) {
   val installer=app.packageManager.packageInstaller
   installer.mySessions.forEach{runCatching{installer.abandonSession(it.sessionId)}}
   unregister(app)
   if(!load(app).active)return null
   services(app).quiesce()
   update(app){NodeUpdateMachine.handedOff(it,System.currentTimeMillis())}
   NodeUpdateTrace.start(app)
  }
  val uri=androidx.core.content.FileProvider.getUriForFile(app,"${app.packageName}.updates",file)
  return Intent(Intent.ACTION_VIEW).setDataAndType(uri,"application/vnd.android.package-archive")
   .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TASK) // clear: a second open must not bring the stuck screen back
 }
 /** Back in front: still the old version after the hand-off means it is not installed yet, so the services return. */
 fun onResume(c:Context) {
  val app=c.applicationContext
  synchronized(lock) {
   if(load(app).phase!="handed_off"&&load(app).phase!="not_finished")return
   save(app,NodeUpdateMachine.returned(load(app),installedCode(app),System.currentTimeMillis()))
   services(app).restore()
  }
 }

 /** Ends our session and the process, then opens the app again; the new process restores the services. */
 private fun restart(activity:Activity):JSONObject {
  synchronized(lock) {
   val installer=activity.packageManager.packageInstaller
   installer.mySessions.forEach{runCatching{installer.abandonSession(it.sessionId)}}
   val s=load(activity)
   if(s.active||s.phase=="no_answer")save(activity,s.copy(phase="cancelled",code="update_install_cancelled",endedAt=System.currentTimeMillis()))
  }
  activity.startActivity(activity.packageManager.getLaunchIntentForPackage(activity.packageName)!!.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TASK))
  Handler(Looper.getMainLooper()).postDelayed({android.os.Process.killProcess(android.os.Process.myPid())},500)
  return JSONObject().put("status","restarting")
 }
}

class NodeUpdateStatusReceiver:BroadcastReceiver() {
 override fun onReceive(context:Context,intent:Intent){NodeUpdateInstall.onStatus(context,intent)}
}

/** First start of the new version: the services come back, once. */
class NodeUpdateReplacedReceiver:BroadcastReceiver() {
 override fun onReceive(context:Context,intent:Intent) {
  if(intent.action!=Intent.ACTION_MY_PACKAGE_REPLACED)return
  val pending=goAsync()
  NodeUpdates.background{try{NodeUpdateInstall.onStart(context)}catch(_:Exception){}finally{pending.finish()}}
 }
}
