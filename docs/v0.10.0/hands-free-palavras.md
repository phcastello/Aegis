# Parciais do STT realtime para interrupção por palavra — v0.10.0

Escopo deste trecho: somente o servidor. Ele encaminha transcrições parciais do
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
  cliente novo: responde 400 ao parâmetro extra; o cliente deve então repetir a
  conexão sem `partials` e manter o comportamento atual (regra 6 e regra 10).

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
- Estimativa de ruído contínuo: se o cliente abrir uma tentativa a cada 10 s com
  2,5 s de áudio cada, são 12 minutos de áudio enviado por hora. Isso é hipótese
  do espaçamento do cliente, não garantia do servidor.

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
