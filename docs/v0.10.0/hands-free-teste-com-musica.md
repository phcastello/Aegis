# Teste com música (celular)

Mede, no próprio celular, se a voz de quem chama a Aegis sobrevive à música tocando em qualquer aplicativo. Fica em Configurações, Áudio e voz, Música tocando, "Teste com música". Nada começa sozinho.

## O que mede

Com a música já tocando, no volume que a pessoa usa, em quatro maneiras de capturar, em ordem sorteada, com pausa curta entre elas:

1. a atual (`MIC`);
2. `VOICE_RECOGNITION`;
3. `VOICE_COMMUNICATION` com o cancelador de eco do fabricante, sem mudar o modo do áudio;
4. o mesmo, com `MODE_IN_COMMUNICATION` (o caminho de `NodeHandsFreeConversationAudio`).

Em cada uma: nível do microfone com a música sozinha (4 s), depois duas chamadas a 1, 2 e 3 metros (4 s cada). Antes de cada chamada há um aviso: 5 s quando a distância muda (ele precisa andar) e 2 s entre duas chamadas na mesma distância; depois da última ele tem 25 s para voltar ao celular e responder se a música mudou. O teste todo leva cerca de 5 a 6 minutos e cabe com folga no arrendamento de 10 min. O detector ouve o áudio do aviso antes da janela da chamada, como na escuta real; detecções que caem dentro do aviso são ignoradas e o verificador recebe o áudio anterior à chamada. A música sozinha (os 4 s sem ninguém falar) passa pelo mesmo detector e verificador como controle (`musicAloneWakes`): se ela sozinha acordaria a Aegis, a tela avisa que as chamadas não provam nada. O `detectorPeak` é o pico desde o início do aviso, então inclui o aviso. Para cada chamada, o pico do detector real (média de cinco pontuações, `peakScore` do JNI), a pontuação do verificador real sobre a janela em torno do primeiro evento e se a Aegis teria acordado (evento e verificador acima do limiar). Antes e durante a maneira, modo do áudio, volume de mídia, caminho do som e estado do tocador; ao fim, a pergunta "A música mudou?" (não mudou, mudou um pouco, mudou muito, ou sem resposta em 12 s). A permissão de áudio de referência só é lida se a pessoa já a deu: nunca é pedida.

## Garantias

- A escuta normal é suspensa pelo mesmo arrendamento manual do chat (`manualAcquire`, tipo `music_test`, 10 min) e devolvida em qualquer saída: fim, botão parar, sair da tela, tela apagar (`onStop`), `onDestroy`, exceção. Modo do áudio, alto-falante e microfone voltam pelo `close` do arrendamento existente; o teste não mexe em volume. Se o processo morrer, o Android desfaz o modo do áudio do cliente e a escuta volta quando o app reinicia (não provado em aparelho).
- O áudio fica só em memória, uma janela por vez. O que sai do aplicativo, e o que é guardado, são números e códigos curtos. O envio ("Enviar resultado") usa a credencial do nó e `PUT /api/nodes/me/music-tests/{id}`; o servidor recusa texto longo e corpo grande e guarda um registro por envio na tabela `node_music_tests`.
- A tela fica ligada durante o teste (sem foreground service próprio: o microfone em segundo plano é silenciado pelo Android).

## Como ler o resultado

`musicVsMicDb` negativo: a maneira escuta menos da música que a atual. `changes` diz se o modo, o volume, o caminho do som ou o tocador mudaram por causa da maneira. Na quarta, o caminho do som inclui a escolha do alto-falante que o caminho de produção faz junto com o modo. Amostra pequena: 2 chamadas por distância e maneira; é para decidir se vale medir mais, não para escolher limiar.

## Quando a maneira deixa de valer

- Cada captura é conferida a cada leitura, com a regra da escuta de produção. Microfone silenciado (chamada ou outro aplicativo), cancelador de eco que desligou, modo, caminho ou alto-falante perdidos tornam aquela maneira indisponível, com um código curto (`silenced`, `effect_lost`, `native_aec_*`), e não "chamadas perdidas". Os `facts` (`effect`, `silenced`, `routed`) são lidos de novo no fim da maneira; na quarta maneira `effect` é o estado real do cancelador.
- Uma chamada telefônica (tocando ou atendida) encerra o teste inteiro com o motivo `in_call`. É conferida antes de cada maneira (modo do áudio e microfone mudo) e durante a captura e a pergunta. A quarta maneira usa a mesma regra de `microphoneBlocked` da escuta: só entra em `MODE_IN_COMMUNICATION` se o modo estiver normal.
- O estado do tocador é amostrado a cada segundo durante a maneira; música que para no meio (`changes.playerStopped`) aparece no resumo.
- O estado final (`finished`, `stopped`, `failed`) só é publicado depois da conferência de restauração, para a tela já ver `restored` e o aviso de atenção.
- Limite conhecido: só a primeira detecção da janela é verificada (a produção continua depois de uma rejeição); o teste Android de ponta a ponta só foi exercido em unidade, sem aparelho.

## Gravar chamadas com música

Segunda modalidade da mesma tela, para treinar o detector com a voz como ela chega depois do cancelador de eco do fabricante (a maneira `communication_aec_mode`, a única usada aqui).

- **Antes de começar** a tela diz o que fica gravado (só uns segundos de cada chamada, com o que sobra da música), onde fica (só no servidor do proprietário) e que se apaga em "Amostras e coleta". Só começa depois de "Aceito e quero gravar". A coleta de "Amostras e coleta" precisa estar ligada; senão a gravação para com o motivo `no_collection` e nada é gravado.
- **30 chamadas em 3 blocos de 10** (música calma, com cantor, pesada ou eletrônica), cerca de 5 minutos. No começo de cada bloco há 12 s para trocar a música; cada chamada mostra a distância (1, 2 ou 3 m, em rodízio) e "Agora: diga Aegis". Há ainda 3 s só de música por bloco, como exemplo negativo (`withCall=false`).
- **Pausar** guarda a contagem (preferências privadas do aparelho) e **Continuar** retoma de onde parou, mesmo depois de fechar o aplicativo; **Encerrar** esquece a contagem. A escuta normal é pausada durante a gravação e sempre volta, como no teste. Nenhuma mudança de volume.
- **Cada gravação** é PCM 16 kHz mono de 2,2 s (a janela em torno do trecho mais forte da chamada), no formato das amostras atuais e pelo mesmo caminho: fila privada, envio pelo trabalhador existente (tentativa de novo só com conexão), sem duplicar (o identificador do clipe é determinístico por sessão e posição) e apagada pela exclusão existente. Rótulos nos metadados: `origin` = `music_aec`, `block`, `distance`, `musicKind` (`calm`, `singing`, `heavy`), `level` (dB RMS da chamada inteira) e `withCall`. Nada diz qual música tocava.
- **Servidor:** `WakeSample` aceita `music_aec` e os cinco rótulos opcionais (validados: bloco 1 a 3, distância 1 a 3, tipo da lista, nível finito); outras origens não podem trazê-los. Sem mudança de esquema do banco: os rótulos ficam no JSON da amostra.
- **Não verificado:** o aparelho de verdade (só testes de unidade, de página e do servidor) e a compilação do lado Rust (`musicTestRecord` e `musicTestRecordEnd` em `hands_free.rs`), que este ambiente não compila.
