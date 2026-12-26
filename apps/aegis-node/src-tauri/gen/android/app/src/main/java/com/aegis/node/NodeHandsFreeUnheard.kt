package com.aegis.node

/** The server stores the answer after its stream ends, so the first tries can miss it. */
internal fun sendUnheardWithRetry(
    position: HandsFreePlaybackInterruption,
    send: (HandsFreePlaybackInterruption) -> Unit,
    pause: (Long) -> Unit = { Thread.sleep(it) },
    attempts: Int = 3
): Boolean = (1..attempts).any { attempt ->
    try { send(position); true } catch (_: Exception) { if (attempt < attempts) pause(1500L); false }
}
