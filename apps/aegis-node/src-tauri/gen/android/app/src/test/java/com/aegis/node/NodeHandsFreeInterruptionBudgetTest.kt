package com.aegis.node
import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CountDownLatch

class NodeHandsFreeInterruptionBudgetTest {
    @Test fun workThatNeverFinishesIsAbandonedAtTheBudget() {
        val never = CountDownLatch(1)
        val started = System.nanoTime()
        val outcome = HandsFreeInterruptionBudget.runWithin(200L) { never.await(); "late" }
        val elapsedMs = (System.nanoTime() - started) / 1_000_000
        never.countDown()
        assertSame(InterruptionBudgetOutcome.TimedOut, outcome)
        assertTrue("took $elapsedMs ms", elapsedMs < 5_000)
    }

    @Test fun workThatFinishesInTimeIsReturned() {
        assertEquals(InterruptionBudgetOutcome.Done(42), HandsFreeInterruptionBudget.runWithin(5_000L) { 42 })
    }

    @Test fun workThatThrowsIsReportedAsDecisionError() {
        val outcome = HandsFreeInterruptionBudget.runWithin(5_000L) { error("classifier down") }
        assertEquals(InterruptionBudgetOutcome.Failed("decision_error"), outcome)
    }
}
