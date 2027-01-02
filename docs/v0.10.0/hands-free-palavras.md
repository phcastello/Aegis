# Checagem de palavra no STT realtime — v0.10.0

Contrato do servidor para a interrupção por palavra: só uma palavra real faz a Aegis parar de falar
(plano em `artifacts/v010-plan/word-interruption-spec.md`, parte medida em 2026-12-26, que **substitui** o
mecanismo de transcrições parciais). Este texto é o contrato que Android, Windows e Fedora seguem.
A decisão de quando pausar e a regra do que é palavra ficam no cliente.

## Por que não há parciais

Medido com o provedor real (`artifacts/stt-probe`, 6 frases e 72 ruídos): nenhum parcial chega nos
primeiros 2 s de áudio, e os que chegam para vento e vibração são palavras inventadas. Um commit explícito
devolve o texto em 0,17 a 0,19 s. Por isso o servidor **não encaminha nem usa** `partial_transcript`.
Única exceção, só no Android e só na fala longa: o servidor guarda o **número** de palavras do último parcial e o
devolve quando o app pede uma olhada (`{"type":"look"}`, perto de 5 s e de 10 s). O texto do parcial nunca sai do
servidor, nem é guardado ou registrado, e a olhada não fecha parte nenhuma no provedor.

## Contrato nativo

Sessão de checagem (separada da transcrição do comando):

`GET /api/voice/transcriptions/realtime?transcriptionRequestId=<UUID>&mode=check`

- Só `mode=check` é aceito. Qualquer outro valor, `partials` ou parâmetro extra responde 400.
  Sem `mode`, o contrato é exatamente o de antes: `ready`, um único commit, `final` ou `error`.
- Modo literal: o servidor pede ao provedor `no_verbatim=false`. A transcrição do comando continua
  com `no_verbatim=true`, sessão própria e um commit só. Com `no_verbatim=true` o provedor inventa
  "Sim.", "Alô?" para ruído; no modo literal 6 de 72 ruídos geraram texto.
- A sessão tem vaga própria, separada da do comando: uma checagem que fecha não bloqueia o comando
  que vem logo depois. Limites de vaga: uma checagem por identidade, quatro no total.
- Servidor envia `ready` (igual ao de hoje). Cliente envia áudio PCM16 16 kHz em frames binários
  (a pré-gravação vai junto) e, quando quiser uma resposta, `{"type":"commit"}`.
- Uma resposta por commit, na ordem:

```json
{"type":"text","transcriptionRequestId":"UUID","commit":1,"text":"Para."}
```

  `text` pode ser vazio (o provedor não ouviu palavra). A checagem continua aberta depois da resposta.
- Cliente espera a resposta antes do próximo commit. Commit com resposta pendente fecha com
  `commit_overlap`.
- Commit com menos de 0,3 s de áudio novo desde o último commit enviado ao provedor (9 600 bytes), ou com
  áudio todo zero, **não vai ao provedor** (ele fecharia a sessão com `commit_throttled`): o servidor
  responde na hora `{"type":"text","commit":N,"text":"","skipped":"too_little_audio"}` (ou `"silence"`).
  O áudio novo continua contando a partir do último commit que foi ao provedor.
- Cadência do cliente (plano): primeiro commit com 500 ms de som (pré-gravação fora da conta) e a sessão
  pronta; depois perto de 900, 1400 e 2000 ms enquanto não houve palavra e ele ainda faz som, nunca com menos
  de 350 ms de áudio novo. Se o som acabou antes de 500 ms, commit no fim com 300 ms ou mais, completando
  com o silêncio que vem depois. Os pedaços são julgados um a um e também juntos.
- Fim: o cliente fecha o socket (fechamento normal) quando acabou. Não é falha: o servidor encerra o
  provedor sem enviar nada e registra `completed`. Sem commit final e sem `final`.
- Erros (`{"type":"error","code":...}`, só códigos, nunca texto do provedor): `commit_overlap`,
  `commit_limit_exceeded`, `audio_limit_exceeded`, `commit_throttled` (provedor reclamou de commit
  curto, mesmo evitado), `provider_rate_limited`, `provider_session_time_limit`,
  `provider_transcription_failed` (qualquer outro erro do provedor), `node_identity_changed`
  (identidade revogada ou trocada: nenhum texto sai), `timeout`, `realtime_unavailable`.
  Em qualquer erro, 429 ou 503 na abertura, ou servidor antigo (400 ao `mode`), o cliente cai no
  comportamento anterior: pausa no primeiro som, para que ele sempre possa interromper (regra 6).
- Cliente antigo com servidor novo: nunca envia `mode`; nada muda (regra 10).

## Limites da checagem (valores reais no código)

| Limite | Valor | Onde |
|---|---|---|
| Duração da sessão | 15 s | `CheckTurnLimit` |
| Áudio por sessão | 8 s (256 000 bytes) | `MaximumCheckAudioBytes` |
| Respostas (commits) por sessão | 6 | `MaximumCheckCommits` |
| Áudio novo mínimo por commit | 0,3 s (9 600 bytes) | `MinimumCheckCommitBytes` |
| Início de checagens por identidade | 90 por minuto | `CheckStartsPerMinute` |
| Vagas simultâneas | 4 no total, 1 por identidade | `RealtimeTranscriptionCapacity` |
| Frame do cliente, do provedor, texto | 64 000 bytes, 65 536 bytes, 16 000 caracteres | como no comando |

A taxa de 90 por minuto cobre o espaçamento do plano (de cerca de 0,3 s até 1,5 s, com a checagem durando
de 0,3 s a 2,5 s) com folga; acima disso o servidor responde 429 e o cliente cai na pausa imediata.
Como a checagem fecha pelo cliente, uma sessão esquecida acaba sozinha em 15 s.

## Privacidade e métricas (regra 11)

- O texto da checagem sai só para o socket do cliente que pediu. Nunca é gravado, logado, nem chega a
  modelo, memória ou ferramentas. Parcial do provedor é descartado na leitura.
- O log `aegis_stt_realtime` traz `Mode` (`check` ou `command`), `Commits`, bytes e tempos, nunca texto.
- Os motivos do resultado (`word`, `no_word`, `echo`, `acknowledgement`, `transcription_unavailable`,
  `spaced_out`) e os tempos "som até primeiro texto" e "som até pausa" são do cliente.

## Provedor: o que a referência oficial diz

Fonte: referência ElevenLabs de speech-to-text realtime
(`elevenlabs.io/docs/api-reference/speech-to-text/v-1-speech-to-text-realtime`), consultada em 2026-12-26.

- Tipos de mensagem do servidor: `session_started`, `partial_transcript`, `committed_transcript`,
  `committed_transcript_with_timestamps`, `error`, `rate_limited`, `commit_throttled`,
  `session_time_limit_exceeded` (sem limites numéricos publicados). O servidor mapeia só os três últimos
  para códigos próprios; o resto vira `provider_transcription_failed`.
- Com `commit_strategy=manual` o commit é `commit: true` num `input_audio_chunk`; a sessão aceita vários.
- Rótulos de som ("Aplausos", "Risos") e interjeições ("Hum.", "Sim.") aparecem no texto do modo literal e
  são vocabulário do serviço de transcrição: a regra de palavra do cliente os trata como não-palavra
  (conjunto pequeno e fechado, num lugar só, junto das interjeições). O servidor não interpreta sons.
- `language_code=pt` fixo; formato `pcm_16000`, mono.

## Fechamento antecipado

Checagem: o cliente fecha quando quer, sem erro. Transcrição de comando: se o cliente fecha antes do
commit, o relay lança `client_disconnected`, aborta o provedor e não envia `final` (como antes). Nos dois
casos o áudio já enviado fica cobrado pelo tempo e nenhum texto é retido.

## Custo (estimativa, não medida)

- A cobrança é por tempo de áudio enviado; o preço não está no repositório. Só há checagem enquanto ela
  fala ou pensa, e cada sessão tem teto de 8 s de áudio.
- Ruído contínuo (vento): cerca de 3 s de áudio por tentativa, com intervalo crescente até 1,5 s. No pior
  caso, perto de 0,9 min de áudio por minuto de fala dela: se ela fala 20 min na hora, no máximo uns 18 min
  a mais. Cachorro latindo a cada 2 s (latido de 0,4 s, commit no fim, cerca de 1,2 s de áudio com
  pré-gravação e silêncio): 30 tentativas por minuto, até 36 s de áudio por minuto de fala dela, uns 12 min
  a mais para 20 min de fala. Sem ruído, só as palavras dele (como antes). O espaçamento que cresce sem palavra
  derruba esses números na prática; confirmar na fatura.

## Orçamento de tempo (da primeira palavra até o silêncio)

| Etapa | Tempo | Origem |
|---|---|---|
| Som começa até o detector | 0,15 s | do plano (detector atual) |
| Conexão pronta | 0,39 s após abrir (0,15 s depois do som, no banco) | medido em `stt-probe` |
| Primeiro commit | 0,5 s de som | desenho |
| Texto devolvido | 0,17 a 0,19 s após o commit, cerca de 0,68 s do som | medido |
| Ela pausa | cerca de 0,7 s do som | estimado (soma, mais decisão do cliente) |

Antes ela pausava com cerca de 0,15 s, para qualquer som. O que ele nota primeiro é o abaixar de volume
entre 0,15 e 0,25 s. "Para" e "espera" não esperam o fim da frase: o primeiro commit já cobre a palavra
(no banco, as 6 frases foram reconhecidas aos 500 ms; "para" veio como "Pera.", ver o limite no cliente).
Não medido ainda de ponta a ponta no aparelho.

Medição com o provedor real: teste `MeasureLiveProviderFromWavWhenConfigured` em `RealtimeTranscriptionTests`.
Sem `AEGIS_STT_MEASURE_WAV` (WAV 16 kHz mono PCM) e `AEGIS_STT_MEASURE_KEY`, retorna sem fazer nada. Com elas,
envia o áudio em tempo real pelo relay real, pede commit com 500, 900, 1400 e 2000 ms de som e imprime só tempos
(resposta depois de cada commit e se houve texto), nunca o texto. Esta rodada não chamou o provedor.

## Testes desta mudança (servidor)

Todos em `RealtimeTranscriptionTests`, com socket de provedor falso:

- `CheckSessionIsLiteralAnswersEachCommitOnce...`: parâmetro, modo literal, vários commits, uma resposta
  por commit, parcial do provedor não encaminhado, fechamento normal pelo cliente.
- `CommandSessionKeepsTheVerbatimSetting...` e `OnlyTheDocumentedCheckModeIsAccepted`.
- `CommitWithTooLittleNewAudioOrOnlySilence...` e `NewAudioIsCountedFromTheLastProviderCommit`: commit curto
  não vai ao provedor.
- `ProviderThrottlingIsMappedToItsOwnSanitizedCode`, `CommitBeforeTheAnswerOfTheLastOneIsRejected`,
  `CheckSessionHasLimitsOnCommitsAndAudio`, `RevokedIdentityReceivesNoCheckText`.
- `CheckHasItsOwnSlotAndARateThatAllowsTheSpacingOfTheSpec`: vaga própria e taxa, com relógio falso.
- Não coberto por teste: o limite de 15 s da sessão (relógio real) e o provedor real.

## Android: o que ele ouve e em quanto tempo (regras 1 a 8, 10 e 11)

Caminho real: microfone, detector de voz (`HandsFreeBargeInCapture`), `HandsFreeRealtimeWordCheck`
(porta `HandsFreeWordCheck`, com o portão `HandsFreeWordGate`), sessão de checagem (`mode=check`) em
`HandsFreeRealtimeTranscription`, regra de texto `HandsFreeInterruptionWords`, e só então `onSpeech` e
`HandsFreePauseDecision`. O volume do aparelho nunca muda: só o ganho do áudio dela
(`HandsFreeDuck`, -8 dB, rampa de 100 ms, uma constante). Os tempos abaixo contam do início do som dele
e são de projeto (relógio falso nos testes), não medidos no aparelho.

Cadência de commits (`HandsFreeRealtimeWordCheck.COMMIT_AT_MS`): 500, 900, 1400 e 2000 ms de som (a
pré-gravação de 120 ms vai no áudio, mas não conta), só com a sessão pronta, só com a resposta anterior
chegada e nunca com menos de 350 ms de áudio novo. Se o som acaba antes do primeiro commit, um commit no
fim, desde que haja 300 ms de áudio, completado com silêncio até 350 ms de áudio novo; menos que isso fecha
sem commit. Depois de commits, uma cauda real (150 ms ou mais) ganha um último commit. Cada resposta é
julgada sozinha e também junto das anteriores (uma frase pode vir partida). Sem resposta em 1,2 s, ou
sessão não pronta em 1,2 s (memória de 5 s), ou erro: vale a pausa de antes e a memória "indisponível" (60 s) fica no
controlador. Nenhum texto parcial é pedido nem usado.

| Cena | O que ele ouve | Depois de quanto tempo |
|---|---|---|
| Vento por 10 s | Ela abaixa 8 dB e volta; nunca para | Abaixa em 0,1 s; commits em 0,5, 0,9, 1,4 e 2 s sem texto; volta aos 2,5 s; nova tentativa após 0,25 s, depois 0,5 s, 1 s e 1,5 s |
| Cachorro a cada 2 s, 1 min | Abaixa e volta a cada latido; nunca para | 1 tentativa por latido: commit no fim do latido, fecha com a resposta (cerca de 0,2 s depois) |
| Celular vibrando, `[som]`, "Aplausos", "Risos", "Aaah!" | Nada além do abaixar | Fecha sem palavra |
| "aham" ("Hum.", "Sim.") | Nada (ela segue) | Fecha ao fim do som; só vale como fala se vier mais palavra |
| "para" ("Pera.") | Ela para | Cerca de 0,5 s de som mais 0,2 s da resposta, estimado 0,7 s |
| "espera, não é isso" | Ela para na primeira resposta, sem esperar a frase | Igual a "para" |
| Palavra que ela também diz | Para só se o cancelador marcar que o som é dele ou se vier outra palavra | Igual a "para" |
| A própria voz dela (eco) | Nada | Fecha como `echo`; a regra tolera 1 letra errada em palavra de 4+ letras |
| TV falando na sala | Ela para (é palavra, não é a fala dela) | Igual a "para"; limite conhecido |
| Sem transcrição (offline, servidor antigo) | Ela para no primeiro som, como antes | Imediato; fica assim por 60 s |
| Resposta que não chega | Ela para | 1,2 s depois do commit |
| Segunda interrupção logo depois | Checa de novo na hora | Sem espera, o intervalo zera com palavra |
| Ruído enquanto ela pensa | Nada cancela nem reinicia; não há o que abaixar | Fecha em 2,5 s |
| Volume zero | Só palavra conta, igual | Igual a "para" |

Regra de palavra (regras 3 e 4, medida em 2026-12-26): não é palavra texto vazio, pontuação, descrição entre
colchetes, parênteses ou asteriscos, letras soltas, rótulos de som sem colchetes (`SOUND_LABELS`: aplausos,
risos, música e parecidos, vocabulário do serviço de transcrição), vocalização esticada (a mesma letra 3 ou
mais vezes: "aaah", "eeeh") e texto que só repete a fala dela (eco). Sozinhas, são reconhecimento e não
pausam: "aham", "uhum", "hum", "sim", "isso", "tá" e parecidas (`ACKNOWLEDGEMENTS`); com mais palavras junto
é fala. Os 13 textos distintos do banco de 500 ms (`stt-o500`: seis frases e 72 ruídos) são testes de tabela:
as seis frases ("Além.", "Tá bom, tchau.", "Não.", "Espera.", "Pera.", "E amanhã?") são palavra, os rótulos e
"Aaah!"/"Eeeeeh." não, "Sim." e "Hum." são reconhecimento. "Além." é o "aham" mal ouvido: a regra não tem
como saber e deixa passar como palavra.

Regra de eco: compara as palavras ouvidas com o texto do trecho que toca e os vizinhos (na retomada, com o
texto da resposta lembrada; na pesquisa o aparelho não tem o texto, então só vale a evidência do cancelador).
O veredito "é dele" vem da maioria dos quadros do som durante a checagem, não do quadro do início. Se todas as
palavras existem no texto dela (tolerando 1 letra errada), é eco; uma ou duas palavras repetidas só são dele
quando a maioria dos quadros é independente, mas 3 ou mais palavras dela em sequência são eco sempre.

Quando o som dele termina, o microfone continua lido enquanto se espera a última resposta; voz nova nessa
espera abre a próxima checagem, e o espaçamento conta do fim do som. O relógio de ruído da pausa começa na
pausa, não no último som. Se a resposta termina durante uma checagem (ou antes do primeiro som), o microfone
só fecha depois dela, no máximo 2,5 s; uma palavra nesse momento ainda vira interrupção.

Orçamento do "para" (estimado, não medido no aparelho): detector 0,15 s, commit com 0,5 s de som, resposta
0,17 a 0,19 s depois (medido no banco), decisão em 20 ms por quadro: pausa em cerca de 0,7 s do início do som;
antes era 0,15 a 0,3 s. O abaixar de 8 dB já ocorre aos 0,1 s. A medição com o provedor real fica com o
coordenador, usando o teste `MeasureLiveProviderFromWavWhenConfigured`.

Métricas (regra 11): `word_check_<motivo>` e o evento `word_check` com motivo, ms até o primeiro texto não
vazio e ms até a decisão. Motivos: word, no_word, echo, acknowledgement, transcription_unavailable,
spaced_out. O texto é julgado e descartado: nunca guardado nem logado.

## Voz contínua, áudio guardado e fim da fala (Android)

- Palavra continua sendo a prova rápida. Voz contínua também é prova: som independente da voz dela, com cara de fala
  (classificador, eco, ruído mecânico) por cerca de 600 ms e denso (mais da metade dos quadros), para ela mesmo sem
  palavra (motivo `sustained_voice`), mas só depois da primeira resposta da transcrição ou de 900 ms, para a regra de eco e de "aham" agir antes. Quem decide é sempre uma checagem aberta (também com o áudio guardado). Latido (0,4 s) e "aham" sozinho ficam ignorados. Vento contínuo que o classificador chame de voz por mais de 600 ms pode parar a fala: isso não foi medido com gravações reais (a libfvad não roda nos testes da JVM); medir no aparelho antes de afirmar o contrário. Se a
  fala inteira não tem palavras, ela retoma de onde parou, como antes.
- Nada se perde: do primeiro som parecido com voz até a decisão, o áudio fica guardado (limite de 10 s) durante a
  checagem, o fechamento, o espaçamento e a pausa, e o comando começa na primeira palavra dele. Um som que acabou
  durante o espaçamento é julgado uma vez, ao terminar, com os últimos 7 s. Pergunta que acabou antes de ela parar
  vira o comando sem repetir.
- Espaçamento: tentativa julgada como eco, ou não independente da voz dela (ela assentando o cancelador), não soma
  tempo surdo.
- Fim da fala depois da parada: o piso de ruído aprendido enquanto ela falava (cancelador mudo) pode ficar muito
  abaixo da sala; agora um quadro só conta como fala se também chega a 6% do pico recente de voz, e uma pausa normal
  dele fecha o comando (o corte de 20 s deixa de ser o único fim).
- Repetição: se a fala tem uma primeira parte incompleta seguida da repetição completa, só a completa fica; frases
  idênticas ou palavras repetidas dentro de uma frase não são tocadas.
- Métrica por interrupção, sem texto: evento `barge_in_stop` com motivo, ms do primeiro som até a parada e ms de
  áudio recuperado (`recoveredMs`). O fim do comando já é medido pelo registro de latência do turno.
- Rust (Windows/Fedora): não portado nesta etapa; a lógica é a de `desktop_word_gate.rs` e fica para depois.
