package com.aegis.node

import org.junit.Assert.assertEquals
import org.junit.Test

class NodeHandsFreeInterruptionWordsTest {
    private val answer = "vou falar sobre o farol da Barra"

    private fun heard(text: String, playing: String = answer, independent: Boolean = false) =
        HandsFreeInterruptionWords.classify(text, playing, independent)

    @Test fun emptyTextAndPunctuationAreNoWord() {
        listOf("", "   ", ".", "?!", "...").forEach { assertEquals(HandsFreeHeard.NO_WORD, heard(it)) }
    }

    @Test fun singleLettersAreNoise() {
        listOf("a", "o", "é", "s", "a .").forEach { assertEquals(HandsFreeHeard.NO_WORD, heard(it)) }
    }

    @Test fun soundDescriptionsAreNoWord() {
        listOf("[barulho]", "(latido de cachorro)", "*vento*", "[Music] (dog barking)", "[ruído] .").forEach {
            assertEquals(it, HandsFreeHeard.NO_WORD, heard(it))
        }
    }

    @Test fun interjectionsAloneAreAcknowledgement() {
        listOf("aham", "Uhum.", "hum", "hmm", "mm", "ahã", "Ahn?", "hum, aham").forEach {
            assertEquals(it, HandsFreeHeard.ACKNOWLEDGEMENT, heard(it))
        }
    }

    @Test fun interjectionFollowedByWordIsSpeech() {
        assertEquals(HandsFreeHeard.WORD, heard("aham para"))
        assertEquals(HandsFreeHeard.WORD, heard("hum, espera"))
    }

    @Test fun realWordsAreWords() {
        listOf("para", "espera", "Para!", "troca de assunto").forEach {
            assertEquals(it, HandsFreeHeard.WORD, heard(it))
        }
    }

    @Test fun soundDescriptionNextToWordStillCountsTheWord() {
        assertEquals(HandsFreeHeard.WORD, heard("[barulho] para"))
    }

    @Test fun herOwnSentenceComingBackIsEcho() {
        assertEquals(HandsFreeHeard.ECHO, heard("farol da Barra"))
        assertEquals(HandsFreeHeard.ECHO, heard("Vou falar sobre"))
    }

    @Test fun aWordThatIsNotInHerSentenceWinsOverEcho() {
        assertEquals(HandsFreeHeard.WORD, heard("farol espera"))
        assertEquals(HandsFreeHeard.WORD, heard("espera"))
    }

    @Test fun aSameWordWinsWhenEchoCancellerSaysItIsHis() {
        assertEquals(HandsFreeHeard.ECHO, heard("farol"))
        assertEquals(HandsFreeHeard.WORD, heard("farol", independent = true))
    }

    @Test fun withoutHerSentenceEveryRealWordCounts() {
        assertEquals(HandsFreeHeard.WORD, heard("farol", playing = ""))
    }

    @Test fun oneWrongLetterInALongWordStillMatchesHerSentenceButShortWordsMustBeExact() {
        assertEquals(HandsFreeHeard.ECHO, heard("proximo passa", "o próximo passo é este"))
        assertEquals(HandsFreeHeard.WORD, heard("pasa", "o passo é este"))
    }

    @Test fun accentsDoNotChangeTheMatch() {
        assertEquals(HandsFreeHeard.ECHO, heard("Sóbre", playing = "sobre o farol"))
        assertEquals(HandsFreeHeard.ACKNOWLEDGEMENT, heard("Ahã"))
    }
}
