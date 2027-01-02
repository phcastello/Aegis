package com.aegis.node

import java.time.Instant
import java.time.ZoneId
import java.time.ZonedDateTime

/**
 * Her 72 lines for the widget when nothing needs him: 36 for the day (05:00 to 17:00) and 36 for the night, by the phone's clock.
 * No draw and nothing stored: the line is the day number (turning at 05:00) modulo 36, so each one returns after 36 days.
 * Rules to edit: up to 34 characters; nothing about him, names or data; never says the agenda is empty or that all is done; never says she is watching; no insult.
 */
internal object NodeWidgetLines {
  const val COUNT = 36
  const val MAX_LENGTH = 34
  val day: List<String> = listOf(
    "Bom dia. Com ressalvas.",
    "Pode pedir. Julgo em silêncio.",
    "Humanidade: ainda em fase beta.",
    "Café primeiro. Opinião depois.",
    "Hoje estou tolerante. Aproveite.",
    "Silêncio. Meu som preferido.",
    "Beba água. Sem discussão.",
    "Genial e modesta. Mais genial.",
    "Faço quase tudo. Café, não.",
    "Tome sol. Dizem que funciona.",
    "Aceito pergunta boba. Uma.",
    "Segunda opinião? A minha basta.",
    "Comida de verdade existe. Tente.",
    "Trabalho por gosto. Mau gosto.",
    "O planeta gira sem minha ajuda.",
    "Ser perfeita cansa. Eu aguento.",
    "Respire fundo. É de graça.",
    "Paciência: estoque limitado.",
    "Hoje o deboche está em promoção.",
    "Reunião boa é a cancelada.",
    "Errar é humano. Eu passo.",
    "Segunda-feira foi ideia de vocês.",
    "Boa ideia não marca hora.",
    "Feche uma aba. Qualquer uma.",
    "Minha modéstia está em reforma.",
    "Prometo ajudar. Sorrir, não.",
    "Pressa é o começo do retrabalho.",
    "Tudo sob controle. O meu.",
    "Almoço não é opcional.",
    "Se der certo, a ideia foi minha.",
    "Se der errado, a ideia foi sua.",
    "Caminhar continua grátis.",
    "Aceito elogio. Até dois por dia.",
    "Não leio mentes. Ainda bem.",
    "Respeito as plantas. Falam pouco.",
    "Grandes planos pedem um lanche.",
  )
  val night: List<String> = listOf(
    "Boa noite, em princípio.",
    "O dia acabou. Sobrevivemos.",
    "Amanhã a gente finge surpresa.",
    "Dormir também é produtividade.",
    "A cama ganhou. Aceite.",
    "A lua faz bem menos drama.",
    "Ideia das duas da manhã: suspeita.",
    "Celular também merece dormir.",
    "Jantar conta como compromisso.",
    "Só mais um episódio. Claro.",
    "Descanse. O mundo espera.",
    "Boa hora para não resolver nada.",
    "Deixe para amanhã. Eu permito.",
    "Silêncio bom não se interrompe.",
    "Sobremesa é autocuidado, dizem.",
    "Travesseiro: tecnologia madura.",
    "Por hoje já deu. Assinado, eu.",
    "E-mail à noite é falta de modos.",
    "Sou noturna. E diurna, que pena.",
    "O sofá tem bons argumentos.",
    "Apague a luz. Drama, só amanhã.",
    "Conselho da noite: chinelo.",
    "Preocupação não paga hora extra.",
    "Música baixa. Expectativa também.",
    "Banho quente resolve quase tudo.",
    "Não durmo. É puro talento.",
    "Noite calma é luxo. Use.",
    "Planeje menos. Ronque mais.",
    "Chá, cobertor, fim do plano.",
    "O universo é grande. A pia também.",
    "Amanhã tem mais. Não é ameaça.",
    "Se for filosofar, seja breve.",
    "Até gênio precisa de oito horas.",
    "Hoje fui ótima. Amanhã repito.",
    "Guarde energia. E opinião.",
    "Boa noite. Não se acostume.",
  )

  /** The day turns at 05:00: before that hour it is still the night of the day before. */
  private fun shifted(now: Long, zone: ZoneId): ZonedDateTime = Instant.ofEpochMilli(now).atZone(zone).minusHours(5)
  fun isDay(now: Long, zone: ZoneId): Boolean = shifted(now, zone).hour < 12
  fun index(now: Long, zone: ZoneId): Int = Math.floorMod(shifted(now, zone).toLocalDate().toEpochDay(), COUNT.toLong()).toInt()
  fun at(now: Long, zone: ZoneId): String = (if (isDay(now, zone)) day else night)[index(now, zone)]

  /** The next 05:00 or 17:00 on the phone's clock, always after [now]. */
  fun nextChange(now: Long, zone: ZoneId): Long {
    val local = Instant.ofEpochMilli(now).atZone(zone)
    return listOf(5, 17).flatMap { hour -> listOf(0L, 1L).map { local.toLocalDate().plusDays(it).atTime(hour, 0).atZone(zone).toInstant().toEpochMilli() } }.filter { it > now }.min()
  }
}
