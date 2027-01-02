package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeUpdateMachineTest {
 private val m=NodeUpdateMachine
 private fun committed(now:Long=1_000):NodeUpdateState {
  val s=m.begin(NodeUpdateState(),7,0)!!
  return m.committed(m.phase(m.phase(s,"verifying"),"verifying"),now)
 }

 @Test fun `pending question then confirmation then success`() {
  var s=m.result(committed(),-1,2_000)
  assertEquals("waiting_user",s.phase)
  s=m.confirmed(s,5_000);assertEquals("installing",s.phase)
  s=m.result(s,0,6_000);assertEquals("success",s.phase);assertFalse(s.active)
 }
 @Test fun `failure and cancel keep the answer of android`() {
  val failed=m.result(committed(),6,2_000)
  assertEquals("failed",failed.phase);assertEquals("update_android_6",failed.code);assertEquals(6,failed.android)
  val cancelled=m.result(m.result(committed(),-1,2_000),3,3_000)
  assertEquals("cancelled",cancelled.phase);assertEquals("update_install_cancelled",cancelled.code)
 }
 @Test fun `no answer after ninety seconds counts from the confirmation`() {
  val waiting=m.result(committed(),-1,2_000)
  // Reading the question for two minutes is not silence.
  assertEquals("waiting_user",m.tick(waiting,122_000).phase)
  val confirmed=m.confirmed(waiting,130_000)
  assertEquals("installing",m.tick(confirmed,130_000+89_999).phase)
  val silent=m.tick(confirmed,130_000+90_000)
  assertEquals("no_answer",silent.phase);assertEquals("update_no_answer",silent.code)
  // A late answer still wins over silence.
  assertEquals("success",m.result(silent,0,400_000).phase)
 }
 @Test fun `without a question silence counts from the commit`() {
  assertEquals("installing",m.tick(committed(1_000),90_999).phase)
  assertEquals("no_answer",m.tick(committed(1_000),91_000).phase)
 }
 @Test fun `a question never answered ends as no answer`() {
  assertEquals("no_answer",m.tick(m.result(committed(),-1,2_000),2_000+NodeUpdateMachine.CONFIRM_MILLIS).phase)
 }
 @Test fun `two taps never run two attempts`() {
  val running=m.begin(NodeUpdateState(),7,0)!!
  assertNull(m.begin(running,7,1_000))
  assertNull(m.begin(committed(),7,1_000))
  assertNotNull(m.begin(running,7,NodeUpdateMachine.STALE_MILLIS))
  assertNotNull(m.begin(m.result(committed(),3,2_000),7,2_001))
 }
 @Test fun `a late status of nobody's attempt changes nothing`() {
  val idle=NodeUpdateState()
  assertEquals(idle,m.result(idle,0,5))
  assertEquals(idle,m.confirmed(idle,5))
  val done=m.result(committed(),0,2_000)
  assertEquals(done,m.result(done,1,3_000))
 }
 @Test fun `a new process settles an attempt by the installed version`() {
  assertEquals("success",m.restarted(committed(),7,9_000).phase)
  assertEquals("failed",m.restarted(committed(),6,9_000).phase)
  val idle=NodeUpdateState();assertEquals(idle,m.restarted(idle,6,9_000))
 }
 @Test fun `state survives the saved text without personal data`() {
  val s=m.result(committed(),-1,2_000)
  assertEquals(s,NodeUpdateState.parse(s.json().toString()))
  assertEquals(NodeUpdateState(),NodeUpdateState.parse("not json"))
  assertEquals(setOf("status","code","android","target","startedAt","committedAt","pendingAt","confirmedAt","endedAt","route","failures","returns"),s.json().keys().asSequence().toSet())
 }

 @Test fun `a late answer after the silence revives the attempt and takes back the failure`() {
  val silent=m.tick(committed(),91_000);assertEquals(1,silent.failures)
  val late=m.result(silent,-1,95_000)
  assertEquals("waiting_user",late.phase);assertEquals("",late.code);assertEquals(0,late.failures);assertEquals(0L,late.endedAt)
  val working=m.confirmed(silent,96_000)
  assertEquals("installing",working.phase);assertEquals(0,working.failures)
  assertEquals("failed",m.result(m.tick(m.result(committed(),-1,2_000),2_000+NodeUpdateMachine.CONFIRM_MILLIS),6,300_000).phase)
 }
 @Test fun `a failing start keeps the record for the next try`() {
  var saved:String?=null;var fail=true
  val services=NodeUpdateServices({NodeUpdateSnapshot(true,false,false)},{saved},{saved=it},{},{if(fail)throw IllegalStateException()})
  services.quiesce()
  assertThrows(IllegalStateException::class.java){services.restore()}
  assertNotNull(saved)
  fail=false;assertTrue(services.restore());assertNull(saved)
 }
 @Test fun `services stop once and come back once as they were`() {
  var saved:String?=null;val log=ArrayList<String>()
  val services=NodeUpdateServices({NodeUpdateSnapshot(true,true,false)},{saved},{saved=it},{log+="stop h=${it.handsFree}"},{log+="start h=${it.handsFree} d=${it.diagnostic} r=${it.retry}"})
  services.quiesce();services.quiesce()
  assertEquals(listOf("stop h=true"),log)
  assertTrue(services.restore());assertFalse(services.restore())
  assertEquals(listOf("stop h=true","start h=true d=true r=false"),log)
  assertNull(saved)
 }
 @Test fun `a refused update brings the services back and listening stays off if it was off`() {
  var saved:String?=null;val log=ArrayList<String>()
  val services=NodeUpdateServices({NodeUpdateSnapshot(false,false,true)},{saved},{saved=it},{log+="stop"},{log+="start h=${it.handsFree} r=${it.retry}"})
  services.quiesce()
  var s=m.result(m.result(committed(),-1,2_000),3,3_000)
  if(!s.active)services.restore()
  assertEquals(listOf("stop","start h=false r=true"),log)
 }
 @Test fun `two failed session attempts for the same version are counted, a new version starts again`() {
  var s=m.result(committed(),6,2_000)
  assertEquals(1,s.failures)
  s=m.begin(s,7,3_000)!!;assertEquals(1,s.failures)
  s=m.tick(m.committed(s,3_000),3_000+90_000);assertEquals("no_answer",s.phase);assertEquals(2,s.failures)
  // A late answer from the silent attempt is not a third failure.
  assertEquals(2,m.result(s,6,500_000).failures)
  assertEquals(0,m.begin(s,8,600_000)!!.failures)
 }
 @Test fun `the installer route hands off, a return on the old version is not a failure and is recorded`() {
  val handed=m.handedOff(committed(),3_000)
  assertEquals("handed_off",handed.phase);assertEquals("installer",handed.route);assertFalse(handed.active)
  val back=m.returned(handed,6,43_000)
  assertEquals("not_finished",back.phase);assertEquals("update_installer_returned",back.code);assertEquals(0,back.failures)
  assertEquals(listOf(40L),back.returns)
  // A second return adds a time; the end time stays the first.
  val again=m.returned(back,6,103_000)
  assertEquals(listOf(40L,100L),again.returns);assertEquals(43_000,again.endedAt)
  assertEquals(listOf(40L,100L),NodeUpdateState.parse(again.json().toString()).returns)
  assertEquals("success",m.returned(handed,7,4_000).phase)
  assertEquals("failed",m.failed(handed,"update_installer_failed",4_000).phase)
  assertNotNull(m.begin(handed,7,5_000))
  assertEquals("installer",m.begin(NodeUpdateState(),7,0)!!.route);assertEquals("session",m.begin(NodeUpdateState(),7,0,"session")!!.route)
 }
 @Test fun `success is measured from the hand-over across the process change, also after a return or a silent session`() {
  val handed=m.handedOff(committed(),3_000)
  // New process, new version: the first start closes the attempt with a trace.
  val ok=m.restarted(handed,7,123_000)
  assertEquals("success",ok.phase);assertEquals(3_000,ok.committedAt);assertEquals(123_000,ok.endedAt)
  assertEquals(ok,NodeUpdateState.parse(ok.json().toString()))
  // The verifier finished late, after he had come back: still a success, the return stays recorded.
  val late=m.restarted(m.returned(handed,6,43_000),7,500_000)
  assertEquals("success",late.phase);assertEquals(listOf(40L),late.returns)
  assertEquals("success",m.restarted(m.tick(committed(),1_000+90_000),7,200_000).phase)
  // A different or old attempt is left alone: same version still installed, an hour later, or nothing started.
  assertEquals("not_finished",m.restarted(m.returned(handed,6,43_000),6,500_000).phase)
  assertEquals("not_finished",m.restarted(m.returned(handed,6,43_000),7,3_000+3_600_000).phase)
  assertEquals("idle",m.restarted(NodeUpdateState(),7,1).phase)
  // Session route: the process change also ends the session as a success.
  assertEquals("success",m.restarted(m.result(committed(),-1,2_000),7,9_000).phase)
 }
 @Test fun `the services return once after refusal cancel failure silence and the old route coming back`() {
  val ends=listOf<(NodeUpdateState)->NodeUpdateState>(
   {m.result(m.result(it,-1,2_000),3,3_000)},{m.result(it,6,2_000)},{m.tick(it,1_000+90_000)},{m.returned(m.handedOff(it,2_000),6,3_000).copy(phase="idle")})
  for(end in ends) {
   var saved:String?=null;var starts=0
   val services=NodeUpdateServices({NodeUpdateSnapshot(true,false,true,true)},{saved},{saved=it},{},{starts++;assertTrue(it.monitoring&&it.handsFree&&it.retry)})
   services.quiesce()
   assertFalse(end(committed()).active)
   services.restore();services.restore()
   assertEquals(1,starts)
  }
 }
 @Test fun `after the update the services come back as they were, once, in either order of the first start and the replaced broadcast`() {
  for(route in listOf("installer","session")) for(order in 0..1) {
   var saved:String?=null;var starts=0;var last:NodeUpdateSnapshot?=null
   val services=NodeUpdateServices({NodeUpdateSnapshot(true,true,false,true)},{saved},{saved=it},{},{starts++;last=it})
   services.quiesce();services.quiesce()
   // A new process reads only the stored record; the two entry points race.
   var s=if(route=="installer")m.handedOff(committed(),3_000) else m.result(committed(),-1,2_000)
   s=m.restarted(s,7,60_000);assertEquals("success",s.phase)
   val broadcast={services.restore()};val firstStart={services.restore()}
   val results=if(order==0)listOf(broadcast(),firstStart()) else listOf(firstStart(),broadcast())
   assertEquals(listOf(true,false),results);assertEquals(1,starts)
   assertEquals(NodeUpdateSnapshot(true,true,false,true),last);assertNull(saved)
  }
 }
}
