package com.aegis.node

/** Where an answer was left unheard, until the next ordinary turn of that conversation tells the model. */
internal class HandsFreeUnheardMark {
    private var mark: HandsFreePlaybackInterruption? = null

    @Synchronized fun keep(position: HandsFreePlaybackInterruption?) { if (position != null) mark = position }

    /** Given once; an interruption already carries its own position, so it never takes this one. */
    @Synchronized fun take(conversationId: String?, interruption: Boolean): HandsFreePlaybackInterruption? {
        if (interruption) return null
        val value = mark
        mark = null
        return value?.takeIf { it.conversationId == conversationId }
    }
}
