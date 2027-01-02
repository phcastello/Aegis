# Mãos livres: interrupção que não deixa a resposta muda

Quando o usuário fala por cima da resposta, ela pausa e o telefone decide se ele
quer parar, trocar de assunto ou foi só um ruído. A decisão vive em
`HandsFreePauseDecision` (`NodeHandsFreePauseDecision.kt`), testada com relógio
falso em `NodeHandsFreePauseDecisionTest`.

## Limites da pausa

- Enquanto a voz dele está sendo capturada, ela fica quieta, até o limite da captura:
  20 s, ou até 2 minutos quando a checagem de fala longa (perto de 15 s) diz que a fala é para ela; se não for
  para ela, a captura é descartada na hora. A captura sobre a voz dela (e a feita enquanto ela pensa) segue o mesmo
  limite, julgando o áudio até ali com uma transcrição à parte. Ver [fala longa](../v0.8.0/hands-free.md).
- Se ele fala de novo enquanto ela ainda pensa, as duas partes viram uma só mensagem (o texto da primeira vai junto, o
  servidor cancela a primeira resposta). Uma primeira parte longa ainda em transcrição espera até um terço da sua
  duração a mais antes de desistir de juntar.
- O relógio de decisão começa quando ele para de falar: no máximo 4 s para
  transcrever e classificar. Depois disso a resposta continua.
- Se não houve fala (ruído), a resposta continua 2 s depois do último som de voz.
- Uma decisão que chega depois de ela já ter continuado ainda vale: um `parar`
  tardio para a leitura e um `trocar` tardio troca a resposta. Só é descartada se
  outra volta já começou ou a sessão foi fechada ou cancelada. Espera máxima por
  uma decisão tardia: 30 s (STT e classificação já têm limite de 12 s cada).
- Uma segunda interrupção só é aceita depois que a primeira decisão termina.
- Tela: "Ouvindo você…" durante a pausa e "Continuando…" ao retomar. Nunca
  "Aegis respondendo…" enquanto está muda.
- Cada fim de interrupção grava o motivo (sem conteúdo) em `barge_in_disposition`:
  `noise_only`, `utterance_empty`, `decide_timeout`, `classifier_resume`,
  `decision_error`, `not_current`, `stop_requested`, `late_stop_requested`,
  `replaced`, `late_expired`, `resume_failed`.

## Troca que termina em nada

Quando a nova resposta não dá nada para ouvir ou ler (pedido não dirigido a ela,
vazio, erro, recibo expirado, rede), a Aegis diz "Não consegui entender o novo
pedido. Continuando a resposta." e lê de novo a resposta interrompida
(`speakExisting`, pela mensagem salva na conversa). O evento
`barge_in_replacement_empty` grava o motivo.

O que isso cobre: a mensagem inteira, do começo. O que isso não cobre: continuar
exatamente do ponto que ele ouviu. A resposta antiga é cancelada no momento da
troca, e o servidor só fala trechos de uma volta ainda ativa
(`StartSegmentSpeechAsync` exige volta corrente), então não há como pedir só o
resto. Manter a resposta antiga viva em paralelo à nova exigiria duas voltas ao
mesmo tempo no laço de `NodeHandsFree.run`, o que foi julgado arriscado.
Se a releitura falhar, a tela diz "Não consegui retomar a resposta. Ela está na
conversa." Sem troca anterior com mensagem conhecida (interrupção antes do
primeiro áudio), não há o que reler.

## Desistência por volume zerado (45 s)

Ao fim dos 45 s a leitura termina e a tela diz "Sem volume. A resposta está na
conversa." A posição que ele chegou a ouvir (`HandsFreePlaybackInterruption`, zero
se nada tocou) fica guardada em `HandsFreeUnheardMark` e vai como
`interruptedPlayback` na próxima fala em mãos livres da mesma conversa, o mesmo
caminho que já informa ao modelo o que foi ouvido. O servidor trata isso como
não ouvido: `AnswerHeldAtZeroVolumeIsDescribedToTheModelAsNotHeard` confere zero
unidades ouvidas e trecho não ouvido. Limite: a marca só viaja pela próxima fala
em mãos livres do telefone; uma mensagem digitada em outro cliente, ou a marca
perdida se o app fechar antes, deixa o modelo supor que a resposta foi ouvida.

## Vibração e Não Perturbe

`HandsFreeHaptics` usa `USAGE_ALARM`: vibra no modo silencioso e segue o que o
Android impuser para alarmes (a exceção de alarmes do Não Perturbe e a chave de
vibração de alarme). O app nunca muda modo de toque, filtro de interrupção,
política de notificação nem volume; o teste de contrato
`hands-free-panel-contract.test.mjs` proíbe essas chamadas.

## Leitor de tela

O aviso de volume vai no rótulo sob o visualizador, que é região viva polida
(`ACCESSIBILITY_LIVE_REGION_POLITE`): anunciado sem interromper.

## Não verificado

Nenhum aparelho real foi usado. Falta medir: duração real da captura com TV
ligada, se a releitura soa natural, se o `USAGE_ALARM` passa pelo Não Perturbe
como descrito em cada fabricante.

## Só palavra interrompe (em implantação)
Regra de texto em `HandsFreeInterruptionWords` (`NodeHandsFreeInterruptionWords.kt`),
testada em `NodeHandsFreeInterruptionWordsTest`. Está ligada ao fluxo no Android (ver `hands-free-palavras.md`).
- Vazio, pontuação, descrição de som entre colchetes, parênteses ou asteriscos e
  fragmento de uma letra são `NO_WORD`.
- Só interjeições do conjunto fechado (aham, uhum, hum, hmm, mm...) são `ACKNOWLEDGEMENT`.
- Palavras que já estão na fala dela são `ECHO`, salvo quando o cancelador de eco
  marca o som como dele (`independentOfPlayback`): então a mesma palavra conta.
- Qualquer outra palavra é `WORD`. Sem texto da fala dela, toda palavra conta.
- O eco tolera 1 letra errada em palavras de 4 ou mais letras.

## Só palavra interrompe (portão)
`HandsFreeWordGate` (`NodeHandsFreeWordGate.kt`) decide com relógio falso: um som
que a detecção toma por voz, enquanto ela fala, abre uma checagem sem pausar. A
pausa só vem com uma palavra (`HandsFreeInterruptionWords`). Sem palavra em
2,5 s, a checagem fecha e os intervalos entre tentativas crescem de 250 ms até
1,5 s, nunca mais. Sem transcrição disponível, vale o comportamento antigo. O
volume zero não muda a regra. Ainda não ligado ao fluxo: a atenuação de volume,
os parciais (`partials=true`) e as métricas por motivo ficam para a próxima etapa.

## Só palavra interrompe nos computadores
Windows e Fedora usam a mesma regra do celular, escrita uma vez em
`desktop_word_gate.rs` (palavra, interjeição, eco, portão com relógio falso) e
`desktop_word_check.rs` (sessão de checagem `mode=check`, literal, com vários
commits, aberta só durante a checagem e fechada ao fim). Não há texto parcial:
o contrato do servidor está em `hands-free-palavras.md`.
- Cadência dos commits (`CommitSchedule`, no módulo da checagem): o primeiro com
  500 ms de som (a pré-gravação não entra na conta); depois perto de 900, 1400 e
  2000 ms enquanto não houve palavra e ele ainda faz som (um silêncio de até
  200 ms dentro do som não o encerra); nunca com menos de 350 ms de áudio novo e
  nunca com resposta pendente. Se o som acaba antes de 500 ms, um commit no fim,
  com 300 ms ou mais de áudio, já com o silêncio que vem depois. Se o som acaba
  depois do primeiro commit com áudio ainda não pedido, um último commit. No
  máximo 4 commits. Os textos são julgados um a um e também juntos.
- Regra de palavra: some o que não é palavra (vazio, pontuação, descrição entre
  colchetes, parênteses ou asteriscos, letra solta), os rótulos de som que o
  serviço escreve sem colchetes (aplausos, risos, música e parecidos) e as
  vocalizações esticadas (a mesma letra três vezes seguidas: "aaah", "eeeh").
  Sozinhas, "aham", "uhum", "hum", "sim", "isso", "tá" e parecidas são
  reconhecimento e não pausam. O resto é palavra, salvo eco (abaixo).
- Windows: um som que o detector toma por voz não pausa. O ganho dela cai 8 dB
  (rampa de um bloco de 100 ms, só no áudio dela, nunca o volume do aparelho) e
  o microfone alimenta a transcrição. A primeira palavra de um texto pausa; daí
  em diante é como antes. Antes do primeiro som dela não há o que baixar e nada
  é cancelado. Com volume zero vale a mesma regra. Se a fala dela acaba com uma
  checagem aberta, a checagem é esperada (fecha sozinha em até 2,5 s) em vez de
  ser largada: nenhuma palavra se perde no fim da fala.
- Fedora: ela não é interrompida durante a fala. Só o ouvinte do volume zero
  segue a regra: a fala só vale se a transcrição ouviu palavra. Ao fim da fala
  dele, pede-se o que faltou e espera-se até 1,5 s pelos textos; sem resposta
  nesse prazo ou sem transcrição, vale como antes.
- Transcrição travada vale como transcrição quebrada: sem sessão pronta em
  900 ms depois do som, ou com um commit sem resposta por 1,2 s, o som pausa
  como antes, por 60 s, e depois tenta de novo. O mesmo vale para erro,
  desligada ou servidor antigo.
- Eco: o detector do Windows só trava o som quando o cancelador de eco diz que é
  dele; por isso o texto é julgado como independente do que ela toca: uma ou
  duas palavras que ela também diz ainda valem como palavra dele, e uma
  sequência de 3 ou mais palavras dela é eco de qualquer jeito. A comparação
  tolera uma letra errada em palavras de 4 letras ou mais. No Fedora não há fala
  dela para comparar.
- Limites escritos no código (`shortcut:`): o texto dela comparado é o do
  trecho que toca e o anterior; a rampa chega com até 4 blocos de atraso, pela
  fila do aparelho; "som" na cadência é o bloco com volume de pelo menos o
  dobro do ruído medido. TV falando é palavra, como no pause antigo.
- Métricas: o evento `aegis-windows-voice-word-check` (e `aegis-linux-...`) leva
  só o motivo (word, no_word, echo, acknowledgement, transcription_unavailable,
  spaced_out) e os tempos do som ao primeiro texto (`firstTextMs`) e à pausa.
  Nenhum texto.
- Cada checagem abre uma conexão nova; o tempo real até a palavra (conexão
  incluída) ainda não foi medido com o provedor.

## Interrupção sem repetir (Android)

Ela para por palavra ou por voz contínua dele (cerca de 0,6 a 0,8 s), o que ele disse desde o primeiro som fica no
comando, e o fim da fala depois da parada usa uma pausa normal dele. Detalhes e limites em
[hands-free-palavras.md](hands-free-palavras.md). Medido no aparelho: duas causas de fala perdida (fim da fala não
reconhecido e checagens de eco seguidas deixando-a surda); a medição depois desta mudança ainda falta.

## Volta dela sozinha: 3 s protegidos (Android)

Quando ela volta a falar sozinha (resultado de uma pesquisa feita em segundo plano), os primeiros 3 s de fala que
realmente tocam não podem ser interrompidos: voz nesses 3 s não pausa nem para a resposta, e não é guardada,
transcrita nem enviada. Os 3 s contam pelos quadros que o aparelho de fato tocou (não pelo relógio), então a espera
da primeira fala não gasta a proteção. Depois deles a interrupção normal funciona, contando só a voz daquele momento
em diante; o nível do ambiente continua sendo calibrado durante a proteção.
- Enquanto o áudio do resultado da pesquisa é preparado, o microfone de escuta não é aberto (só a volta da pesquisa;
  respostas comuns mantêm a escuta durante a preparação). Assim, ele conversando com outra pessoa antes, durante ou
  depois da preparação não segura a fala: nenhuma captura indecisa existe para segurá-la, e ela começa a tocar de
  imediato. A escuta só volta com a fala já tocando, com os 3 s protegidos. Enquanto a pesquisa é preparada só o
  botão de parar na tela interrompe. Se o aparelho deixar de informar a posição de reprodução, a proteção não vale
  (voz conta) e ela segue interrompível.
- O botão de parar na tela e os controles da tela de bloqueio sempre funcionam. A regra do volume zerado (o volume
  silencioso segura a voz dela, e ele pode falar por cima) e uma ligação em andamento continuam valendo sobre isso.
- Respostas comuns, logo depois de ele perguntar algo, mantêm a interrupção de sempre desde o início. Só a volta da
  pesquisa usa o caminho de fala independente; lembretes falados não passam por esse caminho no Android hoje.
- Windows e Fedora (Rust): não mudam; seguem com a regra que já tinham. A proteção de 3 s e a regra da janela de resposta existem só no Android.
- Não verificado em aparelho: nenhuma destas mudanças (janela de resposta, rede de segurança da fala longa e proteção de 3 s) foi ouvida num telefone, e a sequência completa da volta da pesquisa só tem teste do que cada peça decide, não do aplicativo inteiro.

