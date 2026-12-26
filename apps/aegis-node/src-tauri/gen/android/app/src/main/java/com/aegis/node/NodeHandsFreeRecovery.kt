package com.aegis.node

internal data class HandsFreeRecovery(val assistantMessageId: String, val reason: String)

/** A replacement that gives him nothing to hear or read sends her back to the answer it replaced. */
internal object HandsFreeReplacementRecovery {
    fun after(prepared: PreparedVoiceInterruption?, turn: HandsFreeTurn?, failed: Boolean, cancelled: Boolean,
              answerBegan: Boolean = false): HandsFreeRecovery? {
        val message = prepared?.context?.playback?.assistantMessageId ?: return null
        return when {
            cancelled -> null
            // A new answer that had begun (heard or stored) and then failed is told as a failure, never replaced by the old one.
            failed && answerBegan -> null
            failed -> HandsFreeRecovery(message, "error")
            turn == null || turn.readingStopped -> null
            turn.ignored -> HandsFreeRecovery(message, "not_directed")
            !turn.playedAudio -> HandsFreeRecovery(message, "empty")
            else -> null
        }
    }
}
