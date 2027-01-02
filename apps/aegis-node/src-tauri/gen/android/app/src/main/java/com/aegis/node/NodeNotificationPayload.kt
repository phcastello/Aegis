package com.aegis.node
import java.util.UUID
import java.time.OffsetDateTime

class NodeConversationNotificationDestination private constructor(val conversationId: String, val messageId: String?) {
 companion object {
  fun parse(conversationId: String?, messageId: String?): NodeConversationNotificationDestination? {
   if (conversationId == null || !validId(conversationId) || (messageId != null && !validId(messageId))) return null
   return NodeConversationNotificationDestination(conversationId, messageId)
  }

  private fun validId(value: String): Boolean = try {
   val id = UUID.fromString(value)
   id.toString() == value && id != UUID(0, 0)
  } catch (_: IllegalArgumentException) { false }
 }
}

/** Fixed FCM schema, never a generic data-payload executor. No Android/WebView dependency. */
data class NodeNotificationPayload(val commandId:String,val expiresAt:String,val title:String,val body:String) {
 companion object {
  // Backend DateTimeOffset and FCM payloads use RFC3339 numeric offsets as well as Z.
  // Instant.parse in desugar_jdk_libs 2.1.5 accepts only Z, unlike a desktop JDK 17.
  fun expiryEpochSecond(expires: String): Long = OffsetDateTime.parse(expires).toInstant().epochSecond
  private val keys=setOf("nodeId","type","version","commandId","expiresAt","title","body")
  fun validText(title:String,body:String):Boolean = title.isNotBlank() && title.length<=120 && body.length<=2000 && (title+body).toByteArray(Charsets.UTF_8).size<=2800 && !title.any {it.isISOControl()} && !body.any {it.isISOControl() && it!='\n' && it!='\t'}
  fun fromData(data:Map<String,String>,boundNodeId:String?):NodeNotificationPayload? {
   if(boundNodeId==null || data.keys!=keys || data["nodeId"]!=boundNodeId || data["type"]!="notification.show" || data["version"]!="1") return null
   val id=data.getValue("commandId")
   try {if(UUID.fromString(id).toString()!=id || UUID.fromString(id).mostSignificantBits==0L && UUID.fromString(id).leastSignificantBits==0L) return null} catch(_:Exception){return null}
   if(!validText(data.getValue("title"),data.getValue("body"))) return null
   return NodeNotificationPayload(id,data.getValue("expiresAt"),data.getValue("title"),data.getValue("body"))
  }
 }
}
