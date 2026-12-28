package com.aegis.node

import java.util.UUID

/**
 * What the phone believes is being answered. Pure state, no Android types, so ordering, timeout,
 * several-at-once and visibility are tested on the JVM. Holds ids and phases only, never text.
 */
internal class AnswerStatusModel(private val wall: () -> Long, private val up: () -> Long) {
  class Work(val id: String, val conversationId: String, val phase: String, val seq: Long, val until: Long, val seenUp: Long)
  class Shown(val count: Int, val researching: Boolean, val conversationId: String?, val timeoutMs: Long)

  private val works = linkedMapOf<String, Work>()
  private val ended = linkedMapOf<String, Long>()

  /** Applies one signal in any order of arrival. Returns the conversation to say "ready" for, or null. */
  fun receive(id: String, conversationId: String, phase: String, seq: Long, until: Long, viewing: String?): String? {
    prune()
    if (phase in ENDS) {
      works.remove(id)
      // An end that comes before its start still wins: the id is remembered and the late start is dropped.
      val first = ended.put(id, wall()) == null
      while (ended.size > 256) ended.remove(ended.keys.first())
      return if (first && phase == "done" && viewing != conversationId) conversationId else null
    }
    if (phase !in PHASES || id in ended || (works[id]?.seq ?: -1) >= seq) return null
    works[id] = Work(id, conversationId, phase, seq, until, up())
    return null
  }

  /** Drops what the server no longer lists, except news too fresh to be in its answer. */
  fun reconcile(activeIds: Set<String>) {
    prune()
    works.values.filter { it.id !in activeIds && up() - it.seenUp > FRESH_MS }.forEach { works.remove(it.id) }
  }

  /** The one notification to show, hiding work on the conversation the owner is looking at; null for none. */
  fun shown(viewing: String?): Shown? {
    prune()
    val list = works.values.filter { it.conversationId != viewing }
    if (list.isEmpty()) return null
    return Shown(list.size, list.all { it.phase == "researching" }, list.singleOrNull()?.conversationId, list.maxOf { it.until } - wall())
  }

  private fun prune() {
    val now = wall(); val upNow = up()
    // seenUp above the current uptime means the phone restarted since: its notifications are gone, so are those works.
    works.values.filter { it.until <= now || it.seenUp > upNow }.forEach { works.remove(it.id) }
    ended.values.removeAll { now - it > DAY_MS }
  }

  fun encode(): String = works.values.joinToString("\n") { listOf("w", it.id, it.conversationId, it.phase, it.seq, it.until, it.seenUp).joinToString("|") } +
    "\n" + ended.entries.joinToString("\n") { "e|${it.key}|${it.value}" }

  fun decode(text: String) {
    works.clear(); ended.clear()
    for (line in text.lines()) runCatching {
      val p = line.split("|")
      if (p[0] == "w") { UUID.fromString(p[1]); UUID.fromString(p[2]); works[p[1]] = Work(p[1], p[2], p[3], p[4].toLong(), p[5].toLong(), p[6].toLong()) }
      else if (p[0] == "e") { UUID.fromString(p[1]); ended[p[1]] = p[2].toLong() }
    }
  }

  companion object {
    val ENDS = setOf("done", "spoken", "stopped", "failed")
    val PHASES = setOf("thinking", "researching")
    const val FRESH_MS = 15_000L
    const val DAY_MS = 86_400_000L
  }
}
