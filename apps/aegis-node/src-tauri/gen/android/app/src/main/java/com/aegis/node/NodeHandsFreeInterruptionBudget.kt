package com.aegis.node
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException

internal sealed interface InterruptionBudgetOutcome<out T> {
    data class Done<T>(val value: T) : InterruptionBudgetOutcome<T>
    data class Failed(val reason: String) : InterruptionBudgetOutcome<Nothing>
    object TimedOut : InterruptionBudgetOutcome<Nothing>
}

/** One total budget for deciding an interruption; a late result is abandoned, so the answer resumes. */
internal object HandsFreeInterruptionBudget {
    const val PAUSE_BUDGET_MS = 8_000L

    fun <T> runWithin(budgetMs: Long, work: () -> T): InterruptionBudgetOutcome<T> {
        val done = CompletableFuture<T>()
        Thread({ try { done.complete(work()) } catch (error: Throwable) { done.completeExceptionally(error) } },
            "AegisBargeInDecisionWork").apply { isDaemon = true; start() }
        return try {
            InterruptionBudgetOutcome.Done(done.get(budgetMs, TimeUnit.MILLISECONDS))
        } catch (_: TimeoutException) {
            InterruptionBudgetOutcome.TimedOut
        } catch (_: ExecutionException) {
            InterruptionBudgetOutcome.Failed("decision_error")
        }
    }
}
