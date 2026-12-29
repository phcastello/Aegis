package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeUpdateTraceTest {
 @Test fun `the record is kept through json and stops at thirty entries`() {
  var list=emptyList<NodeTraceEntry>()
  for(i in 1..40)list=NodeUpdateTrace.plus(list,NodeTraceEntry(i.toLong(),"check_30","1,90"))
  assertEquals(30,list.size);assertEquals(1L,list.first().t);assertEquals(30L,list.last().t)
  val back=NodeUpdateTrace.parse(NodeUpdateTrace.json(list).toString())
  assertEquals(list,back)
 }
 @Test fun `a broken record reads as empty`() {
  assertTrue(NodeUpdateTrace.parse("not json").isEmpty());assertTrue(NodeUpdateTrace.parse(null).isEmpty())
 }
 @Test fun `a retry after the hand-over or a return is accepted from the same verified file`() {
  val handed=NodeUpdateMachine.handedOff(NodeUpdateMachine.begin(NodeUpdateState(),7,0)!!,1_000)
  assertNotNull(NodeUpdateMachine.begin(handed,7,61_000,"installer"))
  val back=NodeUpdateMachine.returned(handed,6,43_000)
  assertEquals("not_finished",back.phase)
  assertEquals("downloading",NodeUpdateMachine.begin(back,7,50_000,"installer")!!.phase)
 }
}
