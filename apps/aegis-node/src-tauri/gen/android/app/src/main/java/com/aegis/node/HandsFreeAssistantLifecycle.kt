package com.aegis.node

/** Android may deliver another onReady after onShutdown on the same instance.
 * Lifecycle transitions run on the main thread; capture workers may read readiness. */
internal class HandsFreeAssistantLifecycle {
    class Cycle

    private var destroyed = false
    @Volatile private var active: Cycle? = null
    val ready: Boolean get() = active != null

    fun onReady(): Cycle? {
        if (destroyed || ready) return null
        return Cycle().also { active = it }
    }

    fun isCurrent(cycle: Cycle): Boolean = active === cycle

    fun onShutdown(): Boolean {
        if (!ready) return false
        active = null
        return true
    }

    fun onDestroy(): Boolean {
        destroyed = true
        return onShutdown()
    }
}
