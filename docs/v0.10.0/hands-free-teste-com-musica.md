# Teste com música (celular)

Mede, no próprio celular, se a voz de quem chama a Aegis sobrevive à música tocando em qualquer aplicativo. Fica em Configurações, Áudio e voz, Música tocando, "Teste com música". Nada começa sozinho.

## O que mede

Com a música já tocando, no volume que a pessoa usa, em quatro maneiras de capturar, em ordem sorteada, com pausa curta entre elas:

1. a atual (`MIC`);
2. `VOICE_RECOGNITION`;
3. `VOICE_COMMUNICATION` com o cancelador de eco do fabricante, sem mudar o modo do áudio;
4. o mesmo, com `MODE_IN_COMMUNICATION` (o caminho de `NodeHandsFreeConversationAudio`).

Em cada uma: nível do microfone com a música sozinha (4 s), depois duas chamadas a 1, 2 e 3 metros (4 s cada). Para cada chamada, o pico do detector real (média de cinco pontuações, `peakScore` do JNI), a pontuação do verificador real sobre a janela em torno do primeiro evento e se a Aegis teria acordado (evento e verificador acima do limiar). Antes e durante a maneira, modo do áudio, volume de mídia, caminho do som e estado do tocador; ao fim, a pergunta "A música mudou?" (não mudou, mudou um pouco, mudou muito, ou sem resposta em 12 s). A permissão de áudio de referência só é lida se a pessoa já a deu: nunca é pedida.

## Garantias

- A escuta normal é suspensa pelo mesmo arrendamento manual do chat (`manualAcquire`, tipo `music_test`, 10 min) e devolvida em qualquer saída: fim, botão parar, sair da tela, tela apagar (`onStop`), `onDestroy`, exceção. Modo do áudio, alto-falante e microfone voltam pelo `close` do arrendamento existente; o teste não mexe em volume. Se o processo morrer, o Android desfaz o modo do áudio do cliente e a escuta volta quando o app reinicia (não provado em aparelho).
- O áudio fica só em memória, uma janela por vez. O que sai do aplicativo, e o que é guardado, são números e códigos curtos. O envio ("Enviar resultado") usa a credencial do nó e `PUT /api/nodes/me/music-tests/{id}`; o servidor recusa texto longo e corpo grande e guarda um registro por envio na tabela `node_music_tests`.
- A tela fica ligada durante o teste (sem foreground service próprio: o microfone em segundo plano é silenciado pelo Android).

## Como ler o resultado

`musicVsMicDb` negativo: a maneira escuta menos da música que a atual. `changes` diz se o modo, o volume, o caminho do som ou o tocador mudaram por causa da maneira. Na quarta, o caminho do som inclui a escolha do alto-falante que o caminho de produção faz junto com o modo. Amostra pequena: 2 chamadas por distância e maneira; é para decidir se vale medir mais, não para escolher limiar.
