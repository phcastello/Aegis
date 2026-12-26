# Hands-free: pausa com volume zerado

Status: implementado no Android, no Windows e no Fedora (veja também `hands-free-volume-hold-desktop.md`). Testes de JVM e de Rust; o Windows foi só compilado.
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
- O aviso fica no rótulo que já existe sob o visualizador (`NodeVoiceInteractionSession`).
  Ele segue a pausa, não o estado: aparece com "processando" (pausa antes do primeiro som, o caso
  principal) e com "falando", e some quando a pausa acaba (`handsFreeVolumeNotice`).
- Durante a pausa nada toca, então não há eco: o microfone de interrupção é julgado como antes
  da reprodução (`outputHeld` em `HandsFreeBargeInCapture`) e a interrupção é aceita mesmo sem som
  saindo. Ele pode falar, mandar parar ou pedir outra coisa.
- A vibração dos 950 ms é ignorada (`speechVeto`): o som é descartado e o ouvinte continua.
- Todo motivo de parada aparece sob o visualizador por 6 s e depois o painel fecha, com as mesmas
  palavras em todos os sistemas: "Parei porque você pediu.", "Sem volume. A resposta está na
  conversa.", "A resposta foi interrompida por uma falha. Ela está na conversa."
- Uma resposta nova que já tinha começado (texto guardado ou som tocado) e falhou é dita como falha;
  a resposta antiga só volta quando a nova não deu nada para ouvir nem para ler.
- Fim por 45 s: a posição não ouvida é enviada ao servidor (`POST /api/voice/unheard`) depois que
  o turno termina, com novas tentativas, e o servidor a guarda na própria resposta, na conversa
  a que ela pertence (`VoicePlaybackContext.AttachUnheard`). Qualquer turno seguinte dessa conversa
  (voz ou digitado) mostra ao modelo que o trecho não foi ouvido. Se a próxima pergunta abrir
  outra conversa, a marca continua na conversa certa. O envio é o mesmo no Windows e no Fedora.
- Decisão tardia: quando a resposta já terminou, o turno não espera mais o veredito (antes esperava
  até 30 s). Esse veredito tardio é descartado; ele repete o pedido se quiser. Se decidir falhar de
  forma inesperada, a fala é retomada.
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
- O envio da posição não ouvida só tem teste de ponta a ponta no servidor e na chamada do telefone;
  a ligação dentro do `NodeHandsFree` (que depende do Android) não tem teste automático.
- Uma tentativa de envio que falhar nas três vezes se perde (fica só a métrica `unheard_record_failed`).
- O aviso do telefone não tem região "ao vivo" para o TalkBack (o do computador tem, `aria-live="polite"`).
- Windows e Fedora: veja o documento do computador.
