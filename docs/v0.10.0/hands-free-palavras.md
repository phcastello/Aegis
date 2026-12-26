# Parciais do STT realtime para interrupção por palavra — v0.10.0

Servidor e Android (Windows e Fedora ficam para depois). O servidor encaminha transcrições parciais do
relay realtime para clientes que pedem, mantém o fluxo atual para clientes antigos
e oferece um teste de medição. A decisão de quando pausar a fala fica no cliente
(regras 1 a 5, 7 a 9 do plano em `artifacts/v010-plan/word-interruption-spec.md`).

## Contrato nativo (adição opcional)

`GET /api/voice/transcriptions/realtime?transcriptionRequestId=<UUID>&partials=true`

- `partials=true` é opcional. Sem ele, o contrato é exatamente o da v0.8.0: `ready`,
  depois `final` ou `error`. Nenhum evento parcial é enviado.
- Com `partials=true`, o servidor envia, entre `ready` e `final`:

```json
{"type":"partial","transcriptionRequestId":"UUID","text":"texto parcial atual"}
```

- Cada `partial` é uma hipótese do trecho em curso. Não é acumulado, não autoriza
  conclusão e não substitui o `final`, que continua sendo o único resultado.
- Qualquer outro valor de `partials` (ou parâmetros extras) responde 400, como antes.
- Cliente antigo com servidor novo: nunca envia `partials`. Servidor antigo com
  cliente novo: responde 400 ao parâmetro extra; a checagem falha e o celular volta
  à pausa imediata de antes por 60 s (regra 6 e regra 10).

## Privacidade e métricas (regra 11)

- O texto parcial nunca é gravado, nunca é logado e nunca chega a modelo, memória
  ou ferramentas. Ele sai apenas para o socket do cliente que pediu.
- O log `aegis_stt_realtime` ganhou `FirstPartialMilliseconds`: tempo do primeiro
  byte de áudio recebido até o primeiro parcial do provedor (`-1` se não houve
  parcial). `CommitMilliseconds` continua medindo do commit até a conclusão.
- Nenhum log contém texto, nem parcial nem final.

## Provedor: o que a referência oficial diz

Fonte: referência ElevenLabs de speech-to-text realtime
(`elevenlabs.io/docs/api-reference/speech-to-text/v-1-speech-to-text-realtime`),
consultada em 2026-12-26.

- Tipos de mensagem do servidor incluem `session_started`, `partial_transcript`,
  `committed_transcript`, `committed_transcript_with_timestamps`, `error` e
  `rate_limited`, `commit_throttled`, `session_time_limit_exceeded` (estes últimos
  sem limites numéricos publicados).
- `commit_strategy=manual` exige commit explícito: o campo `commit: true` em um
  `input_audio_chunk`. O relay usa exatamente isso.
- A referência não descreve tags de evento sonoro no texto. O tipo `audio_event`
  aparece só em palavras diarizadas, que este relay não pede. Por isso o filtro de
  ruído continua obrigatório no cliente; o servidor não tenta interpretar sons.
- `no_verbatim=true` remove disfluências. A referência não diz se afeta eventos
  sonoros. Não assumir isso sem medir.
- `language_code=pt` é fixo; `include_language_detection=false`. Nenhuma detecção
  de idioma acontece no relay.
- Sessão dura até 12 horas. Não há limite de taxa ou de concorrência publicado.
- Formato exigido: `pcm_16000`, mono, com `sample_rate` em cada chunk.

## Limites do relay (valores reais no código)

| Limite | Valor | Onde |
|---|---|---|
| Conexão com o provedor | 8 s | `RunAsync` |
| Turno inteiro | 40 s | `RunAsync` |
| Espera após o commit | 10 s | `commitDeadline` |
| Áudio por tentativa | 23 s (736 000 bytes) | `MaximumAudioBytes` |
| Frame do cliente | 64 000 bytes | `MaximumFrameBytes` |
| Frame do provedor | 65 536 bytes | `ReceiveJson` |
| Segmentos confirmados | 32, até 16 000 caracteres | `ReceiveOutput` |
| Sessões paga simultâneas | 4 no total, uma por identidade | `RealtimeTranscriptionCapacity` |

Não há timeout de ociosidade próprio: quem fica sem enviar áudio esgota o turno de
40 s. Parciais não têm limite de quantidade próprio além do turno.

## Fechamento antecipado sem commit

Se o cliente fecha antes do commit, a tarefa de entrada termina, o relay lança
`client_disconnected`, aborta o socket do provedor e não envia `final`. O áudio já
enviado fica cobrado pelo tempo; nenhum texto é entregue nem retido. Não há
nova tentativa automática: o cliente decide.

## Custo (estimativa, não medida)

- A cobrança do provedor é por tempo de áudio enviado. O preço depende da conta
  e não está no repositório. Se a conta cobrar parciais à parte, a referência não
  diz; confirmar na fatura antes de liberar.
- Só há checagem enquanto ela fala (ou pensa). Pior caso de ruído contínuo: 2,5 s de
  áudio por tentativa e intervalo de até 1,5 s, ou seja 62% do tempo dela falando.
  Se ela fala 20 min numa hora com vento constante, são cerca de 12 min de áudio
  a mais; se falasse a hora toda, 37 min (teto teórico). Cachorro latindo a cada 2 s
  (latido de 0,4 s): 30 tentativas por minuto, cerca de 12 s de áudio por minuto,
  isto é, 12 min por hora de fala. Sem ruído, só as palavras dele (como antes).

## Orçamento de tempo e medição (pendente)

- Não medido ainda. O orçamento de "primeira palavra até silêncio" precisa do
  provedor real.
- Teste `MeasureLiveProviderFromWavWhenConfigured` em `RealtimeTranscriptionTests`.
  Sem as variáveis `AEGIS_STT_MEASURE_WAV` (WAV 16 kHz mono PCM até 23 s) e
  `AEGIS_STT_MEASURE_KEY`, ele retorna sem fazer nada. Com elas, envia o áudio em
  tempo real pelo relay real e imprime apenas tempos: primeiro parcial, commit,
  final após commit, e os valores do servidor. Não imprime texto.
- Esta rodada não chamou o provedor. Os números de latência ainda são desconhecidos.

## Testes desta mudança

- `PartialTextIsForwardedOnlyToClientsThatAskForIt`: com `partials=true`, o cliente
  recebe o parcial antes do final. O teste falha se o encaminhamento for desligado.
- Clientes sem o parâmetro: coberto por `ManualLocalCommitAggregatesConfirmedSegments...`,
  que envia um parcial antes do commit e exige que o próximo evento seja `final`.
- Não há teste automatizado do log de `FirstPartialMilliseconds`. Está exposto no
  resultado e no log, mas só foi exercitado pela medição real.

## Android: o que ele ouve e em quanto tempo (regras 1 a 8, 10 e 11)

Caminho real: microfone, detector de voz (`HandsFreeBargeInCapture`), `HandsFreeRealtimeWordCheck`
(porta `HandsFreeWordCheck`, com o portão `HandsFreeWordGate`), transcrição separada com
`partials=true`, regra de texto `HandsFreeInterruptionWords`, e só então `onSpeech` e
`HandsFreePauseDecision`. O volume do aparelho nunca muda: só o ganho do áudio dela
(`HandsFreeDuck`, -8 dB, rampa de 100 ms, uma constante).

| Cena | O que ele ouve | Depois de quanto tempo |
|---|---|---|
| Vento por 10 s | Ela abaixa 8 dB e volta; nunca para | Abaixa em 0,1 s; volta aos 2,5 s; nova tentativa após 0,25 s, depois 0,5 s e 1 s |
| Cachorro a cada 2 s, 1 min | Abaixa e volta a cada latido; nunca para | 1 tentativa por latido, fecha ao fim do latido |
| Celular vibrando, `[som]` | Nada além do abaixar | Fecha sem palavra |
| "aham" | Nada (ela segue) | Fecha ao fim do som; só vale como fala se vier mais palavra |
| "para" | Ela para | Primeiro parcial do provedor (medir; ver abaixo) |
| "espera, não é isso" | Ela para na primeira palavra, sem esperar a frase | Primeiro parcial com "espera" |
| Palavra que ela também diz | Para só se o cancelador marcar que o som é dele ou se vier outra palavra | Igual a "para" |
| A própria voz dela (eco) | Nada | Fecha como `echo`; a regra tolera 1 letra errada em palavra de 4+ letras |
| TV falando na sala | Ela para (é palavra, não é a fala dela) | Igual a "para"; limite conhecido |
| Sem transcrição (offline, servidor antigo) | Ela para no primeiro som, como antes | Imediato; fica assim por 60 s |
| Segunda interrupção logo depois | Checa de novo na hora | Sem espera, o intervalo zera com palavra |
| Ruído enquanto ela pensa | Nada cancela nem reinicia; não há o que abaixar | Fecha em 2,5 s |
| Volume zero | Só palavra conta, igual | Igual a "para" |

Regra de eco (regra 3): compara as palavras ouvidas com o texto do trecho que toca e
os vizinhos (na retomada, com o texto da resposta lembrada; na pesquisa o aparelho não
tem o texto, então só vale a evidência do cancelador). O veredito "é dele" vem da maioria
dos quadros do som durante a checagem, não do quadro do início. Se todas as palavras
existem no texto dela (tolerando 1 letra errada), é eco; uma ou duas palavras repetidas
só são dele quando a maioria dos quadros é independente, mas 3 ou mais palavras dela em
sequência são eco sempre.

Transcrição parada (rodada de revisão): se o servidor não responde `ready` em 0,9 s, ou
a última palavra não vem em 1,2 s depois do fim do som, vale a pausa de antes e a
memória "indisponível" (60 s) fica no controlador, não no ouvinte. O relógio de ruído da
pausa começa na pausa, não no último som. Quando o som dele termina, o microfone
continua lido enquanto se espera a palavra final; voz nova nessa espera abre a próxima
checagem, e o espaçamento conta do fim do som. Se a resposta termina durante uma
checagem (ou antes do primeiro som), o microfone só fecha depois dela, no máximo 2,5 s;
uma palavra nesse momento ainda vira interrupção.

Orçamento do "para" (estimado, não medido): detector 0,1 a 0,2 s, primeiro parcial do
provedor mais rede 0,3 a 0,7 s, decisão em 20 ms por quadro, pausa quase imediata.
Total estimado 0,5 a 0,9 s; antes era 0,15 a 0,3 s. O abaixar de 8 dB já ocorre aos 0,1 s.
Medido: nada com o provedor real. A medição fica com o coordenador usando o teste
`MeasureLiveProviderFromWavWhenConfigured`.

Métricas (regra 11): `word_check_<motivo>` e o evento `word_check` com motivo, ms até o
primeiro parcial e ms até a decisão. Motivos: word, no_word, echo, acknowledgement,
transcription_unavailable, spaced_out. O texto é julgado e descartado: nunca guardado nem logado.

Provas: `NodeHandsFreeWordCheckTest` (cenas, relógio e transcrição falsos),
`NodeHandsFreeBargeInCaptureTest` (captura real com a checagem real: vento sem palavra
nunca pausa, "Para" pausa), `NodeHandsFreeWordGateTest`, `NodeHandsFreeDuckTest`,
`NodeHandsFreeVolumeHoldSinkTest`, `NodeHandsFreeRealtimeTest`.
