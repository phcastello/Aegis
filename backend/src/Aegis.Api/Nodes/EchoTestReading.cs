// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Api.Nodes;

/// <summary>
/// The fixed texts she reads aloud in the app's "Teste de eco". They are fixed on the server so the phone can never ask the
/// voice for anything else, and so every way is measured with the same words. Plain, neutral prose at a calm pace:
/// about 60 s ("alone"), 36 s ("phrases", one slot of 3 s for each of the 12 lines the owner says over her) and 20 s ("tv").
/// </summary>
public static class EchoTestReading
{
    public static readonly string[] Parts = ["alone", "phrases", "tv"];

    private const string Alone =
        "Hoje vou ler um texto calmo, só para testar o som. Pense numa manhã de sol, com a janela aberta e o barulho distante da rua. " +
        "Alguém prepara um café e o cheiro se espalha pela casa inteira. Na mesa, um caderno aberto, uma caneta e uma lista curta de tarefas. " +
        "Primeiro, responder algumas mensagens. Depois, separar os papéis da semana e guardar cada um na pasta certa. " +
        "No meio da tarde, uma pausa para caminhar um pouco e esticar as pernas. " +
        "Quando o dia termina, a casa fica em silêncio e as luzes vão se acendendo uma a uma. " +
        "É assim que quase todos os dias começam e terminam: sem pressa, com pequenas coisas feitas na ordem certa. " +
        "Continuo lendo devagar, com a mesma voz, até o tempo acabar.";

    private const string Phrases =
        "Agora vou seguir falando sem parar enquanto você diz as frases que aparecerem na tela. " +
        "Não se preocupe com o que eu estiver dizendo: fale como falaria de verdade, por cima da minha voz. " +
        "Eu continuo lendo num ritmo constante, com calma, até a última frase. " +
        "O céu ficou claro, o vento parou e o mar está quase liso. " +
        "Uma fila de barcos pequenos volta devagar para a praia, um atrás do outro.";

    private const string Tv =
        "Agora a televisão está ligada e eu continuo lendo. " +
        "Fique em silêncio e deixe a televisão falar. " +
        "Eu sigo no mesmo ritmo, devagar, sem mudar nada, até o tempo acabar.";

    /// <summary>The text of [part], or null for anything that is not one of the three fixed parts.</summary>
    public static string? Text(string part) => part switch { "alone" => Alone, "phrases" => Phrases, "tv" => Tv, _ => null };
}
