# Hands-free: pausa com volume zerado

Status: implementado no Android, no Windows e no Fedora (veja também `hands-free-volume-hold-desktop.md`). Testes de JVM e de Rust; o Windows foi só compilado.
Sem prova em aparelho: ver "Ainda não verificado".

## O que o usuário percebe

Quando a Aegis vai falar, ou está falando, e a saída de áudio está zerada, ela
segura a fala no ponto em que está. No telefone, o aparelho vibra duas vezes
(uma vez por resposta). Aparece um aviso discreto sob o visualizador:
"Volume zerado. Aumente para me ouvir."

Quando o volume de mídia sobe de verdade acima de zero, a fala continua do mesmo ponto e o aviso some.
Ela espera cerca de 0,6 s depois do último toque no botão, para você terminar de ajustar. Se você
subir só o volume de chamada, ou se a leitura do volume falhar, a pausa continua.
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
  seguidas, para que uma queda rápida não segure a fala. A pausa só termina quando o volume de mídia
  está acima de zero e ficou igual ou subiu por 600 ms desde a última mudança, em duas leituras
  (`HandsFreeVolumeRelease`). Leitura impossível nunca termina uma pausa. Ao passar de 45 s zerado,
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
- Decisão tardia: mesmo depois que a resposta terminou, o turno espera o veredito (até 30 s), para
  que o pedido novo dele nunca se perca. Se decidir falhar de forma inesperada, a fala é retomada.
- A permissão `android.permission.VIBRATE` foi adicionada ao manifesto. Não exige
  confirmação do usuário.

Lembretes falados mantêm a regra própria (já não falam com volume zero e caem
na notificação). Nada mudou ali.

## Botões de volume com a tela bloqueada (2026-12-26)

Relato: com o volume zerado ela segurou a voz, mas o botão de aumentar não fez nada e ela voltou a falar.

O que as fontes do Android 14 mostram (AOSP, `AudioService.getActiveStreamType`,
`MediaSessionService.dispatchAdjustVolumeLocked`, `MediaSessionRecord.adjustVolume`):

1. Durante a conversa o modo de áudio é `MODE_IN_COMMUNICATION`. Nesse modo
   `getActiveStreamType` devolve sempre o volume de chamada, mesmo que a janela peça mídia
   (`volumeControlStream`) e mesmo por uma sessão de mídia local. Por isso o botão não mexia no que se ouve.
2. Com a tela apagada, o botão só vai ao serviço de sessões, e sem áudio tocando ele é descartado
   (`musicOnly`). Na pausa nada toca, então nada acontecia.
3. A Aegis só parava a pausa com uma leitura de mídia acima de zero. Se um toque levou a mídia de 0 para 1
   (quase inaudível), ela voltava a falar na hora. Esta sequência é hipótese, não foi observada.

O que foi feito:

- `HandsFreeVolumeKeys` + `HandsFreeMediaSessionPort`: **só enquanto a pausa por volume zero dura**
  existe uma sessão de mídia de volume remoto no estado "tocando" (abre ao começar a pausa, fecha ao
  terminar, antes de a fala voltar, e no fim do turno). Ela é a sessão de volume padrão em qualquer modo e
  com a tela apagada. A sessão tem um `MediaSession.Callback` vazio de propósito: sem callback o Android
  descarta o ajuste (`MediaSession.dispatchAdjustVolume` só entrega se há callback) e o botão seria engolido.
  Com ele, o botão chega ao `VolumeProvider.onAdjustVolume`, que só chama `adjustStreamVolume(STREAM_MUSIC)`
  com a direção do botão. A sessão não tem texto nem imagem.
- Por que não durante a resposta toda: uma sessão ativa vira a sessão dos botões de mídia e pode fazer o
  botão play do fone, que antes retomava outro tocador, não fazer nada até ele ser iniciado à mão. Aberta só
  na pausa, o custo some fora dela. Mudança em relação à especificação: com a tela apagada, enquanto ela
  pensa ou fala (sem pausa), os botões não são tratados por ela; só o painel com a tela acesa os trata.
  **Pede o sim do dono.** Custo que resta na pausa: se a Aegis já estava na lista de quem tocou som, o
  fone pode ficar sem destino naquele momento; não achei API pública que exclua a sessão dos botões de mídia.
- Painel da tela bloqueada: `volumeControlStream = STREAM_MUSIC` na janela e, enquanto há resposta, a janela
  trata os botões de volume ela mesma na mídia. Cobre a tela acesa e bloqueada.
- A Aegis continua sem mudar o volume por conta própria: só a mudança que o botão pediu.
- Métricas sem conteúdo (`output_volume_hold_hold`, `_change`, `_release`): modo de áudio, índice de mídia,
  índice de chamada, mudo e motivo do fim (`media_volume_up`, `answer_over`, `gave_up`).

Outros caminhos que poderiam terminar a pausa foram seguidos no código: o clique ou a vibração da tecla não
abre pausa nem retoma (`resumePlayback` respeita `heldByVolume`); o toque fora do painel fecha a conversa e é
outro caso; só a leitura de volume liberava a pausa. Leitura impossível antes liberava, agora não.

Provado pelas fontes: o roteamento do Android descrito acima e a lógica da pausa (testes de JVM).
Precisa do aparelho (testar com a tela acesa e com a tela apagada: só a apagada usa a sessão): se o Samsung manda o botão à sessão de volume remoto com a tela apagada; se a
barra que aparece é a de música; se o botão de fone (play/pause) deixa de ir ao tocador anterior
durante a pausa (a sessão pode virar a sessão dos botões de mídia; reduzido, não eliminado);
se o Samsung desligou `config_volumeAdjustmentForRemoteGroupSessions` (aí a sessão remota é ignorada); se o painel de volume mostra uma linha extra da sessão remota. Se a sessão não bastar nesse
fabricante, o plano seguinte é manter a saída de mídia dela tocando silêncio digital durante a pausa.

## Testes

- `NodeHandsFreeOutputHoldTest` (14): regra de zerado, índice 1, leitura impossível, primeiro som,
  dip curto, 0 para 1 não libera, libera só depois de estabilizar, volta a zero reinicia o tempo,
  leitura impossível não libera, vibração uma vez, 45 s desistindo uma vez, `HandsFreeVolumeRelease`.
  Verificado de propósito: sem a espera de 600 ms o teste de liberação falha.
- `NodeHandsFreeVolumeKeysTest` (4): a sessão não abre sem pausa, abre uma vez por pausa, sempre fecha, e uma
  sessão recusada não quebra a resposta. O teste de contrato confere que o callback existe; o caminho real
  pelo `MediaSession` não tem teste automático.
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

## Resultado de pesquisa falado em segundo plano

Quando a pesquisa termina e ela fala sozinha, sem chamada, o painel de voz aparece como depois da chamada: no instante em que o primeiro som vai sair (depois do aviso de volume zero, que continua com a notificação própria) e fica até o fim da janela curta de escuta. Com a tela apagada ela acende uma vez; com a tela ligada, bloqueada ou em outro app, o painel só aparece, sem acender nada. Se a sessão foi cancelada antes de falar, nada aparece. Os controles e a privacidade na tela bloqueada são os mesmos da chamada.

Cada passo desse pedido de painel deixa um evento `research_panel` com um código curto, sem conteúdo, nos diagnósticos de voz: `not_owned` ou `cancelled` (nada pedido), `requested_screen_on` ou `requested_screen_off`, `dropped_epoch`, `dropped_lease`, `dropped_session` ou `dropped_cancelled` (pedido descartado antes de sair), `no_service`, `service_not_ready` ou `dispatch_failed` (o sistema não recebeu), `dispatched`, `onshow` (o sistema chamou a janela), `onshow_token_mismatch` (a janela se fechou por achar a conversa outra), `drawn` (primeiro desenho) e `closed_before_draw`. O último código de uma pesquisa falada diz onde o painel parou. Como mitigação, sem causa confirmada, se o painel não foi desenhado em cerca de 700 ms e ela ainda fala, o pedido é refeito até somar três (`requested_again`, com o número em `attempt`).
