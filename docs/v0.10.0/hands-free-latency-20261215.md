# Latência do modo mãos-livres na v0.10.0

Este documento registra o que foi feito na linha de latência do modo mãos-livres,
em qual revisão, o que o campo mostra antes das alterações, o efeito estimado de
cada unidade e o que ainda não foi medido. Ele usa o vocabulário do
[protocolo de latência acústica](hands-free-latency-protocol.md): **A** é a
ativação, do fim de “Aegis” até o bipe; **B** é a resposta, do fim do pedido até
a fala que responde.

## O que foi feito e em qual revisão

- Revisão integrada: branch `perf/hands-free-latencia-20261215`, no commit
  `354111d`, sobre a base `f378029` (branch `codex/v010-android-assistant-recovery`).
- Alterações de desempenho no Android e no Linux, telemetria de etapas nos dois
  clientes e no desktop, um cabeçalho de rota de transcrição no backend e
  ferramentas offline para comparar exportações e analisar gravações. A lista
  completa, com cada commit, está na seção
  [Alterações por unidade](#alterações-por-unidade).
- As exportações analisadas são Android (bateria e latência) e Linux (ativação),
  ambas na versão `0.10.0-unstable.18`, de 15/12/2026. Os agregados diários cobrem
  02 a 15/12 e a janela recente cobre 11 a 15/12, no fuso America/Sao_Paulo.

## Como ler os números

- **Estimativa de software, não medição acústica.** Todo número de campo deste
  documento vem da telemetria do produto, que registra marcos internos (candidato
  observado, cue enfileirado, reprodução devolvida). Ele não mede quando o som sai
  do alto-falante nem quando o microfone o capta. O atraso de saída do sistema, da
  placa e do Bluetooth fica fora dele.
- **Nenhuma medição acústica foi feita.** Não havia telefone nem notebook na
  bancada. Por isso, nenhum valor de A ou B deste documento é acústico.
- **Percentis.** p50 é a mediana. p95 usa o método de posição mais próxima (o
  ceil(0,95·n)-ésimo menor valor). Com n menor que 20, o analisador imprime
  “amostra insuficiente”, e este documento não atribui percentis a esses grupos.
  Só sucessos entram nos percentis. Falhas ficam em distribuição separada.
- **Populações.** Os agregados de ativação do Android têm 56 ativações concedidas
  (02 a 15/12). A janela recente tem 5 ativações (11 a 15/12). No Linux, há 18
  ativações concedidas em 24 registros, com 6 `coordinator_unavailable`.
- **Offsets não são comparáveis entre plataformas.** Android e Linux usam origens
  e detectores diferentes. Compare tendências dentro de cada plataforma.

## Linha de base de campo

### Ativação (A) no Android

- Agregados de 02 a 15/12, 56 ativações concedidas: média 842,2 ms, máximo 1.871 ms.
- Médias por etapa: observação da leitura primária 99,1 ms; espera pelas amostras
  do lookahead 78,6 ms; verificação local 157,8 ms; espera do coordenador 355,8 ms;
  observação da concessão 63,8 ms; concessão até o pedido do bipe 87,1 ms.
- Leituras de identidade dentro desse total: 44,9 + 83,9 + 80,6 = 209,4 ms por
  ativação (25%).
- Janela de 11 a 15/12, 5 ativações (amostra insuficiente para percentis): 687,
  718, 721, 830 e 994 ms; mediana 721 ms, média 790,0 ms. Leituras de identidade
  dentro dessa janela: 99,8 ms.
- Rede do claim: conexão nova em 34 de 56 ativações (61%). Nas conexões novas, DNS
  161,2 ms em média (máximo 1.049 ms), conexão com TLS 131,1 ms (TLS 71,0 ms),
  requisição até os cabeçalhos 42,3 ms, espera de arbitragem no servidor 0,6 ms e
  autenticação no servidor 3,4 ms.
- Bipe: enfileirar até o primeiro avanço do player 86,3 ms (n=36). Esse avanço não
  mede som físico.
- Eleições: 56 concedidas, 17 suprimidas e 4 indisponíveis.

### Ativação (A) no Linux

- 18 concedidas em 24 registros; 6 `coordinator_unavailable`.
- Origem estimada até `cue_enqueued`: p50 341,5 ms, máximo 1.840 ms. Candidato até
  `cue_enqueued`: p50 285,5 ms.
- Claim: p50 210,5 ms, máximo 1.131 ms.
- Concessão até `cue_enqueued`: p50 51,5 ms, máximo 425 ms.
- `cue_enqueued` até o fim do processo do bipe: p50 185,5 ms. O p95 não é
  conclusivo (n menor que 20).

### Resposta (B) no Android

Agregados de 02 a 15/12. As etapas não são pareadas entre si, e cada uma tem o
seu próprio n.

- Último quadro ativo até áudio útil entregue: n=12, média 11.290 ms (mínimo
  5.597 ms, máximo 16.503 ms).
- Fechamento (`vad_endpoint_estimate`): n=26, média 855 ms.
- STT em tempo real residual: n=10, média 260 ms.
- STT em lote: n=12, média 1.708 ms (573 a 3.659 ms).
- Chat até o primeiro segmento final recebido: n=23, média 4.631 ms (1.511 a
  11.213 ms).
- Síntese até o primeiro byte: n=23, média 1.711 ms (1.434 a 1.956 ms).
- Síntese até PCM útil disponível: n=17, média 2.584 ms.
- Síntese até PCM útil entregue: n=12, média 2.859 ms.
- Contadores: 20 interrupções por barge-in (19 durante o processamento), 46 sessões
  canceladas e 6 turnos cancelados.
- Os 3 turnos detalhados ainda presentes estão cancelados ou interrompidos. **Não
  há amostra válida de B com resposta correta, por isso não há p50 de B.** O melhor
  valor observado de último quadro até áudio útil (5.597 ms) não tem confirmação de
  resposta correta.
- Evento de 13/12, um turno, medido no relógio de parede do mesmo processo: modo
  de áudio trocado, caminho com cancelamento de eco pronto em 371 ms e estado
  “speaking” 234 ms depois. O handover de reprodução no primeiro PCM custa
  aproximadamente 0,25 a 0,97 s e é serial depois do primeiro PCM.

### Resposta (B) no Linux

Não era exportada. Passa a ser exportada com `turnActivations` (seção
[Telemetria nova](#telemetria-nova-glossário)). Não há linha de base de campo.

## Alterações por unidade

A tabela traz, para cada unidade, a dependência que bloqueava o passo seguinte, como
ela foi preservada, quanto sai do total e a evidência. A última coluna é o commit.

| Unidade | Plataforma | Dependência / preservação | Ganho | Tipo de evidência | Commit |
|---|---|---|---|---|---|
| Memo do cofre | Android | Cada leitura de identidade decifrava o mesmo registro no AndroidKeyStore. O texto decifrado fica só em memória, chaveado pelo ciphertext exato; a chave do keystore continua sendo consultada a cada leitura; ciphertext ausente ou diferente descarta o memo. | A: até 209,4 ms por ativação (média de 56) e até 99,8 ms na janela recente. B: 21 leituras antes do primeiro PCM útil num turno de um segmento (22 no turno); cada leitura custou 23 a 84 ms no caminho de ativação. | Teste JVM de contagem; custo por leitura vem do campo (ativação). Resíduo do `getKey` não medido. | `b7c3860` |
| Prefixo do verificador | Android | A verificação ONNX esperava parada os 160 ms do lookahead. Os quadros que só dependem de PCM já capturado são pontuados enquanto as 2.560 amostras finais chegam. Janela, limiares, PCM e os 160 ms não mudam. Só vale para os grafos fixados; outro grafo usa o caminho original sem cópia nem tarefa. | A: até a espera residual por amostras (61 ms na janela recente; 78,6 ms na média de 56). Na máquina de desenvolvimento, trabalho após o lookahead 51,7 → 4,7 ms (mediana, 164 fixtures). | Scores idênticos bit a bit antes e depois em 164 fixtures (pacote e grafos fixados); 984 pares prefixo×completo iguais. | `f461f40`, `22d2339` |
| Credencial de voz numa leitura | Linux | Cada verificação lia o keyring duas vezes. Um único snapshot dá a mesma resposta (8 casos de equivalência). | 2 → 1 leitura por verificação. Em ms: a medir com os novos marcos do claim. | Testes de equivalência. | `8aa9615` |
| Bipe antes da faxina pós-concessão | Linux | O bipe esperava liberar o detector, publicar o estado e emitir o evento de conversa. Agora o PCM do bipe é submetido primeiro; a captura continua aberta o tempo todo. | A: 51,5 ms (p50) e até 425 ms (pior caso) saem de antes do bipe, pelos dados de campo. | Teste de contrato de ordem; campo (n=18). | `9f66eb0` |
| Saída de resposta aberta no pedido de síntese | Linux | O `pw-play` só era criado no primeiro PCM. Agora abre quando o primeiro segmento vai para síntese; “speaking” continua no primeiro PCM; turno sem síntese não abre nada; saída não usada é descartada sem amostra. | B: cerca de 51 ms até o primeiro áudio na bancada (p50 59,9 → 8,7 ms; p95 70,1 → 10,6 ms; 30 ensaios por variante; silêncio digital 0). | Bancada com saída de áudio nula (null sink) na máquina de desenvolvimento; não medido em notebook. | `affb2c0` |
| Marcos do claim | Linux | Só telemetria: identidade, envio, cabeçalhos, corpo e revalidação. | — | Testes. | `42cb57c` |
| Marcos por etapa do turno e exportação de turnos | Linux (código compartilhado com Windows) | `run_controlled_turn` mantém a assinatura; observador opcional. Anel de 24 turnos, sem texto nem áudio; capturas vazias viram contador. | — | Testes; o comparador lê a exportação. | `b3f91e7`, `7d612c4`, `0bfd530` |
| Marcos de bipe e handover, rota de STT, reuso de conexão, tipo de turno | Android | Só telemetria, com tokens de lista fechada. | — | Testes. | `a07f57b`, `333d2e9`, `6379e3b` |
| Cabeçalho `X-Aegis-Stt-Route` | Backend | Aditivo (`primary` ou `fallback`); corpo da resposta idêntico. | — | Testes. | `708e935` |

Ferramentas, que não alteram o aplicativo: o comparador
`scripts/hands-free/compare-wake-exports.py` (`14d52fc`, `919ee68`, `354111d`); o
analisador `scripts/hands-free/acoustic-latency.py` (`c749872`, `dae18d5`); a bancada
`scripts/hands-free/bench-pipewire-output-open.py` (`d1a8298`); e o
[protocolo](hands-free-latency-protocol.md).

O commit `22d2339` altera os mesmos arquivos do verificador que `f461f40`, e
a linha “Prefixo do verificador” cobre os dois. O brief não separa o efeito de
cada um, e este documento também não o separa.

## Telemetria nova (glossário)

- **Android, ativação:** `cue_track_built` e `cue_pcm_written`.
- **Android, turno:** `playback_prepare_started`, `playback_processing_retired`,
  `playback_mode_ready`, `playback_route_ready` e `playback_device_ready`. As durações
  são `playback_handover`, `playback_processing_retire` (inclui a aquisição do foco
  da sessão), `playback_mode_switch`, `playback_route_open`, `playback_device_open` e
  `playback_ready_to_play`. Também `sttRoute` (`realtime`, `batch_direct`,
  `batch_recovery`, `prepared_interruption`, `interrupted`), `sttRouteReason`,
  `sttProviderRoute`, `<stt|chat|tts>ConnectionReused`, `<stt|chat|tts>Protocol` e
  `turnKind` (`after_cue`, `continuation`, `assistant_activation`, `barge_in`). Teto
  de 36 pontos por turno.
- **Linux, claim:** `claim_identity_lock_acquired`, `claim_identity_checked`,
  `claim_request_started`, `claim_headers_received`, `claim_body_read`,
  `claim_identity_recheck_lock_acquired` e `claim_identity_rechecked`. Pós-concessão:
  `detector_released`, `capture_state_published` e `conversation_event_emitted`.
- **Linux, turno:** `turnActivations` (últimos 24 turnos) com `outcome`, `kind`,
  `sttRoute`, `sttProviderRoute`, `outputEarlyOpened`, `queuedBlocksAtCue`,
  `blocksBeforeSpeechEstimate`, `endpointSilenceFrames`, `capturedBlocks`,
  `firstUsefulPcmFrame` e `durationsMs` (lista no código, `TURN_SPANS`). Capturas
  vazias ficam em `turnCounters`.
- **Pedido colado à ativação:** no Linux, compare `blocksBeforeSpeechEstimate` com
  `queuedBlocksAtCue`. No Android, nenhum campo marca fala colada; `speech_floor`
  indica fundo alto e estável antes da palavra de ativação.

## O que o backend consome

Medido com provedores falsos, em processo (não com provedores reais):

- Tempo próprio: chat até o primeiro segmento final enviado p50 3,0 a 3,5 ms (p95
  5,0 a 7,1 ms); síntese até o primeiro byte p50 0,42 a 0,47 ms; transcrição de 5 s
  p50 0,31 a 0,52 ms. N=200 após 20 de aquecimento. O valor não cresce com o atraso
  do provedor (0, 40 e 200 ms).
- Banco: 8 a 9 leituras e 2 escritas em série até o primeiro segmento; 1 leitura no
  pedido de síntese. Cada ida ao PostgreSQL custa cerca de 0,26 a 0,37 ms no mesmo
  host (pgbench), o que dá 2,6 a 5,6 ms por turno como piso. Leituras independentes
  sobrepostas renderiam no máximo 1,0 a 2,2 ms e exigiriam outro DbContext; não vale.
- Cópias e serialização: bem abaixo de 1 ms por turno.
- Payload do modelo (fixture sintética): 18,6 KB; prefixo comum entre turnos
  consecutivos 76,6%. A primeira diferença é o item de contexto com data e hora. O
  cache de prompt do provedor já é pedido (modo implícito e ponto de corte explícito
  no primeiro item). No mesmo turno e com o mesmo relógio, os bytes são idênticos.
- Pedido simples e pedido com ferramenta montam o mesmo contexto, as mesmas
  instruções e o mesmo esquema de ferramentas antes do provedor. Não há roteador.
- Proxy: com nginx padrão, o buffer não atrasa o primeiro byte nem os 7.680 bytes do
  limiar de partida do Android (diferença de até 0,05 ms). Por isso
  `X-Accel-Buffering` não foi acrescentado ao stream de voz.
- A síntese fica no serviço `aegis-tts`, fora deste repositório. O piso de 1,43 s do
  primeiro byte não está no controlador, que repassa e descarrega a cada leitura.

## Limite dos contratos atuais

- Fechamento nominal: Android 800 ms (855 ms medidos; a leitura em blocos de 200 ms
  soma de 0 a 200 ms). Linux, 70 blocos de 20 ms, ou seja 1,4 s. Isso consome 57% e
  93% do alvo de 1,5 s antes de enviar o áudio.
- Fechamento mais o menor primeiro byte de síntese observado (1,43 s) já passa de
  1,5 s e de 2 s nos dois aparelhos, mesmo com tempo de modelo zero. Cobertura em
  1,5 s e em 2 s: zero sob os contratos atuais.
- Melhor B observado em campo: 5.597 ms, sem confirmação de resposta correta.

## Hipóteses não habilitadas

Decisão do dono do projeto. Nenhuma foi implementada nesta linha.

| Hipótese | Ganho potencial | Por que não foi habilitada | Prova necessária |
|---|---|---|---|
| Modelo, esforço de raciocínio ou roteamento para pedidos simples | Maior alavanca: chat até o primeiro segmento, 4,6 s em média (mínimo 1,5 s) | Muda modelo e roteamento | Bateria de correção com os casos reservados |
| Primeiro bloco de áudio do `aegis-tts` | Piso de 1,43 s por resposta | Outro repositório | Perfil do serviço |
| Handover de reprodução do Android em paralelo com a espera da síntese | 0,25 a 0,97 s por resposta | Antecipa o modo de áudio e muda a janela de interrupção | Aparelho; marcos `playback_*` |
| Fechamento do Linux alinhado ao do Android | Cerca de 0,6 s | Política de fim de fala | Teste de pausas e correções |
| Leitura de captura do Android em blocos de 20 ms na fase de comando | 0 a 200 ms (média perto de 100 ms) | Reduz a tolerância efetiva a pausas de 0,8 a 1,0 s | Teste de pausas |
| Claim sem conexão fria (transporte persistente do nó, keep-alive ou cache de DNS) | Cerca de 178 ms médios por ativação no Android; cauda de DNS de até 1 s | Muda transporte, tráfego ou contrato fixado do pool | Aparelho |
| Pré-abrir a saída do bipe no Linux durante o claim | Cerca de 52 ms em A (bancada) | O perdedor poderia estalar em algum hardware | Notebook, com microfone |
| STT incremental no Linux | Cerca de 1,4 s (lote de 1,7 s contra 0,26 s residual no Android) | Muda o áudio enviado, a autorização e o custo | Avaliação de custo e de transcrição |

## Como reproduzir

Execute a partir da raiz do repositório. Os comandos são os já existentes no
projeto. Nenhum deles faz chamadas a serviços reais.

- **Contratos Node (cliente):** `npm test --prefix apps/aegis-node`
- **Release Node:** `npm run test:release --prefix apps/aegis-node`
- **Rust portável:** `npm run test:rust --prefix apps/aegis-node`
- **Rust desktop:** `npm run test:rust:desktop --prefix apps/aegis-node`
- **Android (JVM), testes de voz:** dentro de `apps/aegis-node/src-tauri/gen/android`,
  com as duas variáveis de ambiente do verificador apontando para as pastas de
  fixtures e de grafos:

  ```
  export AEGIS_WAKE_VERIFIER_FIXTURES=<pasta-das-fixtures>
  export AEGIS_WAKE_VERIFIER_MODELS=<pasta-dos-grafos>
  ./gradlew :app:testUniversalDebugUnitTest --tests 'com.aegis.node.NodeHandsFree*Test' --console=plain --max-workers=2
  ```

  - **Execução com grafos fixados** (obrigatória para as provas de equivalência
    `capturedPrefixCompletesToTheSameBitsAsFullScoreForEveryFixture` e
    `replayRefusesChangedPrefixOtherWindowShapesAndClosedReplays`). Com os grafos de
    pacote, essas provas são puladas com uma mensagem que cita
    `AEGIS_WAKE_VERIFIER_MODELS`. Rode antes `:app:cleanTestUniversalDebugUnitTest`,
    com a mesma variável apontando para a pasta de grafos fixados.
  - **Despejo de scores** (prova diferencial): defina
    `AEGIS_WAKE_VERIFIER_SCORE_DUMP=<arquivo>`. Sem a variável, o teste é pulado.
- **Backend:** `dotnet test backend/Aegis.sln`
- **Ferramentas Python** (comparador, analisador e bancada):
  `python3 -I -m unittest discover -s scripts/hands-free -p '*_test.py'`
- **Comparador de exportações:**
  `python3 -I scripts/hands-free/compare-wake-exports.py --before <antes.json> --after <depois.json> [--json]`
- **Analisador acústico:**
  `python3 -I scripts/hands-free/acoustic-latency.py --recording <REC.wav> --manifest <TRIALS.json> [--json]`
- **Bancada de abertura de saída PipeWire (autoteste, sem PipeWire):**
  `python3 -I scripts/hands-free/bench-pipewire-output-open.py --self-test`

Os testes Python não rodam no workflow de CI deste repositório (busca nos arquivos
`.github/workflows`). Eles precisam ser executados à mão.

## Como reverter

Reverta cada commit com `git revert`, do mais novo para o mais antigo, respeitando as
dependências abaixo. Os grupos são:

- **Ferramentas:** `354111d`, `d1a8298`, `dae18d5`, `c749872`, `919ee68`, `14d52fc`.
  Não alteram o aplicativo.
- **Backend:** `708e935`.
- **Telemetria do desktop:** `0bfd530`, `7d612c4`, `b3f91e7`, `42cb57c`.
- **Telemetria do Android:** `6379e3b`, `333d2e9`, `a07f57b`.
- **Otimizações:** `affb2c0`, `9f66eb0`, `8aa9615`, `22d2339`, `f461f40`, `b7c3860`.

Dependências identificadas pelo log e pelo brief:

- `affb2c0` (saída de resposta aberta) precisa de `b3f91e7` (observador de etapas do
  turno). Reverta `affb2c0` antes de `b3f91e7`.
- `0bfd530` (correção da exportação de turnos) precisa de `7d612c4` (exportação).
  Reverta `0bfd530` antes de `7d612c4`.
- `354111d` altera o comparador criado em `14d52fc` e corrigido em `919ee68`.
  Reverta `354111d` antes de `919ee68` e de `14d52fc`.
- `dae18d5` altera o analisador criado em `c749872`. Reverta `dae18d5` antes de `c749872`.
- `22d2339` altera os mesmos arquivos de `f461f40`. Reverta `22d2339` antes de `f461f40`.

Os demais pares não foram verificados arquivo a arquivo. A separação entre
telemetria e otimização é a do log; ela não foi testada com reverts parciais.

## Validação pendente

- Nenhuma medição acústica. Nenhuma execução em telefone ou notebook.
- Windows não foi compilado.
- Os limiares do analisador acústico vêm de áudio sintético e não foram validados em
  gravações reais. Calibre com um arquivo curto antes de cada sessão longa, conforme
  o [protocolo](hands-free-latency-protocol.md).
- Exportar a telemetria em lotes de até 24 ativações e antes de fechar o aplicativo
  desktop.
- Medir os marcos `playback_*` e `claim_*` no aparelho, para fechar os ganhos ainda
  em “a medir”.
- Confirmar, com resposta correta, pelo menos 30 ensaios válidos por revisão e por
  aparelho no cenário principal, antes de qualquer p50 de B.

## Falhas e observações preexistentes

- `privateRecordedWindowsMatchUpstreamFramesOnTheProductionOrtRuntime` falha sob os
  grafos fixados também no commit anterior a este trabalho (mesma asserção e mesma
  fixture).
- 8 testes desktop ignorados e 2 testes de bundle retreinado sem a variável de
  ambiente, como na base.
