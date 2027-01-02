# Latência do modo mãos-livres na v0.10.0

Este documento registra o que foi feito na linha de latência do modo mãos-livres,
em qual revisão, o que o campo mostra antes das alterações, o efeito estimado de
cada unidade e o que ainda não foi medido. Ele usa o vocabulário do
[protocolo de latência acústica](hands-free-latency-protocol.md): **A** é a
ativação, do fim de “Aegis” até o bipe; **B** é a resposta, do fim do pedido até
a fala que responde.

## O que foi feito e em qual revisão

- Revisão integrada: branch `perf/hands-free-latencia-20261215`, sobre a base
  `f378029` (branch `codex/v010-android-assistant-recovery`). Este documento
  descreve a branch até o commit `a0f8e52`, inclusive o
  [build de medição](#build-de-medição), que começa em `9d5bcee` e foi publicado
  a partir de `cbed65f`. Os números de campo deste documento vêm das exportações dos
  aplicativos instalados (versão `0.10.0-unstable.18`, exportadas em 15/12/2026,
  descritas no terceiro item desta lista). São os mesmos que o documento já tinha
  quando a branch estava em `d1c1383`; o build de medição não os altera.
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
  (02 a 15/12). A janela recente tem 5 ativações (11 a 15/12), dos mesmos agregados diários;
  só uma das cinco aparece entre os 24 registros detalhados. No Linux, há 18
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

### Recorte recente por etapa no Android

Fonte: os 24 registros recentes de ativação da exportação do Android, todos da
0.10.0-unstable.18. A mediana é o 12º de 24 valores em ordem crescente (posto mais
próximo).

- Desfechos: 22 rejeitados pela verificação local, 1 `coordinator_unavailable` e 1
  `activation_requested`.
- Verificação local (de `verification_preparation_started` a `verification_finished`),
  n=24: mínimo 113 ms, mediana 240 ms, máximo 558 ms. A média de 14 dias (157,8 ms)
  é só das ativações concedidas; as duas populações são diferentes e não se comparam.
- Espera pelas amostras do lookahead (de `primary_candidate_observed` a
  `verification_preparation_started`), n=24: de 0 a 158 ms, mediana 77 ms.
- Da origem estimada até observar o candidato (`primary_candidate_observed`), n=24: de
  24 a 202 ms, mediana 94 ms. É a espera pelo retorno da leitura de 200 ms.
- Fim da verificação contado da origem (`verification_finished`), n=24: mediana 422 ms.
- A única ativação concedida do recorte (uma observação, não é distribuição): a
  verificação terminou 408 ms depois da origem; o claim levou mais 216 ms; do fim do
  claim ao pedido do bipe foram 94 ms; do pedido ao primeiro avanço do player, 110 ms
  (99 ms até o retorno de `play()`).
- Em 15/12, entre 10h20 e 10h54 (America/Sao_Paulo), houve cinco candidatos e os cinco
  foram rejeitados pela verificação local; nenhum pedido de bipe. A telemetria não diz
  se eram chamadas de verdade: não guarda áudio.

Leitura a registrar: nesse recorte a verificação local é a maior etapa local, maior
que o claim da única ativação concedida.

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

## Antes e depois por aparelho

Nenhum “depois” foi medido em aparelho. A coluna de estimativa é um teto calculado
com a linha de base de campo e não é uma medição. Médias e medianas de etapas não
se somam com exatidão.

| Aparelho e intervalo | Antes (campo) | Depois medido | Estimativa de software do que sai | Evidência da estimativa |
|---|---|---|---|---|
| Android, A (decisão estimada até o pedido do bipe) | 56 ativações: média 842,2 ms, pior 1.871 ms. Janela 11–15/12, n=5: mediana 721 ms, média 790,0 ms, pior 994 ms; p95 sem amostra suficiente | Não medido | Até 288,0 ms na média de 56 (34%): 209,4 ms de leituras de identidade e até 78,6 ms de espera do lookahead. Na janela recente, até 160,8 ms (20% da média): 99,8 ms e 61 ms | Teste JVM de contagem de leituras; scores idênticos bit a bit; resíduo do `getKey` não medido |
| Linux, A (origem estimada até `cue_enqueued`) | 18 ativações concedidas: p50 341,5 ms, pior 1.840 ms; p95 não conclusivo | Não medido | 51,5 ms no p50 (15%) e até 425 ms no pior caso saem de antes do bipe | Marcos de campo da etapa concessão até `cue_enqueued` |
| Diferença de A entre aparelhos | 379,5 ms entre as medianas (721 e 341,5 ms), com origens e detectores diferentes; não é diferença acústica | Não medido | Não estimável com segurança; a espera do coordenador no Android (355,8 ms em média) continua | — |
| Android, B (último quadro ativo até áudio útil entregue) | n=12: média 11.290 ms, menor 5.597 ms, pior 16.503 ms; nenhuma tentativa com resposta correta confirmada | Não medido | Até 21 decifragens de identidade a menos antes do primeiro PCM útil; custo por leitura no turno não medido | Teste JVM de contagem |
| Linux, B | Não era exportado | Não medido | Nenhuma mudança habilitada. A abertura antecipada da saída foi implementada, medida em bancada (cerca de 51 a 53 ms) e retirada da branch; ver [Saída de resposta aberta no pedido de síntese](#saída-de-resposta-aberta-no-pedido-de-síntese) | Bancada com saída nula na máquina de desenvolvimento |

Depois da tabela, a cobertura de B para pedidos simples:

- Até 1,5 s, até 2 s e até 4 s: nenhuma tentativa válida com resposta correta
  registrada, antes ou depois. Das 12 estimativas de campo do Android, nenhuma ficou
  abaixo de 4 s (menor valor 5.597 ms, sem confirmação de resposta correta).
- A bateria de 30 tentativas por aparelho e por revisão não foi executada: não havia
  aparelho na bancada.

## Sobrecarga da telemetria

Medida em máquina de desenvolvimento, com números indicativos e sem aparelho. O
perfil de compilação de cada teste está indicado, e os valores do Rust são limites
superiores, porque o perfil de teste não é otimizado. A JVM de servidor não é um
telefone.

- Desktop (Rust, perfil de teste): uma marca de etapa no limite do registro custa
  92,7 ns (n=1.000.000). Um registro completo de turno, com cerca de 25 marcas, custa
  51,7 µs (n=20.000). A exportação com o anel cheio custa 825,8 µs (n=5.000). Uma marca
  de tentativa de ativação custa 33,8 ns (n=200.000).
- Android (JVM de servidor, classes de teste de depuração): uma marca de turno custa
  141,8 ns por ponto (mediana de 5 rodadas, com 200.016 chamadas por rodada). Montar
  um registro de 36 pontos com campos de detalhe custa de 5,6 a 8,9 µs por evento.
  Trinta e seis pontos é o limite dos builds estáveis; as prévias guardam até 64
  pontos por turno, e esse tamanho não foi medido.
  O caminho completo do registro de turno não foi medido: a gravação regrava o JSON
  inteiro do histórico a cada chamada, e esse tempo domina a medição. O custo por
  evento no aparelho não está coberto por estes números.
- Backend (C#, perfil Debug, provedores falsos, N=200 por condição após 20 de
  aquecimento, ordem alternada entre duas execuções): a diferença entre ligado e
  desligado foi de −0,97 ms e +0,75 ms no p50, com média de −0,11 ms. A variação entre
  execuções idênticas, de 1 a 2 ms, é maior que o efeito. Isso não prova que o custo
  é zero.
- Escuta passiva no Android: há uma operação nova por leitura de áudio, uma soma
  inteira em um contador de quadros (`framesRead`; cinco leituras por segundo),
  acrescentada pelas marcas de idade de captura (`d747efb`). Nada mais foi
  acrescentado por leitura: nenhuma alocação nem chamada ao sistema. Por candidato,
  na thread de captura: a consulta de horário da plataforma para a idade de captura
  (só quando a eleição está ligada); a criação da eleição e o início da conexão
  antecipada (o trabalho de rede roda no executor HTTP); e, nas prévias, a leitura
  do estado do aparelho (seu custo fica em `device.readMs`, ver a nota 10 da
  revisão). A verificação local roda fora da thread de captura.
- Escuta passiva no Linux: nenhuma linha nova roda a cada bloco de áudio enquanto o
  aplicativo só espera a palavra. O laço de espera não ganhou linha; a única linha
  nova do caminho de comando roda uma vez por início de fala.

## Trechos fora da telemetria

A telemetria de ativação começa no instante estimado de captura da amostra de decisão
do detector e termina no primeiro avanço do player do bipe. Três trechos do que a
pessoa ouve ficam fora: do fim acústico da palavra até a amostra de decisão; a idade
do áudio quando o aplicativo o lê; do `play()` até o som. O dono do projeto relata
cerca de 2 s de ouvido entre o fim de “Aegis” e o bipe no celular. A telemetria soma
842,2 ms até o pedido do bipe e, do bipe enfileirado ao primeiro avanço do player,
86,3 ms (n=36). Essa diferença não está localizada.

### Fim da palavra até a amostra de decisão (medido offline)

Ferramenta: `scripts/hands-free/wake-end-to-decision.py`. Método:

1. Quadros de 10 ms, sem sobreposição, com nível em dBFS.
2. O piso de ruído é o 10º percentil dos níveis da janela. Um quadro é ativo quando
   passa do piso pela margem (6, 9 ou 12 dB; 9 dB é a principal).
3. Lacunas inativas de até 3 quadros entre quadros ativos são preenchidas. Uma fala
   tem pelo menos 5 quadros ativos.
4. A palavra é a última fala que começa antes da amostra de decisão. O fim é a amostra
   seguinte ao último quadro ativo dessa fala.
5. Valor = (decisão − fim) / 16 ms. Valor negativo é válido. Percentis pelo posto mais
   próximo, sobre os valores individuais, sem descartar nenhum.

Limites, em palavras simples: o fim é uma estimativa de energia, não um limite
fonético. Uma consoante final fraca, abaixo da margem, faz o valor parecer maior. O
número não inclui a latência de captura do aparelho nem nada depois da amostra de
decisão. Janelas cujo fim não é observável são contadas, não medidas.

População: 164 janelas de verificação privadas; 97 rotuladas como palavra de ativação
correta. A amostra de decisão vem da chave `candidateSample` de cada janela.

| Margem sobre o piso de ruído | Fim observável (n) | p10 | p50 | p90 | Mínimo | Máximo | Fala até o fim da janela | Sem fala |
|---|---|---|---|---|---|---|---|---|
| 6 dB | 82 | 10 ms | 140 ms | 290 ms | −130 ms | 450 ms | 15 | 0 |
| 9 dB (principal) | 85 | 60 ms | 170 ms | 330 ms | −150 ms | 480 ms | 11 | 1 |
| 12 dB | 89 | 80 ms | 220 ms | 370 ms | −150 ms | 530 ms | 7 | 1 |

Leitura: com a margem principal, a amostra de decisão vem 170 ms (mediana) depois do
fim de energia da palavra; as outras margens põem essa mediana entre 140 e 220 ms.
Valor negativo é válido: o detector decidiu antes de a energia da palavra acabar.
Janelas em que a fala chega ao fim da janela são contadas, não medidas. O número está
na linha do tempo das amostras: não inclui a latência de captura do aparelho nem nada
depois da amostra de decisão. Não some este número às médias de campo como se fosse
uma medição: são populações diferentes.

### Idade do áudio na leitura e apresentação do bipe (marcos novos, opcionais)

- `capture.timestampAgeAtReadReturnMs` e `capture.framesAheadOfRead`, no registro de
  cada candidato do Android. Vêm de uma consulta ao relógio de captura da plataforma,
  uma vez por candidato. A idade do último quadro lido, no retorno da leitura, é
  `timestampAgeAtReadReturnMs + framesAheadOfRead / 16` (16 quadros por milissegundo).
  Esse valor desloca a origem da telemetria: a origem supõe que o último quadro lido
  acabou de ser capturado. Os dois números não são ajustados nem limitados; soma
  negativa é impossível e o comparador conta à parte.
- `cue_first_frame_presented_estimate`, em `offsetsMs`: estimativa da plataforma para
  a apresentação do primeiro quadro do bipe, a partir do último carimbo de tempo que
  o player forneceu. Não é medição de som.
- Os dois são opcionais: ficam ausentes quando a plataforma não fornece o carimbo
  (para um bipe de 40 ms o do player pode nunca ficar disponível). Nunca viram zero.
- Custo na escuta passiva: uma soma inteira por leitura (cinco por segundo). Há
  duas consultas à plataforma: uma por candidato, no candidato, para a idade de
  captura; e uma durante o bipe, para a estimativa de apresentação do primeiro
  quadro.
- Não validados em aparelho: se o telefone devolve carimbos válidos e o custo das
  duas consultas no aparelho não foram medidos.
- O comparador (`scripts/hands-free/compare-wake-exports.py`) mostra a idade de
  captura por grupo quando o campo existe; sem o campo, a saída é idêntica à anterior
  (conferido byte a byte nas duas exportações reais).

## Alterações por unidade

A tabela traz, para cada unidade, a dependência que bloqueava o passo seguinte, como
ela foi preservada, quanto sai do total e a evidência. A última coluna é o commit.

| Unidade | Plataforma | Dependência / preservação | Ganho | Tipo de evidência | Commit |
|---|---|---|---|---|---|
| Memo do cofre | Android | Cada leitura de identidade decifrava o mesmo registro no AndroidKeyStore. O texto decifrado fica só em memória, chaveado pelo ciphertext exato; a chave do keystore continua sendo consultada a cada leitura; ciphertext ausente ou diferente descarta o memo. | A: até 209,4 ms por ativação (média de 56) e até 99,8 ms na janela recente. B: 21 leituras antes do primeiro PCM útil num turno de um segmento (22 no turno); cada leitura custou 23 a 84 ms no caminho de ativação. | Teste JVM de contagem; custo por leitura vem do campo (ativação). Resíduo do `getKey` não medido. | `b7c3860` |
| Prefixo do verificador | Android | A verificação ONNX esperava parada os 160 ms do lookahead. Os quadros que só dependem de PCM já capturado são pontuados enquanto as 2.560 amostras finais chegam. Janela, limiares, PCM e os 160 ms não mudam. Só vale para os grafos fixados; outro grafo usa o caminho original sem cópia nem tarefa. | A: até a espera residual por amostras (61 ms na janela recente; 78,6 ms na média de 56). Na máquina de desenvolvimento, trabalho após o lookahead 51,7 → 4,7 ms (mediana, 164 fixtures). | Scores idênticos bit a bit antes e depois em 164 fixtures (pacote e grafos fixados); 984 pares prefixo×completo iguais. | `f461f40`, `22d2339` |
| Credencial de voz numa leitura | Linux | Cada verificação lia o keyring duas vezes. Um único snapshot dá a mesma resposta (8 casos de equivalência). | 2 → 1 leitura por verificação. Em ms: a medir com os novos marcos do claim. | Testes de equivalência. | `8aa9615` |
| Bipe antes da faxina pós-concessão | Linux | O bipe esperava liberar o detector, publicar o estado e emitir o evento de conversa. Agora o PCM do bipe é submetido primeiro; a captura continua aberta o tempo todo. Se o bipe falha antes de submeter o PCM e a sessão não foi cancelada, os mesmos efeitos rodam antes do erro, como na base. | A: 51,5 ms (p50) e até 425 ms (pior caso) saem de antes do bipe, pelos dados de campo. | Teste de contrato de ordem; campo (n=18). | `9f66eb0`, `5fbcbf7` |
| Saída de resposta aberta no pedido de síntese | Linux | Implementada, medida em bancada e retirada. O `pw-play` só era criado no primeiro PCM; a abertura antecipada, no pedido de síntese, foi retirada porque, com o PCM escrito em tempo real, houve trechos de silêncio em todos os ensaios. A qualidade vem antes da latência nesta linha. | Não habilitado. Na bancada, cerca de 51 ms até o primeiro áudio. | Bancada com saída de áudio nula (null sink) na máquina de desenvolvimento; não medido em notebook. | `affb2c0`, `8dffe54`, reversão `fdbfe13` |
| Marcos do claim | Linux | Só telemetria: identidade, envio, cabeçalhos, corpo e revalidação. | — | Testes. | `42cb57c` |
| Marcos por etapa do turno e exportação de turnos | Linux (código compartilhado com Windows) | `run_controlled_turn` mantém a assinatura; observador opcional. Anel de 24 turnos, sem texto nem áudio; capturas vazias viram contador. | — | Testes; o comparador lê a exportação. | `b3f91e7`, `7d612c4`, `0bfd530` |
| Marcos de bipe e handover, rota de STT, reuso de conexão, tipo de turno | Android | Só telemetria, com tokens de lista fechada. | — | Testes. | `a07f57b`, `333d2e9`, `6379e3b` |
| Marcos de idade de captura e de apresentação estimada do bipe | Android | Só telemetria: idade do último quadro lido e estimativa de apresentação do primeiro quadro do bipe, com campos opcionais que nunca viram zero. A correção `d1c1383` tira a estimativa do último carimbo da plataforma. | — | 3 testes JVM e 5 testes Python novos (comparador); não validado em aparelho. | `d747efb`, `d1c1383` |
| Cabeçalho `X-Aegis-Stt-Route` | Backend | Aditivo (`primary` ou `fallback`); corpo da resposta idêntico. | — | Testes. | `708e935` |
| Diagnóstico por candidato (prévia) | Android | Só em prévia; as estáveis não ganham chaves novas, exceto `marksDropped` e `claimTransport` (ver nota 7). Os detalhes de turno passam a sair nas prévias. | — (telemetria) | Teste JVM; não validado em aparelho. | `9d5bcee` |
| Comentário da saída do bipe | Android | Só comentário. | — | — | `c54f127` |
| Conexão antecipada do claim | Android | Nada é escrito antes da verificação; requisição igual à direta; candidato recusado não envia nada; sem conexão extra se há conexão ociosa. Aprovada pelo dono em 15/12/2026 (cerca de 24 candidatos por dia). | Estimativa da tabela de hipóteses: de 145 a 178 ms médios por ativação; no teste, mediana de 155 ms contra 3 ms, em mecanismo. | Testes JVM; mutações `m1` e `m2`; não medido em aparelho. | `971c607`, `cbed65f` |
| Etapas do turno no servidor | Backend | Só com `X-Aegis-Latency-Detail: 1`; sem o cabeçalho, o fluxo não muda. | — | Testes do backend. | `0a1018c` |
| Etapas do servidor no registro do turno | Android | Prévia envia o cabeçalho; a lista é validada tudo ou nada. | — | Testes JVM. | `26c8696` |
| Checkpoint de métricas adiado | Android | Todas as versões; grava no fim do turno, na troca seguinte de estado ou no tique de 60 s. Efeito estimado: perda dos registros não gravados se o processo for encerrado no meio do turno. | No teste, mediana de 1959,8 µs por gravação no histórico de prévia, contra 14,1 µs adiada; mecanismo, não aparelho. | Teste de tempo; uma execução em máquina compartilhada. | `0b49903` |
| Retenção de turnos em sessão longa | Android | Só em prévia; estados saem antes dos turnos, até 128 de 256 eventos. | — | Testes JVM. | `3f9fef0` |
| Limpeza da fala na voz (commit do dono) | Backend | Voz com limpeza; anexos mantêm o modo literal; muda o texto recebido pelo assistente e pode mudar o tempo de transcrição. | Não avaliado. | Testes do backend; qualidade não avaliada. | `58f50e0` |
| Comparador de exportações (claim, junção, etapas, marcas, aparelho) | Ferramenta | Seções só aparecem quando há as chaves; saída para exportações antigas idêntica. | — | 84 testes Python; 12 arquivos de referência. | `daf8308`, `a0f8e52` |

Ferramentas, que não alteram o aplicativo: o comparador
`scripts/hands-free/compare-wake-exports.py` (`14d52fc`, `919ee68`, `354111d`,
`2e5132d`, `d0b6ca4`); o analisador `scripts/hands-free/acoustic-latency.py` (`c749872`,
`dae18d5`); a bancada `scripts/hands-free/bench-pipewire-output-open.py` (`d1a8298`,
`6808dd3`); a medição offline do fim da palavra `scripts/hands-free/wake-end-to-decision.py`
(`fcf5511`, 9 testes, sem código de produto); e o [protocolo](hands-free-latency-protocol.md).

O commit `22d2339` altera os mesmos arquivos do verificador que `f461f40`, e a linha
“Prefixo do verificador” cobre os dois. As medições não separam o efeito de cada um.

## Telemetria nova (glossário)

- **Android, ativação:** `cue_track_built` e `cue_pcm_written`. Campos novos, opcionais:
  `capture.timestampAgeAtReadReturnMs` e `capture.framesAheadOfRead` (no registro de
  cada candidato), e `cue_first_frame_presented_estimate` em `offsetsMs`. Detalhes em
  [Trechos fora da telemetria](#trechos-fora-da-telemetria).
- **Android, turno:** `playback_prepare_started`, `playback_processing_retired`,
  `playback_mode_ready`, `playback_route_ready` e `playback_device_ready`. As durações
  são `playback_handover`, `playback_processing_retire` (inclui a aquisição do foco
  da sessão), `playback_mode_switch`, `playback_route_open`, `playback_device_open` e
  `playback_ready_to_play`. Também `sttRoute` (`realtime`, `batch_direct`,
  `batch_recovery`, `prepared_interruption`, `interrupted`), `sttRouteReason`,
  `sttProviderRoute`, `<stt|chat|tts>ConnectionReused`, `<stt|chat|tts>Protocol` e
  `turnKind` (`after_cue`, `continuation`, `assistant_activation`, `barge_in`). Teto
  de 36 pontos por turno (64 nas prévias, `9d5bcee`).
- **Linux, claim:** `claim_identity_lock_acquired`, `claim_identity_checked`,
  `claim_request_started`, `claim_headers_received`, `claim_body_read`,
  `claim_identity_recheck_lock_acquired` e `claim_identity_rechecked`. Pós-concessão:
  `detector_released`, `capture_state_published` e `conversation_event_emitted`.
- **Linux, turno:** `turnActivations` (últimos 24 turnos) com `outcome`, `kind`,
  `sttRoute`, `sttProviderRoute`, `queuedBlocksAtCue`, `blocksBeforeSpeechEstimate`,
  `endpointSilenceFrames`, `capturedBlocks`, `firstUsefulPcmFrame` e `durationsMs`
  (lista no código, `TURN_SPANS`). Capturas vazias ficam em `turnCounters`.
- **Pedido colado à ativação:** no Linux, compare `blocksBeforeSpeechEstimate` com
  `queuedBlocksAtCue`. No Android, nenhum campo marca fala colada; `speech_floor`
  indica fundo alto e estável antes da palavra de ativação.

Build de medição (cada linha é uma chave ou marca; a unidade está no fim):

- **Candidato, prévia:** `wakeId`, identificador aleatório do candidato; liga o turno à ativação. `9d5bcee`.
- **Candidato, prévia:** `scores.primary`, `scores.verifier` (quando houve) e `scores.verifierThreshold` (limiar em uso). `9d5bcee`.
- **Candidato, prévia:** `verificationCpuMs` e `verificationPrefixCpuMs`, CPU da thread da verificação final e do prefixo; ausentes se a leitura falha ou é negativa. `9d5bcee`.
- **Candidato, prévia:** `device`, com `interactive`, `locked`, `charging`, `powerSave`, `deviceIdle`, `network` (`wifi`, `cellular`, `ethernet`, `bluetooth`, `other`, `none`), `vpn`, `metered` e `readMs` (custo da leitura, na thread de captura). `9d5bcee`.
- **Candidato, prévia:** `cueRoute`, saída do bipe (`speaker`, `earpiece`, `wired`, `bluetooth`, `usb`, `hearing_aid`, `other`, `unknown`), lida depois que o bipe começa a tocar. `9d5bcee`.
- **Candidato, todas as versões:** `coordinator.claimTransport` (`direct`, `preconnected_ready`, `preconnected_waited`, `preconnect_failed`), também em claims não concedidos. A chave nasce em `971c607`; `cbed65f` só corrige a posse da eleição antecipada e acrescenta testes. Se `claim()` retorna antes de tentar qualquer requisição (sem sessão ou candidato velho demais), a chave não é gravada e fica ausente do registro.
- **Marcas de candidato, todas as versões (em `offsetsMs`):** `claim_preconnect_started` e `claim_preconnect_connected`, início da conexão antecipada e conexão pronta, em ms desde a decisão. `971c607`.
- **Configuração, prévia:** `previewDiagnostics`, `wakeRecordLimit`, `eventLimit` e `turnMarkLimit`. `9d5bcee`.
- **Configuração, todas as prévias:** `turnLatencyDetails` passa a ser verdadeiro (antes, só em depuração). `9d5bcee`.
- **Turno de ativação, prévia:** `wakeId` e `wakeDecisionToEndpointMs` (fim do turno menos a decisão, no mesmo relógio); nunca em continuação. `9d5bcee`.
- **Turno, todas as versões:** `marksDropped`, número de marcas recusadas pelo limite (36, ou 64 na prévia); ausente sem recusa. `9d5bcee`.
- **Turno, prévia:** `serverStages`, lista de `stage`, `endMs`, `totalMs`, `n` e `count` (opcional), validada e copiada do evento `done`. `26c8696`, `0a1018c`.
- **Turno, prévia:** `detailProfiling`, `milestonesFromEndpointMs` e `speechRequestIds` passam a sair nas prévias. `9d5bcee`.
- **Backend:** cabeçalho `X-Aegis-Latency-Detail: 1` na requisição do fluxo de chat; evento `done` com `latency.stages`. Enviado só pela prévia. `0a1018c`, `26c8696`.
- **Registro de estado:** sem chave nova; “processing” e “speaking” deixam de gravar o histórico na troca. `0b49903`.
- **Anel de eventos, prévia:** sem chave nova; estados saem antes dos turnos. `3f9fef0`.

## O que o backend consome

Medido com provedores falsos, em processo (não com provedores reais):

- Tempo próprio: chat até o primeiro segmento final enviado p50 3,0 a 3,5 ms (p95
  5,0 a 7,1 ms); síntese até o primeiro byte p50 0,42 a 0,47 ms; transcrição de 5 s
  p50 0,31 a 0,52 ms. N=200 após 20 de aquecimento. O valor não cresce com o atraso
  do provedor (0, 40 e 200 ms).
- Banco: 8 a 9 leituras e 2 escritas em série até o primeiro segmento; 1 leitura no
  pedido de síntese. Cada ida ao PostgreSQL custa cerca de 0,26 a 0,37 ms (pgbench contra um
  PostgreSQL local em contêiner, no mesmo host; não é o banco de produção). Com uma
  ida por gravação, um turno depois do primeiro faz de 10 a 11 idas (8 a 9
  leituras e 2 gravações): 2,6 a 4,1 ms. Supondo três idas por gravação (BEGIN, lote
  e COMMIT; é uma suposição, não foi medido), são 14 a 15 idas: 3,6 a 5,6 ms. O piso
  é, portanto, de 2,6 a 5,6 ms por turno, conforme a suposição. Leituras independentes
  sobrepostas renderiam no máximo 1,0 a 2,2 ms e exigiriam outro DbContext; o ganho
  não compensa.
- Cópias e serialização: bem abaixo de 1 ms por turno.
- Payload do modelo (fixture sintética): 18,6 KB; prefixo comum entre turnos
  consecutivos 76,6%. A primeira diferença é o item de contexto com data e hora. O
  cache de prompt do provedor já é pedido (modo implícito e ponto de corte explícito
  no primeiro item). No mesmo turno e com o mesmo relógio, os bytes são idênticos.
- Pedido simples e pedido com ferramenta montam o mesmo contexto, as mesmas
  instruções e o mesmo esquema de ferramentas antes do provedor. Não há roteador.
- Proxy: `POST /api/voice/speech/segments` e o fluxo de chat já enviam
  `X-Accel-Buffering: no`, e já enviavam na base `f378029`; `POST /api/voice/speech`
  não envia. No banco de ensaio (nginx 1.27 padrão em contêiner local, cadências
  sintéticas; não é o proxy de produção, cuja configuração é desconhecida), o buffer
  não atrasa o primeiro byte nem os 7.680 bytes do limiar de partida do Android
  (diferença de até 0,05 ms). Por isso o cabeçalho não foi acrescentado a esse
  endpoint. O mesmo ensaio mostra algo que este documento omitia: até 16.384 bytes,
  com blocos de 4.800 bytes, o caminho com buffer entregou um intervalo de bloco
  depois (100,0 ms a 1x, 49,9 ms a 2x, 25,0 ms a 4x), e nenhuma diferença com blocos
  de 960 bytes. Isso é depois do limiar de partida, então não muda o tempo até o
  primeiro som; o efeito sobre falhas no meio da fala não foi investigado.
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

Decisão do dono do projeto. Nenhuma está habilitada na branch, exceto duas: a conexão
antecipada no candidato primário, autorizada em 15/12/2026 e incluída no
[build de medição](#build-de-medição); e o adiamento do checkpoint de métricas,
implementado em `0b49903` (todas as versões).

| Hipótese | Ganho potencial | Custo | Risco | Prova necessária |
|---|---|---|---|---|
| Modelo, esforço de raciocínio ou roteamento para pedidos simples | Maior alavanca: chat até o primeiro segmento leva 4,6 s em média (mínimo 1,5 s) | Preço por turno muda com o modelo; um classificador remoto seria uma chamada a mais, vedada pelos contratos | Resposta errada ou sem ferramenta quando um pedido complexo é tratado como simples | Bateria de correção com os casos reservados, por rota |
| Primeiro bloco de áudio do `aegis-tts` | Piso de 1,43 s por resposta | Trabalho em outro repositório e serviço | Qualidade e prosódia da voz | Perfil do serviço: tempo até o primeiro bloco por tamanho de texto |
| Handover de reprodução do Android em paralelo com a espera da síntese | 0,25 a 0,97 s por resposta | Só código | Antecipa o modo de áudio e muda a janela de interrupção; possível artefato audível | Aparelho; marcos `playback_*`; testes de interrupção |
| Fechamento do Linux alinhado ao do Android | Cerca de 0,6 s por turno | Nenhum (constante) | Cortar pausas e correções no meio | Bateria de pausas e correções no notebook |
| Leitura de captura do Android em blocos de 20 ms na fase de comando | 0 a 200 ms (média perto de 100 ms) | Mais despertares de CPU durante o comando; nada em repouso | A tolerância efetiva a pausas, hoje entre 0,8 e 1,0 s, cairia para 0,8 s | Bateria de pausas |
| Enviar `X-Accel-Buffering: no` também em `POST /api/voice/speech` | Remove a retenção de até um intervalo de bloco depois dos primeiros 16 KB atrás de um proxy com buffer padrão; nada no primeiro som | Uma linha no backend | Toca o fluxo de voz do backend, onde há outro trabalho em andamento; o proxy real pode já desligar o buffer | O mesmo ensaio contra a configuração do proxy real e a gravação de uma resposta longa |
| Memo de DNS do claim no processo, com invalidação em falha e em troca de rede | Até 98 ms médios por ativação no Android (61% de conexões novas × 161,2 ms) e a cauda de DNS de até 1 s | Só código; nenhum tráfego novo | Endereço velho depois de troca de rede custa uma ativação muda, porque o claim não tenta de novo. Se o tempo contado como DNS for o túnel privado acordando, o custo só muda de lugar | Aparelho: 30 ativações frias por variante, com perda e troca de rede |
| Conexão antecipada no candidato primário, com o claim só depois da verificação | De cerca de 145 a 178 ms médios por ativação no Android (a conexão se abre durante os 236 ms médios de lookahead e verificação) | Uma conexão por candidato, sem requisição e sem credencial (342 candidatos em 14 dias, perto de 24 por dia); nada em repouso. Antes vedada pelo contrato “sem conexão preventiva por candidato”; autorizada em 15/12/2026 e no build de medição | Tráfego gerado por candidato que a verificação rejeita (265 de 342); conexão ociosa até expirar | Decisão do dono; aparelho: 30 ativações frias por variante |
| Keep-alive do claim enquanto a escuta está ligada | Até 178 ms médios por ativação e a cauda de DNS | Cerca de uma requisição por minuto em repouso (perto de 1.440 por dia), vedada pelos contratos atuais e por teste fixado | Bateria; rádio acordado em rede móvel | Decisão do dono; aparelho com medição de bateria |
| Abrir a saída da resposta no Linux já no pedido de síntese (implementada, medida e retirada da branch) | Cerca de 51 a 53 ms até o primeiro áudio (bancada) | Nenhum | O ganho é a folga de partida que a abertura a frio dá de graça: com a saída pré-aberta e PCM escrito em blocos de 20 ms em tempo real, houve falhas de áudio em 30 de 30 ensaios (444 e 409 trechos de pelo menos 1 ms de silêncio), contra 0 de 30 com a abertura a frio. O cliente escreve cada bloco quando ele chega, sem buffer próprio | Notebook com a síntese real: medir falhas de áudio no início da fala (bancada com a saída padrão e microfone); avaliar uma folga de partida explícita |
| Pré-abrir a saída do bipe no Linux durante o claim | Cerca de 52 ms em A (bancada) | Um processo de saída por candidato que chega ao claim | Efeito antes da concessão; o perdedor poderia estalar em algum hardware. Na bancada, com a saída pré-aberta, 4,9 ms dos 30 ms do bipe não chegaram à saída em 30 de 30 ensaios | Notebook, com microfone |
| STT incremental no Linux | Cerca de 1,4 s (estimado com números do Android; o lote do Linux não era exportado) | Sessão de transcrição em tempo real por turno | Muda o áudio enviado, a autorização e a transcrição | Avaliação de custo e de transcrição |
| Claim do Linux pelo WebSocket do nó que já existe | Não medido; o claim concedido do Linux passa 134 ms em média fora da eleição no servidor | Muda o protocolo do claim no backend e nos clientes desktop | Idempotência e recibos do claim num transporte novo | Testes de eleição; notebook |
| Montar o `AudioTrack` do bipe e gravar o PCM durante o claim, com `play()` só depois da concessão | Parte dos 76,0 ms médios entre enfileirar o bipe e o retorno de `play()`; a divisão só existe a partir dos marcos `cue_track_built` e `cue_pcm_written` | Um player parado por candidato que chega ao claim, por no máximo 2 s | Recurso de áudio antes da concessão; o perdedor precisa liberar sem som; rota e foco não podem mudar | Aparelho: os dois marcos; teste de perdedor silencioso, cancelamento e sessão antiga |
| Prioridade da thread da verificação local e duas threads no ONNX | Não medido. A verificação leva 240 ms de mediana nos 24 candidatos recentes e roda com uma thread e prioridade padrão | Rajada de CPU maior por candidato (perto de 24 por dia) | Duas threads só valem com scores idênticos bit a bit no runtime do aparelho; prioridade alta pode disputar CPU com a captura | Aparelho: scores bit a bit nas fixtures e tempo de verificação antes e depois |
| Leitura passiva do Android menor que 200 ms | Até cerca de 100 ms médios: o candidato só é observado quando a leitura de 200 ms retorna (de 24 a 202 ms nos 24 candidatos recentes) | Mais despertares de CPU em repouso; a leitura de 200 ms foi escolhida por bateria e é fixada por teste | Bateria em repouso | Decisão do dono; medição de bateria em repouso |
| Tirar do caminho da resposta o checkpoint de métricas do Android | Não medido no aparelho. Implementado em `0b49903`. A única medição é o teste JVM cuja linha `CHECKPOINT_TIMING` está citada na seção [Build de medição](#build-de-medição) (uma execução); o custo no telefone não foi medido. O checkpoint serializa o histórico inteiro de métricas no mesmo passo em que o estado muda para “processando” (antes de preparar o backend do turno) e para “falando” (no primeiro áudio). A gravação em disco já é assíncrona e o caminho do bipe já adia esse trabalho | Só código | Ordem dos eventos de telemetria e disputa pela trava das métricas | Perfil no aparelho: tempo de serialização por turno; equivalência do JSON persistido |

Duas opções ficam registradas como descartadas, fora da tabela: tocar o bipe antes da
resposta do servidor (o perdedor ficaria audível; contraria
`docs/v0.8.0/windows-hands-free.md`) e uma licença de “único ouvinte” (o servidor não
tem registro de quem está ouvindo e o Android não mantém canal persistente em repouso;
exigiria renovação periódica, e com esse mesmo tráfego o claim já ficaria com conexão
quente).

O ganho de cerca de 1,4 s do STT incremental é estimado com números do Android: lote de
1.708 ms em média, contra 260 ms residuais em tempo real. O tempo de lote do Linux não
era exportado.

## Saída de resposta aberta no pedido de síntese

A abertura antecipada da saída de resposta (commits `affb2c0` e `8dffe54`) foi retirada
da branch pelo commit de reversão `fdbfe13`. O caminho original voltou: o `pw-play` é
criado no primeiro PCM. Reverter esse commit de reversão reaplica a mudança.

Evidência da terceira execução da bancada (30 ensaios por variante, 0 falhas de
execução, saída nula, máquina de desenvolvimento):

| Variante | Latência p50 / p95 (ms) | Áudio captado menos áudio escrito (amostras a 24 kHz) | Ensaios com silêncio no meio do áudio | Trechos de silêncio ≥ 1 ms |
|---|---|---|---|---|
| Resposta, abertura a frio | 61,5 / 65,6 | +3 em todos | 0 de 30 | 0 |
| Resposta, saída pré-aberta 1 s | 8,6 / 10,5 | +11 (mediana), até +139 | 30 de 30 | 444 |
| Resposta, saída pré-aberta 2 s | 8,8 / 9,8 | +11 (mediana), até +139 | 30 de 30 | 409 |
| Bipe, abertura a frio | 60,2 / 63,3 | +3 em todos | 0 de 30 | 0 |
| Bipe, saída pré-aberta 0,3 s | 8,6 / 10,4 | −117 em todos (4,9 ms dos 30 ms) | 0 de 30 | 0 |

Leitura:

- A resposta de teste é escrita em blocos de 20 ms no ritmo de tempo real. Com a saída
  aberta a frio, os cerca de 60 ms de partida do `pw-play` acumulam folga e não há
  falha. Com a saída pré-aberta essa folga não existe e houve trechos de silêncio em
  todos os ensaios. O ganho de latência medido (51 a 53 ms) é essa folga.
- O cliente escreve cada bloco de PCM quando ele chega, sem buffer próprio. O ritmo de
  chegada da síntese real não pôde ser medido aqui. Se a síntese entrega mais rápido
  que o tempo real, a falha pode não ocorrer; isso não foi verificado.
- Como qualidade vem antes de latência nesta linha, o caminho original foi mantido.
  A mudança fica como hipótese (tabela de hipóteses), a validar no notebook.
- O bipe com saída pré-aberta não foi implementado no aplicativo; a linha do bipe na
  tabela só informa a hipótese correspondente.
- A medição é em saída nula; não é medição acústica.

## Build de medição

O build de medição acrescenta telemetria para explicar onde está o tempo entre
o fim da palavra e o bipe, e para comparar caminhos de conexão. Ele também muda
dois comportamentos que valem em todas as versões: a conexão antecipada ao
servidor e a gravação adiada do checkpoint de métricas. Nenhum número deste
build foi medido em aparelho.

**Publicação.** O build foi publicado como `0.10.0-unstable.19`, a partir do
commit `cbed65f`. Verificado neste documento: as tags
`node-v0.10.0-unstable.19` e `node-fedora-v0.10.0-unstable.19` apontam para
`cbed65f`, e os feeds `latest.json` e `fedora-rpm.json` do branch
`aegis-distribution` apontam para essa versão e para o mesmo commit. Segundo o
registro da publicação (não verificado aqui): o contêiner da API do servidor
privado foi substituído pelo build de `cbed65f`, sem migração, com os health
checks aprovados; o gateway manteve `44fa3e1`; a API passou a conter também
`f378029`, commit do branch de desenvolvimento que ainda não tinha sido
publicado. O build nativo foi pedido pela própria publicação, e a execução do
workflow (`49696703557`) terminou com sucesso às 23h04 de 15/12 (horário de
Brasília; 02h04 UTC de 16/12), com plan, Android arm64, Windows x86_64, Fedora,
verificação de pacote em Fedora 42 e 44, e assinatura concluídos. O número da
execução vem do registro da publicação, não de um log do repositório. Foi a primeira compilação do código Windows
desta branch. Uma unstable publicada de outro branch não contém estas
mudanças, a menos que este branch seja integrado antes.

**O que cada unidade muda.** Em versões estáveis (`X.Y.Z`) e em prévias
(depuração ou `X.Y.Z-unstable.N`). Os nomes das chaves estão no
[glossário](#telemetria-nova-glossário).

- `9d5bcee` (diagnóstico por candidato, só em prévia). Nas estáveis, nenhuma
  chave nova no registro do candidato e os limites anteriores. Nas prévias, cada
  candidato registra um `wakeId`, os escores (primeiro teste, verificador e
  limiar em uso), a CPU da verificação e do prefixo, o estado do aparelho com o
  custo da leitura, e a saída do bipe. Os limites de prévia são 64 registros de
  candidato, 256 eventos e 64 marcas por turno. Esta unidade também faz a prévia
  gravar os detalhes de turno (`detailProfiling`, `milestonesFromEndpointMs` e
  `speechRequestIds`), que antes saíam só em depuração. O coordenador aceitou esse efeito de propósito,
  porque o dono pediu que o build de medição registre o máximo possível. As três
  chaves já existiam nos builds de depuração; mudou só a condição. Elas guardam um
  flag (`detailProfiling`), tempos em ms relativos ao fim da fala
  (`milestonesFromEndpointMs`) e identificadores opacos de requisição
  (`speechRequestIds`), sem texto nem áudio. Ver a função `report` em
  `NodeHandsFreeMetrics.kt`.
- `c54f127`: só comentário. Nenhuma mudança de comportamento.
- `971c607` e `cbed65f` (conexão antecipada, todas as versões). Em palavras
  simples: quando aparece um candidato à palavra, o aplicativo abre a conexão
  com o servidor enquanto verifica o candidato no aparelho. Nada da requisição
  é escrito antes de a verificação passar. Quando passa, a requisição enviada é
  igual à direta: mesmo método, caminho, corpo e lista completa de cabeçalhos,
  em HTTP/1.1 e em HTTP/2 sem TLS. Um candidato recusado, substituído,
  cancelado ou vencido não envia nada. Se o pool já tem uma conexão ociosa, não
  há conexão antecipada. Cada claim faz uma única requisição, e o prazo do
  candidato limita todas as esperas. O dono aprovou a conexão por candidato em
  15/12/2026, depois de ser informado de que isso significa cerca de 24
  candidatos por dia nos últimos 14 dias (342 candidatos e 56 ativações): só
  conexão, sem requisição e sem credencial. Isso substitui a vedação “sem
  conexão preventiva por candidato” do contrato anterior. `cbed65f` corrige um
  defeito de posse achado na revisão e acrescenta três testes de prazo.
- `0a1018c` (backend, todas as versões). O fluxo de `POST
  /api/chat/messages/stream` devolve as etapas de tempo do turno no evento
  final `done`, no campo `latency`, só quando a requisição traz
  `X-Aegis-Latency-Detail: 1`. Sem o cabeçalho, o campo é nulo e não é
  serializado, então o fluxo não muda.
- `26c8696` (prévia). A prévia envia o cabeçalho e guarda a lista de etapas do
  servidor como `serverStages` no registro do turno. A lista é tudo ou nada:
  até 64 etapas, nomes em minúsculas, números inteiros dentro de faixas fixas e
  sem nome repetido. Uma lista inválida vira ausente e nunca falha o turno.
- `58f50e0` (commit do dono do repositório, original `cb8c245` do branch
  `feat/ai-providers`, trazido a pedido dele; o trecho de `docs/provedores-ia.md`
  ficou de fora porque esse arquivo é criado naquele branch). A fala de voz passa
  a usar limpeza: `no_verbatim=true` no ElevenLabs e prompt de voz próprio no
  OpenAI, só para voz. Anexos mantêm o modo literal. A qualidade não foi avaliada
  aqui. A mudança altera o texto que o assistente recebe e, possivelmente, o
  tempo de transcrição: qualquer comparação antes e depois de B neste build
  mistura essa mudança com as demais.
- `0b49903` (todas as versões). Os estados “processando” e “falando” deixam de
  gravar o histórico inteiro de métricas no momento da troca. A gravação espera
  o fim do turno, a próxima troca de estado ou o tique de 60 s. Efeito
  estimado, não medido: se o processo for encerrado no meio de um turno, os
  registros desse turno que ainda não foram gravados se perdem.
- `3f9fef0` (prévia). Em sessões longas, quando o anel de eventos enche, saem
  antes os eventos de estado, até os registros de turno ocuparem no máximo a
  metade do anel (128 de 256). Nas estáveis, sai sempre o evento mais antigo,
  como antes.
- `daf8308` e `a0f8e52` (ferramenta, só Python). O comparador ganha seções que
  só aparecem quando suas chaves existem: claim transport, conexão antecipada,
  turno ligado à ativação, etapas do servidor, marcas descartadas e estado do
  aparelho (ver [Como reproduzir](#como-reproduzir)). Para as exportações
  antigas, a saída é a mesma: os 12 arquivos de referência de `golden_before` e
  `golden_after2` são idênticos (`diff -r`, sem diferença).

**Testes e verificações.** Todos os totais vêm de `verify/i3a.txt` e
`verify/i3b.txt`, nos artefatos desta revisão. O build foi testado em `cbed65f`
(árvore do aplicativo). Os commits `daf8308` e `a0f8e52` mudam só o comparador
e foram testados à parte (74 testes Python em `cbed65f`; 84 em `a0f8e52`).

| Suíte | Build (`cbed65f`) | Base (`f378029`) |
|---|---|---|
| Contrato hands-free e cadência do wake (`node --test`) | 27 aprovados, 0 falhas | 25 aprovados |
| `npm test --prefix apps/aegis-node` | 256 aprovados, 0 falhas | 253 aprovados |
| `npm run test:release --prefix apps/aegis-node` | 108 aprovados, 0 falhas | 103 aprovados, 0 falhas |
| Android, `NodeHandsFree*Test` e `NodeVaultRecordMemoTest` | 498 executados, 0 falhas, 0 erros, 5 ignorados | `NodeHandsFree*Test` apenas: 428 executados, 2 ignorados (contagem não recalculada; diferente do HEAD) |
| Android, mesmas classes com os grafos fixados | 498 executados, 1 falha, 3 ignorados | 1 falha esperada |
| Android, tarefa completa de testes unitários | 598 executados, 0 falhas, 0 erros, 5 ignorados | não medido |
| Rust portátil | 138 aprovados, 0 falhas, 6 ignorados | 125 aprovados, 6 ignorados |
| Rust desktop | 187 aprovados, 0 falhas, 8 ignorados | 161 aprovados, 8 ignorados |
| Backend (`dotnet test`) | 1180 aprovados, 0 falhas, 133 ignorados | 1171 aprovados, 0 falhas, 133 ignorados |

- A falha com os grafos fixados é a conhecida da base,
  `privateRecordedWindowsMatchUpstreamFramesOnTheProductionOrtRuntime`
  (ver [Falhas e observações preexistentes](#falhas-e-observações-preexistentes)).
- O backend foi executado numa worktree com o commit `63ac84c`. O diretório
  `backend` desse commit é idêntico ao de `cbed65f` (`git diff` vazio).
- Avisos do compilador da biblioteca desktop (`cargo check`): 29 na base e 29
  no head. Dos 29, 28 são os mesmos itens. `json` e `claim` (usados só no
  Windows) passam a aparecer como não usados no Linux, e `transcribe_candidate`
  deixa de aparecer porque tem o atributo `#[cfg(all(feature = "native-runtime", windows))]` e só é compilado no Windows; não passou a ser usado no Linux.
- Mutações do caminho antecipado. `m1`: apagar a linha que fecha a resposta já
  concluída em `Preconnect.abort`; os 28 testes da classe continuam passando, e
  `abortAfterResponseCompletedReleasesItsConnection` não detecta o defeito. `m2`:
  trocar o `throw` de `preconnect_not_released` por seguir a requisição no
  interceptor; `rejectedCandidateSendsNothingOverCleartextHttp2` falha e
  `rejectedCandidateSendsNothingOverHttp1` passa, ou seja, só um dos dois testes
  detecta o defeito. Cada mutação foi desfeita com `git checkout`, e a classe
  volta a passar (28 executados, 0 falhas).
- Números de teste do mecanismo, não do aparelho. Os três testes imprimem os
  valores, e o relatório XML do Gradle guarda essas linhas. Os relatórios de uma
  execução no head da branch estão nos artefatos desta revisão, em `c/h2/`:
  `TEST-com.aegis.node.NodeHandsFreeMetricsTest.xml` e
  `TEST-com.aegis.node.NodeHandsFreeWakeElectionTest.xml`. Foi uma única execução,
  em máquina compartilhada, em JVM com servidor simulado. Os valores são estes:
  - Conexão antecipada (`preconnectedClaimBeatsDirectClaimWhenTheConnectionIsSlow`),
    com resolução de nome artificial de 150 ms e 15 pares: claim direto com
    mediana de 155 ms (máximo 156 ms); caminho antecipado com mediana de 3 ms
    (máximo 3 ms). Linha impressa: `direct median=155ms max=156ms; preconnected median=3ms max=3ms`.
  - Resposta tardia (`lateResponseOnTheEarlyPathIsUnavailableWithinTheDeadlineMargin`),
    com prazo de 400 ms: `claim()` retornou indisponível após 392 ms. Linha impressa:
    `T1 claim returned after 392ms`.
  - Adiamento do checkpoint (`checkpointTimingForDeferredProcessingAndSpeakingStates`),
    200 pares após 30 de aquecimento, com histórico do tamanho da prévia (64
    registros de candidato, 256 eventos, 14 dias): gravação de uma vez, mediana
    de 1959,8 µs e p95 de 3304,7 µs por par; gravação adiada, mediana de 14,1 µs e
    p95 de 30,0 µs. Linha impressa: `CHECKPOINT_TIMING persistedMedianUs=1959.8 persistedP95Us=3304.7 deferredMedianUs=14.1 deferredP95Us=30.0`.

**Limites.**

- Nada foi medido em aparelho: nem A, nem B, nem o custo de conexão, de leitura
  do estado ou de CPU no telefone. Os ganhos deste build são estimativas.
- Os números acima são de teste. Mostram que o mecanismo funciona, não quanto
  ele economiza no telefone.
- Windows foi compilado pela publicação, mas não foi executado.
- Não há medição de bateria deste build.
- A conexão antecipada não tenta de novo se morrer enquanto está segurada (ver
  nota 9 da revisão).
- `docs/v0.8.0/hands-free-realtime-stt.md`, que veio com `58f50e0`, tem um link para
  `docs/provedores-ia.md`. Esse arquivo só existe na branch `feat/ai-providers`, e o
  link resolve quando essa branch for integrada. O arquivo não foi trazido para cá,
  para que esta branch não diverja do commit do dono.

## Como reproduzir

Execute a partir da raiz do repositório. Os comandos são os já existentes no
projeto. Nenhum deles faz chamadas a serviços reais.

- **Contratos Node (cliente):** `npm test --prefix apps/aegis-node`
- **Release Node:** `npm run test:release --prefix apps/aegis-node`. No build de
  medição (`cbed65f`): 108 testes. Na base (`f378029`): 103 testes. Nenhum falhando.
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
- **Medição offline do fim da palavra:**
  `python3 -I scripts/hands-free/wake-end-to-decision.py <pasta-das-fixtures> --out-dir <pasta-de-saída>`
- **Bancada de abertura de saída PipeWire (autoteste, sem PipeWire):**
  `python3 -I scripts/hands-free/bench-pipewire-output-open.py --self-test`
- **Bancada de abertura de saída PipeWire (execução completa):**
  `python3 -I scripts/hands-free/bench-pipewire-output-open.py --out-dir <pasta>`.
  Ela cria e remove uma saída nula e não toca na saída padrão.

Os testes Python não rodam no workflow de CI deste repositório (busca nos arquivos
`.github/workflows`). Eles precisam ser executados à mão.

## Como reverter

Reverter todas as alterações de uma vez: `git revert --no-edit f378029..HEAD`. No
ensaio, feito em uma worktree temporária no commit `d1c1383`, o comando terminou sem
conflito, e `git diff f378029 HEAD --stat` ficou vazio: a árvore voltou à base.

Reverter uma otimização por vez, com `git revert --no-commit`, no ensaio de cada uma:

| Otimização | Commits, na ordem de reversão | Resultado do ensaio | Outros commits que precisam sair junto |
|---|---|---|---|
| Memo do cofre (Android) | `b7c3860` | Aplica sem conflito. | — |
| Prefixo do verificador (Android) | `22d2339`, depois `f461f40` | `22d2339` sozinho aplica sem conflito. `f461f40` sozinho conflita em cinco arquivos do verificador (`NodeHandsFree.kt`, `NodeHandsFreePendingWakeVerification.kt`, `NodeHandsFreeVerificationWindow.kt` e os dois testes correspondentes). Os dois juntos, nessa ordem, aplicam sem conflito. | Os dois juntos. Na ordem inversa, há conflito. |
| Credencial de voz numa leitura (Linux) | `8aa9615` | Conflita sozinho em `node_commands.rs`, com `42cb57c`. Revertendo `42cb57c` junto, conflita em `windows_voice_backend.rs`, com `b3f91e7` e `0bfd530`. Só aplica sem conflito com toda a cadeia de commits do desktop, de `fdbfe13` até `8aa9615`. | Toda a cadeia desktop: `fdbfe13`, `5fbcbf7`, `8dffe54`, `0bfd530`, `affb2c0`, `7d612c4`, `b3f91e7`, `9f66eb0`, `42cb57c`, `8aa9615`. Não é uma otimização isolada. |
| Bipe antes da faxina pós-concessão (Linux) | `5fbcbf7`, depois `9f66eb0` | `9f66eb0` sozinho e `5fbcbf7` sozinho conflitam em `linux_hands_free.rs` (no caso de `9f66eb0`, também no teste `linux-cue-order-contract.test.mjs`). Os dois juntos aplicam sem conflito só depois de reverter `fdbfe13`, que devolve a saída antecipada. | `fdbfe13`, que reaplica a saída antecipada. Esse estado não existe na branch. |
| Saída de resposta aberta (Linux), reaplicação | `fdbfe13` (reversão do commit de reversão) | Aplica sem conflito sobre a branch. | — |

Os ensaios mostram só se os commits aplicam sem conflito. As árvores revertidas não
foram compiladas nem testadas. Os demais pares e os grupos de telemetria não foram
ensaiados nesta rodada.

**Build de medição.** O ensaio “revert total” acima foi feito em `d1c1383`; ele não
cobre os commits posteriores. Para o build de medição, a ordem de reversão, do
mais novo para o mais antigo, é: `a0f8e52`, `daf8308` (comparador, só Python);
`cbed65f`, `3f9fef0`, `0b49903`, `26c8696`, `58f50e0`, `0a1018c`, `971c607`,
`c54f127`, `9d5bcee`. A ordem foi conferida com `git log` de `9d5bcee^..a0f8e52`.

- Devem sair juntos: `971c607` com `cbed65f`; `26c8696` com `0a1018c` se o dado
  de etapas do servidor deve deixar de existir (o aplicativo que continuar
  enviando o cabeçalho não deve falhar; não ensaiado). Reverter `cbed65f` sozinho
  devolve o defeito de posse da nota 8 (não ensaiado).
- `58f50e0` é o commit do dono. Revertê-lo muda a transcrição de voz e exige a
  decisão dele.
- Ensaio feito nesta revisão, só para o par da conexão antecipada: worktree
  temporária fora do diretório do repositório, a partir de `a0f8e52`, com
  `git revert --no-commit`. Resultados: `cbed65f` sozinho aplica sem conflito;
  `971c607` sozinho conflita em `NodeHandsFree.kt` e em
  `NodeHandsFreeWakeElectionTest.kt`, porque `cbed65f` ainda está; `cbed65f` e
  depois `971c607` aplicam sem conflito em 5 arquivos (`NodeHandsFree.kt`,
  `NodeHandsFreeMetrics.kt`, `NodeHandsFreeWakeElection.kt`,
  `NodeHandsFreeWakeElectionTest.kt` e `hands-free-contract.test.mjs`). Depois, na
  integração, o par foi ensaiado sobre `08bcda7` com `git revert --no-commit cbed65f 971c607` (nesta ordem): aplicou sem conflito em 5 arquivos. Na árvore revertida, `node --test` dos contratos hands-free e da cadência do wake deu 26 aprovados e 0 falhas (27 no build); `npm run test:release --prefix apps/aegis-node` deu 107 aprovados e 0 falhas (108 no build); e as classes Gradle `NodeHandsFree*Test` e `NodeVaultRecordMemoTest`, com os modelos do pacote, deram 481 executados, 0 falhas, 0 erros e 5 ignorados (498 no build), com `BUILD SUCCESSFUL`. Nada foi commitado; a árvore foi restaurada com `git revert --abort` e conferida: status vazio, HEAD igual e diff vazio. Para reverter o par de fato, o comando é `git revert cbed65f 971c607` (nesta ordem). A worktree de ensaio foi removida
  com `git worktree remove --force` e `git worktree prune`. Os demais commits do
  build não foram ensaiados.

## Notas da revisão independente

Um revisor independente leu o conjunto integrado. Seis achados, nenhum bloqueador.

1. Saída antecipada no Linux: a abertura antecipada não era ordenada contra o
   consumidor. Corrigido no commit `8dffe54` (cadeado retido durante a abertura, com
   teste de duas threads), antes de a mudança ser retirada.
2. Saída antecipada: a criação do processo de saída rodava na thread que pede a
   síntese, antes do pedido: cerca de 0,9 a 1,0 ms (p50 da chamada na bancada).
3. Saída antecipada: integridade do início do áudio não verificada. A medição pedida
   por este achado levou à retirada da mudança; ver
   [Saída de resposta aberta no pedido de síntese](#saída-de-resposta-aberta-no-pedido-de-síntese).
4. Bipe antes da limpeza pós-concessão: no sucesso, o estado `capturing` e o evento de
   conversa passam a sair logo depois de o PCM do bipe ser submetido (antes saíam antes
   do bipe). Corrigido o caminho de falha: se o bipe falha antes de submeter o PCM e a
   sessão não foi cancelada, os mesmos três efeitos rodam antes do erro, como na base;
   com a sessão cancelada, nenhum efeito roda.
5. Memo do cofre no Android (nota de segurança, sem mudança de código): o registro
   decifrado fica na memória do processo enquanto ele vive. Sai do memo quando o
   ciphertext some ou muda e quando a chave do keystore não existe mais (logout,
   revogação e troca de identidade continuam cobertos por teste). Se a chave fosse
   trocada com o ciphertext byte a byte igual, o registro em memória ainda seria
   devolvido; na base, a decifragem falharia. Não foi verificado se algum caminho do
   aplicativo troca a chave sem regravar o registro. Decisão do dono do projeto.
6. Marcos do claim no Linux: a espera do cadeado da credencial vem de um contador
   compartilhado e pode refletir a espera de outra thread. Limitação de telemetria.

Segunda revisão, independente e só de leitura, do build de medição (commit
`971c607` e o commit do backend `0a1018c`). Quatro achados:

7. Chaves visíveis em todas as versões, não só nas prévias: `marksDropped` no
   turno, quando há mais marcas que o limite (36 nas estáveis), e, para a
   conexão antecipada, `coordinator.claimTransport` e as marcas
   `claim_preconnect_started` e `claim_preconnect_connected`. Decisão: mantidas.
   São aditivas, não guardam conteúdo, e a conexão antecipada roda em todas as
   versões. Quem consome o registro deve aceitar um objeto `coordinator` que só
   tenha `claimTransport`, inclusive em claims não concedidos. A mensagem do
   commit `9d5bcee` diz que as versões estáveis não ganham chaves; essa frase é
   imprecisa para `marksDropped`.
8. A eleição não era fechada quando a montagem da verificação pendente falhava.
   Corrigido em `cbed65f`.
9. Se a conexão antecipada morre enquanto está segurada, o claim falha sem uma
   segunda tentativa; o caminho direto abriria uma conexão nova. Não alterado:
   uma nova tentativa poderia enviar o claim duas vezes. A sessão mostra o efeito:
   comparar os desfechos por `claimTransport`.
10. Nas prévias, o estado do aparelho é lido na thread de captura para cada
    registro de candidato; o custo fica em `device.readMs`. Não alterado: julgar
    pelo valor medido no aparelho.

## Próximos passos

Esta seção explica, em palavras simples, o que falta medir.

O que acontece quando alguém diz “Aegis” ao celular:

1. O aparelho percebe a palavra.
2. Ele confere de novo no próprio aparelho.
3. Ele pergunta ao servidor se pode responder. Assim, só um aparelho toca o bipe.
4. Ele toca o bipe.

Os passos 2 a 4 somam cerca de 0,9 s e são medidos pela telemetria do aplicativo. O
passo 1 leva cerca de 0,17 s depois do fim da palavra (medição offline, na seção
[Trechos fora da telemetria](#trechos-fora-da-telemetria)). O dono relata cerca de 2 s
de ouvido. O que falta não está localizado.

Ordem recomendada:

1. Sessão de medição no celular, de cerca de 20 minutos do dono: o build de
   desenvolvimento `0.10.0-unstable.19`, que já existe e tem os marcos novos, um gravador externo, 30 ativações com a tela
   bloqueada e 30 com a tela ligada, exportando o arquivo ao fim de cada bloco de 30 ensaios (regra do celular com `0.10.0-unstable.19`; a de cada aparelho está no passo 4 da seção), conforme a [sessão com o build de medição](hands-free-latency-protocol.md#sessão-com-o-build-de-medição).
   Saída:
   uma tabela com quatro trechos (fim da palavra até a decisão; idade do áudio na
   leitura; decisão até o primeiro avanço do player; player até o som) e a contagem de
   chamadas sem bipe. Critério: os trechos explicam pelo menos 90% da mediana acústica.
2. Perguntar ao servidor sem abrir uma conexão do zero. Primeiro, guardar o endereço do
   servidor em memória (o que o documento chama de memo de DNS), dentro dos contratos e
   ligado só depois de provado no aparelho. Depois, se o dono autorizar, abrir a conexão
   antes, no candidato. Essa parte já está no build de medição (conexão antecipada,
   autorizada em 15/12/2026, não medida em aparelho); o memo de DNS ainda não foi feito.
3. Conferência local mais rápida, conforme o que a tabela da sessão mostrar. O bipe
   sem resposta do servidor não será feito (decisão de 15/12/2026, ver abaixo).

Expectativa, da decisão do detector até o pedido do bipe, em médias de 14 dias. São
tetos calculados, não medições. Cada uma das duas últimas linhas parte da linha de
554,2 ms (554,2 menos 98 e 554,2 menos 178); são alternativas, não uma soma:

| Situação | Tempo |
|---|---|
| Hoje | 842,2 ms |
| Com o que já está na branch (menos 209,4 ms de leituras de identidade e até 78,6 ms de espera pelo áudio seguinte à palavra) | 554,2 ms |
| Mais o memo de DNS | cerca de 456 ms |
| Com a conexão do pedido ao servidor sempre pronta | cerca de 376 ms |

Decisões já tomadas pelo dono do projeto: a conexão antecipada por candidato foi
autorizada em 15/12/2026 e está no build de medição; a publicação de desenvolvimento
`0.10.0-unstable.19` já foi feita; e o descarte do bipe sem resposta do servidor foi
acordado com o dono em 15/12/2026. Não foi pedido até aqui: o keep-alive, que
continua como alternativa não habilitada. O roteiro da sessão está em
[Sessão com o build de medição](hands-free-latency-protocol.md#sessão-com-o-build-de-medição).

## Validação pendente

- Nenhuma medição acústica. Nenhuma execução em telefone ou notebook.
- Windows: o build nativo da publicação `0.10.0-unstable.19` compilou o código
  Windows desta branch, pela primeira vez. Nada foi executado em Windows.
- A sessão com o build de medição deve responder: onde está o tempo não localizado
  da ativação, o que a telemetria não cobre (ver
  [Trechos fora da telemetria](#trechos-fora-da-telemetria)); se a
  conexão antecipada está pronta antes do claim e quanto custa o claim então
  (`claimTransport`, marcas `claim_preconnect_*` e a seção claim transport do
  comparador); a parcela do servidor no tempo de resposta (`serverStages`); e o
  custo da leitura do estado do aparelho (`device.readMs`).
- Todo ganho deste build é não medido em aparelho. Os tempos de teste mostram o
  mecanismo, não quanto ele economiza no telefone.
- Os limiares do analisador acústico vêm de áudio sintético e não foram validados em
  gravações reais. Calibre com um arquivo curto antes de cada sessão longa, conforme
  o [protocolo](hands-free-latency-protocol.md).
- Exportar a telemetria em lotes e antes de fechar o aplicativo. O limite é 24 no
  notebook e no celular com versão estável ou anterior ao build de medição; o celular
  com `0.10.0-unstable.19` guarda 64 candidatos. A cadência de cada aparelho está no
  passo 4 da [sessão com o build de medição](hands-free-latency-protocol.md#sessão-com-o-build-de-medição).
- Medir os marcos `playback_*` e `claim_*` no aparelho, para fechar os ganhos ainda
  em “a medir”.
- Validar a saída antecipada no notebook, se ela for reaberta: falhas de áudio no início
  da fala, com microfone e a síntese real.
- Confirmar, com resposta correta, pelo menos 30 ensaios válidos por revisão e por
  aparelho no cenário principal, antes de qualquer p50 de B.

## Falhas e observações preexistentes

- `privateRecordedWindowsMatchUpstreamFramesOnTheProductionOrtRuntime` falha sob os
  grafos fixados também no commit anterior a este trabalho (mesma asserção e mesma
  fixture).
- 8 testes desktop ignorados e 2 testes de bundle retreinado sem a variável de
  ambiente, como na base.
