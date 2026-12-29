package com.aegis.node

import org.json.JSONObject

/** One update attempt as plain data. No Android types, so every outcome runs on the JVM. */
data class NodeUpdateState(
 val phase:String="idle",val code:String="",val android:Int=NONE,val target:Long=0,
 val startedAt:Long=0,val committedAt:Long=0,val pendingAt:Long=0,val confirmedAt:Long=0,val endedAt:Long=0,
 val route:String="session",val failures:Int=0
) {
 val active:Boolean get()=phase in ACTIVE
 // Times and codes only: nothing here identifies the person or the phone.
 fun json():JSONObject=JSONObject().put("status",phase).put("code",code).put("android",android).put("target",target)
  .put("startedAt",startedAt).put("committedAt",committedAt).put("pendingAt",pendingAt).put("confirmedAt",confirmedAt).put("endedAt",endedAt)
  .put("route",route).put("failures",failures)
 companion object {
  const val NONE=-100
  val ACTIVE=setOf("downloading","verifying","installing","waiting_user")
  fun parse(text:String?):NodeUpdateState = try {
   val j=JSONObject(text?:return NodeUpdateState())
   NodeUpdateState(j.getString("status"),j.optString("code"),j.optInt("android",NONE),j.optLong("target"),j.optLong("startedAt"),
    j.optLong("committedAt"),j.optLong("pendingAt"),j.optLong("confirmedAt"),j.optLong("endedAt"),j.optString("route","session"),j.optInt("failures"))
  } catch(_:Exception){NodeUpdateState()}
 }
}

object NodeUpdateMachine {
 const val SILENCE_MILLIS=90_000L   // no answer from Android after the confirmation
 const val CONFIRM_MILLIS=180_000L  // the confirmation itself may take a person's time
 const val STALE_MILLIS=15*60_000L  // an attempt this old no longer blocks a new tap
 /** Null means another attempt is running: a second tap never opens a second installer. */
 fun begin(s:NodeUpdateState,target:Long,now:Long):NodeUpdateState? =
  if(s.active&&now-s.startedAt<STALE_MILLIS)null else NodeUpdateState(phase="downloading",target=target,startedAt=now,failures=if(s.target==target)s.failures else 0)
 fun phase(s:NodeUpdateState,phase:String):NodeUpdateState=if(s.phase=="downloading"||s.phase=="verifying")s.copy(phase=phase) else s
 fun committed(s:NodeUpdateState,now:Long)=if(s.active)s.copy(phase="installing",committedAt=now) else s
 /** Raw PackageInstaller status: -1 pending user action, 0 success, 3 aborted, anything else a failure. */
 fun result(s:NodeUpdateState,status:Int,now:Long):NodeUpdateState {
  // A late question after the silence limit still opens: the attempt is alive again.
  if(status==-1)return if(s.active)s.copy(phase="waiting_user",pendingAt=now,confirmedAt=0,android=status) else if(s.phase=="no_answer")s.copy(phase="waiting_user",code="",pendingAt=now,confirmedAt=0,endedAt=0,android=status,failures=maxOf(0,s.failures-1)) else s
  if(!s.active&&s.phase!="no_answer")return s
  return when(status) {
   0->s.copy(phase="success",code="",android=0,endedAt=now)
   3->s.copy(phase="cancelled",code="update_install_cancelled",android=3,endedAt=now)
   else->s.copy(phase="failed",code="update_android_$status",android=status,endedAt=now,failures=s.failures+if(s.active)1 else 0)
  }
 }
 /** Android started working after the person confirmed. */
 fun confirmed(s:NodeUpdateState,now:Long)=when(s.phase) {
  "waiting_user"->s.copy(phase="installing",confirmedAt=now)
  "no_answer"->s.copy(phase="installing",code="",confirmedAt=now,endedAt=0,failures=maxOf(0,s.failures-1)) // Android did answer, only late
  else->s
 }
 fun failed(s:NodeUpdateState,code:String,now:Long)=if(s.active||s.phase=="handed_off")s.copy(phase="failed",code=code,endedAt=now) else s
 fun released(s:NodeUpdateState)=if(s.active)s.copy(phase="idle") else s
 fun tick(s:NodeUpdateState,now:Long):NodeUpdateState {
  val silent=(s.phase=="installing"&&now-(if(s.confirmedAt>0)s.confirmedAt else s.committedAt)>=SILENCE_MILLIS)||
   (s.phase=="waiting_user"&&now-s.pendingAt>=CONFIRM_MILLIS)
  return if(silent)s.copy(phase="no_answer",code="update_no_answer",endedAt=now,failures=s.failures+1) else s
 }
 /** First start of a process after an attempt: the new version being installed is the only success proof. */
 fun restarted(s:NodeUpdateState,installed:Long,now:Long)=when {
  s.phase=="handed_off"->returned(s,installed,now)
  !s.active->s
  installed>=s.target->s.copy(phase="success",code="",android=0,endedAt=now)
  else->s.copy(phase="failed",code="update_android_1",android=1,endedAt=now,failures=s.failures+1)
 }
 /** The verified file went to the system installer (ACTION_VIEW): Android gives no answer on this route. */
 fun handedOff(s:NodeUpdateState,now:Long)=if(s.active)s.copy(phase="handed_off",route="installer",code="",android=NodeUpdateState.NONE,committedAt=now) else s
 /** The app is in front again: with the old version still installed, the installer was closed without installing. */
 fun returned(s:NodeUpdateState,installed:Long,now:Long)=when {
  s.phase!="handed_off"->s
  installed>=s.target->s.copy(phase="success",code="",android=0,endedAt=now)
  else->s.copy(phase="failed",code="update_installer_returned",endedAt=now)
 }
}

data class NodeUpdateSnapshot(val handsFree:Boolean,val diagnostic:Boolean,val retry:Boolean,val monitoring:Boolean=false)

/** Stops what keeps the process busy once, remembers how it was, and puts it back once. */
class NodeUpdateServices(
 private val read:()->NodeUpdateSnapshot,private val load:()->String?,private val store:(String?)->Unit,
 private val stop:(NodeUpdateSnapshot)->Unit,private val start:(NodeUpdateSnapshot)->Unit
) {
 @Synchronized fun quiesce() {
  if(load()!=null)return
  val now=read()
  store(JSONObject().put("h",now.handsFree).put("d",now.diagnostic).put("r",now.retry).put("m",now.monitoring).toString())
  stop(now)
 }
 /** Synchronized, so two callers never start the services twice; the record is cleared after the start. */
 @Synchronized fun restore():Boolean {
  val raw=load()?:return false
  val j=JSONObject(raw)
  // The record goes only after the start worked, so a failure leaves it for the next try.
  start(NodeUpdateSnapshot(j.getBoolean("h"),j.getBoolean("d"),j.getBoolean("r"),j.optBoolean("m")))
  store(null)
  return true
 }
}
