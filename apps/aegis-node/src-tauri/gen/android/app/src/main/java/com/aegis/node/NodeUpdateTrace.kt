package com.aegis.node

import android.content.Context
import android.content.pm.PackageInstaller
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import org.json.JSONArray
import org.json.JSONObject

/** Steps of the hand-over to Android's installer: (time, event code, small argument). Counts, stages and times only. */
data class NodeTraceEntry(val t:Long,val e:String,val a:String="")

object NodeUpdateTrace {
 const val MAX=30
 fun parse(text:String?):List<NodeTraceEntry> = try {
  val a=JSONArray(text?:return emptyList())
  (0 until a.length()).map{val r=a.getJSONArray(it);NodeTraceEntry(r.getLong(0),r.getString(1),r.optString(2))}.take(MAX)
 } catch(_:Exception){emptyList()}
 fun json(list:List<NodeTraceEntry>):JSONArray=JSONArray().apply{list.forEach{put(JSONArray().put(it.t).put(it.e).put(it.a))}}
 /** Full means full: the start of the story is the part worth keeping. */
 fun plus(list:List<NodeTraceEntry>,entry:NodeTraceEntry)=if(list.size>=MAX)list else list+entry

 private val lock=Any()
 private var callback:PackageInstaller.SessionCallback?=null
 private var epoch=0L
 // Session numbers (1, 2...) and stages live as long as the record: a retry in the same process is session 2.
 private val ids=java.util.concurrent.ConcurrentHashMap<Int,Int>()
 private val stage=java.util.concurrent.ConcurrentHashMap<Int,Int>()
 private val opened=java.util.concurrent.atomic.AtomicBoolean()
 private fun prefs(c:Context)=c.applicationContext.getSharedPreferences("aegis-update-v1",Context.MODE_PRIVATE)
 fun read(c:Context):JSONArray=synchronized(lock){json(parse(prefs(c).getString("trace",null)))}
 fun clear(c:Context){synchronized(lock){epoch++;ids.clear();stage.clear();prefs(c).edit().remove("trace").commit()}}
 // Written at once: a successful install kills the process.
 fun add(c:Context,event:String,arg:String="",now:Long=System.currentTimeMillis()){
  synchronized(lock){
   val p=prefs(c)
   p.edit().putString("trace",json(plus(parse(p.getString("trace",null)),NodeTraceEntry(now,event,arg))).toString()).commit()
  }
 }

 /**
  * Watches the sessions that the system installer makes for our own package. Android 13 hands these callbacks to an app
  * for a session of another installer when the package is its own (PackageInstallerService.shouldFilterSession); if it
  * did not, the checks below simply show no session.
  */
 fun start(c:Context) {
  val app=c.applicationContext
  val installer=app.packageManager.packageInstaller
  stop(app);opened.set(false)
  fun seen(id:Int):Int {
   ids[id]?.let{return it}
   val info=runCatching{installer.getSessionInfo(id)}.getOrNull()
   if(info==null||info.appPackageName!=app.packageName)return 0
   ids[id]=ids.size+1
   add(app,"session_created",ids[id].toString())
   return ids[id]!!
  }
  val cb=object:PackageInstaller.SessionCallback() {
   override fun onCreated(sessionId:Int){seen(sessionId)}
   override fun onBadgingChanged(sessionId:Int){}
   override fun onActiveChanged(sessionId:Int,active:Boolean){}
   override fun onProgressChanged(sessionId:Int,progress:Float) {
    val n=seen(sessionId);if(n==0)return
    // 0.8 committed, 0.9 handed to verification and install (PackageInstallerSession).
    val s=if(progress>=0.9f)2 else if(progress>=0.8f)1 else 0
    if(s>(stage[sessionId]?:0)){stage[sessionId]=s;add(app,if(s==2)"session_verifying" else "session_committed",n.toString())}
   }
   override fun onFinished(sessionId:Int,success:Boolean){
    val n=ids[sessionId]?:seen(sessionId);if(n>0)add(app,if(success)"session_ok" else "session_failed",n.toString())
   }
  }
  synchronized(lock){callback=cb}
  installer.registerSessionCallback(cb,Handler(Looper.getMainLooper()))
 }
 fun stop(c:Context){
  val cb=synchronized(lock){callback.also{callback=null}}
  if(cb!=null)runCatching{c.applicationContext.packageManager.packageInstaller.unregisterSessionCallback(cb)}
 }

 /** The system installer reads the file through our provider: the first read is the step "apk_opened". */
 fun apkOpened(c:Context){if(!opened.getAndSet(true))add(c,"apk_opened")}

 /** After the hand-over: the system limits for the verifier and the looks at 30, 60 and 120 s. */
 fun handedOver(c:Context) {
  val app=c.applicationContext
  add(app,"handover")
  for(key in listOf("verifier_timeout","verifier_default_response"))
   add(app,key,runCatching{Settings.Global.getString(app.contentResolver,key)}.getOrNull()?:"unreadable")
  val mine=synchronized(lock){++epoch}
  val handler=Handler(Looper.getMainLooper())
  for(s in listOf(30,60,120))handler.postDelayed({
   if(synchronized(lock){epoch}!=mine)return@postDelayed
   NodeUpdates.background{runCatching{
    val ours=app.packageManager.packageInstaller.allSessions.filter{it.appPackageName==app.packageName}
    add(app,"check_$s","${ours.size},${ours.maxOfOrNull{(it.progress*100).toInt()}?:-1}")
   }}
  },s*1000L)
 }
}
