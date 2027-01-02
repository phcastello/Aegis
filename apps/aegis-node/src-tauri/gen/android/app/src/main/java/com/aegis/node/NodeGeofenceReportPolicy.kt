package com.aegis.node

/** Remote receipts have a separate lifetime from an installed native registration. */
internal object NodeGeofenceReportPolicy {
 const val MAX_ATTEMPTS=6
 fun retry(attempt:Int,now:Long,leaseUntil:Long,pending:Boolean):Boolean =
  pending && attempt+1<MAX_ATTEMPTS && now<leaseUntil

 fun acknowledges(currentEpoch:Long,sentEpoch:Long,currentRevision:String?,sentRevision:String,currentScope:String?,sentScope:String):Boolean =
  currentEpoch==sentEpoch && currentRevision==sentRevision && currentScope==sentScope
 /** A quiet rule (delay, hour, items, urgency) only reports the crossing: the server decides when it rings, so nothing is posted here. */
 fun postResult(rule:org.json.JSONObject):String = if(rule.optBoolean("quiet")) "quiet" else "pending"
 /** The manifest sends a quiet rule as repeating, so the phone re-arms after an exit: the count restarts when he is back. */
 fun completesOnEvent(rule:org.json.JSONObject):Boolean = !rule.getBoolean("repeat")
}
