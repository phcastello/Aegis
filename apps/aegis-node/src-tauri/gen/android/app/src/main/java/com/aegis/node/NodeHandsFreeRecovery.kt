package com.aegis.node

internal data class HandsFreeRecovery(val assistantMessageId: String, val reason: String)

/** A replacement that gives him nothing to hear or read sends her back to the answer it replaced. */
internal object HandsFreeReplacementRecovery {
    fun after(prepared: PreparedVoiceInterruption?, turn: HandsFreeTurn?, failed: Boolean, cancelled: Boolean): HandsFreeRecovery? {
        val message = prepared?.context?.playback?.assistantMessageId ?: return null
        return when {
            cancelled -> null
            failed -> HandsFreeRecovery(message, "error")
            turn == null || turn.readingStopped -> null
            turn.ignored -> HandsFreeRecovery(message, "not_directed")
            !turn.playedAudio -> HandsFreeRecovery(message, "empty")
            else -> null
        }
    }
}
