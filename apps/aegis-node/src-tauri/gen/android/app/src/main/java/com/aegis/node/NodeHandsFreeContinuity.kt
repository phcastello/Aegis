package com.aegis.node

/** Owns one activation. The caller serializes access with its session lock. */
internal class HandsFreeConversationContinuity {
    class Activation internal constructor(val identity: String?, val conversationId: String?)
    private var identity: String? = null
    private var current: Activation? = null

    /** An established destination belongs only to the activation that received it. */
    fun activate(currentIdentity: String?, destination: String? = null): Activation {
        identityChanged(currentIdentity)
        return Activation(currentIdentity, destination.takeIf { currentIdentity != null }).also { current = it }
    }

    fun canCompletePlayback(activation: Activation, currentIdentity: String?): Boolean {
        if (current !== activation) return false
        if (activation.identity == null || activation.identity != currentIdentity) {
            identityChanged(currentIdentity)
            return false
        }
        return true
    }

    fun end(activation: Activation?) { if (activation != null && current === activation) current = null }

    fun identityChanged(currentIdentity: String?) {
        if (identity == currentIdentity) return
        invalidate()
        identity = currentIdentity
    }

    fun invalidate() {
        current = null
        identity = null
    }
}
