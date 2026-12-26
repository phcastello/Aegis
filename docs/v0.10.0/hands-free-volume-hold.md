# Hands-free: pausa com volume zerado

Status: implementado no Android, com testes de JVM. Windows e Fedora ainda não.
Sem prova em aparelho: ver "Ainda não verificado".

## O que o usuário percebe

Quando a Aegis vai falar, ou está falando, e a saída de áudio está zerada, ela
segura a fala no ponto em que está. No telefone, o aparelho vibra duas vezes
(uma vez por resposta). Aparece um aviso discreto sob o visualizador:
"Volume zerado. Aumente para me ouvir."

Quando o volume sobe acima de zero, a fala continua do mesmo ponto e o aviso some.
Nada mexe no volume e nenhum som ou diálogo do sistema é disparado.

Se o volume ficar zerado por 45 s seguidos, a leitura termina. A resposta fica
na conversa. Hoje o término usa o mesmo caminho de "parar a leitura"
(`stopReading`), e a métrica `output_volume_hold_gave_up` é registrada.

## Regra de "zerado"

`HandsFreeVolumeZero.of` em `NodeHandsFreeOutputHold.kt`:

- mudo (`isStreamMute`) é zerado em qualquer índice;
- índice 0 é zerado;
- índice 1 **não** é zerado: no fluxo de chamada de muitos telefones o mínimo é 1,
  e esse nível ainda é audível;
- leitura impossível (exceção) é "desconhecido": a fala segue como antes, sem segurar.

A leitura usa `STREAM_MUSIC`, a mesma stream da sonda de volume que já existia.
No modo de duplex, a saída de chamada pode usar outra stream. Isso precisa ser
conferido no aparelho.

## Como funciona (Android)

- `HandsFreeOutputHold`: máquina de estados por resposta. O primeiro som exige uma
  leitura zerada. Depois, a sonda roda a cada 250 ms e exige duas leituras zeradas
  seguidas, para que uma queda rápida não segure a fala. Ao passar de 45 s zerado,
  desiste uma vez. A vibração dispara no máximo uma vez por resposta.
- `HandsFreeStreamingPcmSink.setVolumeHold`: segundo motivo de pausa, separado
  da pausa de interrupção. O áudio só toca quando nenhum dos dois motivos está
  ativo. Uma retomada de interrupção enquanto o volume está zerado continua pausada.
  Quando o volume sobe, a saída volta a tocar sem repetir nem pular quadros.
- `HandsFreeHaptics`: dois pulsos fortes (250 ms, pausa de 150 ms, 250 ms).
  Usa `USAGE_ALARM`, para não ser descartado no modo silencioso. Sem vibrador,
  não faz nada, e o aviso continua aparecendo. A chave de vibração do sistema
  continua valendo, se o Android a impuser. Detalhes do Não Perturbe e da desistência de
  45 s em `hands-free-interrupcao.md`.
- Ao vibrar, a captura de interrupção ignora fala por 950 ms (650 ms de pulsos
  mais 300 ms de cauda), para que o motor não seja tomado pela voz dela. Ver
  `docs/v0.8.0/android-vibration-barge-in.md`.
- O aviso fica no rótulo que já existe sob o visualizador (`NodeVoiceInteractionSession`),
  e só aparece com o estado "falando" e com a pausa por volume ativa.
- A permissão `android.permission.VIBRATE` foi adicionada ao manifesto. Não exige
  confirmação do usuário.

Lembretes falados mantêm a regra própria (já não falam com volume zero e caem
na notificação). Nada mudou ali.

## Testes

- `NodeHandsFreeOutputHoldTest` (8): regra de zerado, índice 1, leitura impossível,
  primeiro som, dip curto, vibração uma vez, 45 s desistindo uma vez.
- `NodeHandsFreeVolumeHoldSinkTest` (3): retomada de interrupção com pausa por
  volume continua pausada; liberar a pausa toca; segurar antes do primeiro som
  cria o aparelho pausado e o escritor espera.
- Verificado de propósito: sem o teste de retomada, a remoção da guarda
  `!heldByVolume` em `resumePlayback` faz o teste de retomada falhar.
- Suítes `com.aegis.node.NodeHandsFree*`: 510 testes, sem falhas.
- `scripts/hands-free-panel-contract.test.mjs`: duas afirmações de forma do
  código foram atualizadas para o novo formato (o ramo RESUME da item 1 e o
  rótulo de erro com o aviso). A intenção de cada uma permanece.

## Ainda não verificado

- Nenhum teste em aparelho. Falta: qual stream leva a voz no duplex (no aparelho de teste e
  other models); se o índice 1 aparece no stream de mídia; se `play()` falha depois de
  pausa longa; se a vibração é sentida e gravada pelo microfone (comparar com a
  cauda de 300 ms); se DND ou a chave de vibração a bloqueiam.
- `lint` do Android não foi rodado. O uso de `Vibrator.vibrate(VibrationEffect, AudioAttributes)`
  está atrás de `SDK_INT >= 26`; confirmar no lint.
- Não existe a mensagem "não ouvida" para o servidor. Hoje o término por 45 s
  conta como parada (`barge_in_stop`), não como "não ouvida". O contrato do
  servidor em `/api/chat/turns/{id}/complete` precisa ser lido antes de mudar isso.
- O aviso ainda não tem região "ao vivo" para o TalkBack.
- Windows (`windows_voice_audio.rs`, `IAudioEndpointVolume`) e Fedora
  (`wpctl get-volume`, `SIGSTOP`/`SIGCONT` no `pw-play`): não implementados.
  Não há como compilar Rust aqui, pela falta das bibliotecas GTK.
- O aviso na tela do computador (`DesktopVoiceStatus.vue`) e a captura de tela
  não foram feitos, porque dependem do Windows e do Fedora.
