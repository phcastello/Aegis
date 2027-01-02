package com.aegis.node

/** Window policy only: hiding a window never expresses a processing cancellation. */
internal class HandsFreePresentationPolicy {
    data class Decision(val wakeScreen:Boolean,val keepScreenOn:Boolean)
    private var token:String?=null
    private var wakeAttempted=false
    private var screenSuppressed=false
    @Synchronized fun accepted(session:String) {
        if(token!=session){token=session;wakeAttempted=false;screenSuppressed=false}
    }
    @Synchronized fun begin(session:String,wakeScreen:Boolean):Decision {
        accepted(session)
        val wake=wakeScreen && !wakeAttempted && !screenSuppressed
        // One presentation attempt per activation, even when the platform denies waking.
        wakeAttempted=true
        return Decision(wake,!screenSuppressed)
    }
    @Synchronized fun screenOff(){if(token!=null)screenSuppressed=true}
    @Synchronized fun turnedOff(session:String)=token==session && screenSuppressed
}

/** Panel for a spoken background result: shown like after a call, waking the screen only when it is off. */
internal object ResearchPanelDecision {
    data class Result(val show:Boolean,val wakeScreen:Boolean)
    fun decide(cancelled:Boolean,interactive:Boolean)=Result(!cancelled,!cancelled && !interactive)
}

/** Mitigation: the platform may lose a panel request without telling us, so an undrawn panel is asked for again. */
internal class ResearchPanelRequests {
    private var token:String?=null
    private var requests=0
    private var drawn=false
    @Synchronized fun begin(session:String) {
        if(token!=session){token=session;requests=0;drawn=false}
        requests++
    }
    @Synchronized fun isCurrent(session:String?)=session!=null && token==session
    @Synchronized fun drawn(session:String){if(token==session)drawn=true}
    /** The number of the request to make now, or null to stop. A panel drawn once was seen: closing it is his choice. */
    @Synchronized fun next(session:String,cancelled:Boolean,speaking:Boolean,screenTurnedOff:Boolean):Int? {
        if(token!=session || drawn || cancelled || !speaking || screenTurnedOff || requests>=MAX_REQUESTS)return null
        return ++requests
    }
    companion object {const val MAX_REQUESTS=3;const val CHECK_MS=700L}
}

/** One bounded temporary display value, with no history or command semantics. */
internal class HandsFreePartialDisplayLimiter(private val clock:()->Long={System.nanoTime()/1_000_000}) {
    private var lastAt:Long?=null
    private var lastText=""
    @Synchronized fun offer(value:String):String? {
        val text=value.take(MAX_CHARACTERS).replace('\n',' ').replace('\r',' ')
        val now=clock();val previous=lastAt
        if(text==lastText || (previous!=null && now-previous<MIN_UPDATE_MS))return null
        lastAt=now;lastText=text
        return text
    }
    @Synchronized fun clear(){lastText="";lastAt=null}
    companion object {const val MAX_CHARACTERS=240;const val MIN_UPDATE_MS=100L}
}
