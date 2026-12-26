# Hands-free: pausa com volume zerado no Windows e no Fedora

Complementa `hands-free-volume-hold.md` (Android). Onde os dois divergem, vale este
arquivo para os computadores. Sem vibração: o computador não vibra.

## O que o usuário percebe

Quando a Aegis vai falar, ou está falando, e a saída está zerada, ela segura a fala
onde está e mostra, no lugar do visualizador, a linha discreta
"Volume zerado. Aumente para me ouvir." Quando o volume sobe, continua do mesmo ponto
em cerca de meio segundo e a linha some. Nada mexe no volume; não há som nem diálogo.
O leitor de tela anuncia a linha de forma educada (`role="status"`, `aria-live="polite"`).
Nunca aparece "Falando" enquanto ela está calada.

Se o volume ficar zerado por 45 s seguidos, a leitura termina e a resposta fica na conversa.

## Regra de "zerado" (`desktop_volume_hold.rs`, portátil e testado)

- mudo é zerado; nível abaixo de 0,005 é zerado;
- nível ilegível é "desconhecido": comporta-se como antes, sem segurar;
- Windows: o dispositivo de saída padrão (`IAudioEndpointVolume`) e a sessão do próprio
  aplicativo (`IAudioSessionManager` + `ISimpleAudioVolume`, o que o Misturador de Volume
  mexe). Qualquer um zerado segura;
- Fedora: só o dispositivo padrão, por `wpctl get-volume @DEFAULT_AUDIO_SINK@`
  ("Volume: 0.40", com " [MUTED]" quando mudo). A sessão do próprio aplicativo não é lida;
- o primeiro som segura com uma leitura zerada; depois, a sonda (a cada 250 ms) exige
  duas leituras seguidas, para um tropeço rápido não segurar a fala.

## Como segura

- Windows: `PlaybackControl` ganhou um segundo motivo de pausa (`hold_volume`), separado
  da pausa por interrupção. Uma retomada de interrupção com o volume zerado continua
  pausada. A sonda roda no laço que já escuta interrupções (`listen_for_interruption`),
  só enquanto existe saída aberta. O estado novo `volume_held` vai pelo mesmo evento
  `aegis-windows-voice-state`.
- Fedora: `pw-play` não tem pausa. Antes do primeiro som e entre pedaços, o escritor espera
  (`VolumeGate` em `linux_voice_audio.rs`). Com a fala em andamento, o `pw-play` recebe
  `SIGSTOP` e `SIGCONT`, para o que ele já tinha na fila não tocar sem ser ouvido. Se o
  sinal falhar, só os pedaços novos esperam. Estado `volume_held` em
  `aegis-linux-voice-state`.
- Ao desistir (45 s), as duas plataformas encerram como uma parada: o texto fica na conversa.

## Limites da pausa de interrupção no Windows (decisão 1)

Depois que ele para de falar, a Aegis tem 4 s para decidir; passado isso ela retoma, mas uma
decisão tardia ainda vale (`stop` para, `replace` troca). A captura da interrupção já
tem o limite próprio de 30 s do Windows, e ela fica calada enquanto ele fala. O Fedora não
tem interrupção por voz, então não tem essa pausa.

## Testes

- `desktop_volume_hold` (6, portátil): mudo/nível/ilegível, dispositivo e sessão,
  texto do `wpctl`, primeira leitura e duas leituras, soltar com som ou leitura ilegível,
  desistir uma vez em 45 s, intervalo de 250 ms. Cada regra falha se for desfeita
  (verificado trocando a lógica).
- `windows_voice_audio`: teste dos dois motivos de pausa (só compila aqui, ver abaixo).
- `tests/hands-free-settings-browser.mjs` (`checkVolumeNotice`, Windows e Linux): texto, anúncio
  educado, sem medidor, dentro da área do visualizador, mesma altura do cartão, coluna estreita,
  e o aviso sai com a retenção. Capturas com `AEGIS_VOLUME_SHOTS=<pasta>`.

## Verificação de compilação

- Fedora: `cargo check --lib --tests --locked` em contêiner Fedora 42 com GTK e WebKit,
  3 CPUs, rustc 1.94. Crate completa.
- Windows: `cargo check --lib --tests --locked --target x86_64-pc-windows-msvc` na crate
  completa, com a `windows` 0.62.2 real. Só a etapa de C (ring, SQLite) e de recursos (`.rc`)
  usou programas de mentira, porque aqui não há compilador do Windows; isso não afeta a
  checagem de tipos do código Rust. Não gera binário nem roda.

## Ainda não verificado

- Nenhum teste em Windows ou Fedora reais. Falta: `waveOut` seguir mesmo o endpoint
  `eMultimedia`; o Misturador de Volume mudar o `ISimpleAudioVolume` lido; o `SIGSTOP` no
  `pw-play` não derrubar o fluxo do PipeWire em pausa longa; retomada em até 0,5 s.
- Não existe a gravação de "não ouvida" para o servidor nos computadores. O desktop só manda a
  posição ouvida junto de uma fala dele (classificação de interrupção); a desistência por 45 s
  não tem fala, então hoje termina como parada local. Precisa de um pedido novo ao servidor.
- Windows: o cenário de "ruído sem fala em 2 s" não se aplica: a captura de interrupção
  já nasce com o trecho qualificado pelo detector de barge-in.
