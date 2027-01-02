# Protocolo de latência acústica do modo mãos-livres

Este protocolo mede, com um microfone externo e um gravador, o tempo que o
usuário percebe entre a fala e a resposta do Aegis. Ele existe porque a
telemetria do produto mede pontos internos do software e não mede o som que
sai do aparelho. Os dois tipos de número têm nomes diferentes e não se
substituem.

## Objetivo e definições

**A, ativação acústica.** Intervalo entre o fim acústico da palavra de
ativação “Aegis” e o início acústico do sinal sonoro (bipe) que confirma a
ativação. Campo: `A_acoustic_ms`.

**B, resposta acústica.** Intervalo entre o fim acústico da última fala do
pedido e o início da fala audível que de fato responde. Campo:
`B_answer_acoustic_ms`. Quando o pedido tem um dado separável (por exemplo,
“Moscou” em “A capital da Rússia é Moscou”), também se mede o início desse
dado. Campo: `B_datum_acoustic_ms`, medido a partir do fim do pedido.

Não contam como resposta: bipes, silêncio, frases de espera e confirmações
sem resposta. Para o primeiro som audível depois do pedido, o analisador grava
`B_first_sound_acoustic_ms`. Esse valor é só o primeiro som, nunca a resposta.

**Estimativas de software.** São os tempos registrados pelo aplicativo e pelo
desktop (exportações de telemetria, comparadas com
`scripts/hands-free/compare-wake-exports.py`). Elas medem marcos internos, como
o candidato observado e o cue enfileirado. Não são A nem B.

**Total colado.** Para o caso “glued” (pedido encostado na palavra de
ativação), `total_wake_end_to_answer_ms` é medido diretamente na gravação, do
fim da palavra de ativação até o início da resposta. Nunca é a soma de A e B.

## Equipamento

- Alto-falante controlado, que reproduz os arquivos de estímulo sem alteração
  de volume entre os ensaios.
- Um microfone externo, único, para registrar ao mesmo tempo o estímulo e a
  saída do aparelho.
- Gravador em 48 kHz, mono, PCM de 16 bits, sem compressão e sem
  normalização automática.
- Mesma sala, com distância e volume do alto-falante fixados e anotados na
  ficha do ensaio. Qualquer mudança exige uma nova ficha.
- Um único gravador e um único microfone por sessão. Todas as marcas de tempo
  vêm do relógio de amostragem desse arquivo. Nunca subtraia tempos de relógios
  diferentes.

## Condições fixas

- Um aparelho capaz por vez no ensaio. O outro fica desligado ou fora de alcance.
- Mesma rede Wi-Fi, sem Ethernet, e mesma rota privada.
- Mesmo backend e mesma versão de cada cliente dentro de um bloco.
- Estado da conversa comparável: sem histórico longo e com o mesmo ponto de
  partida em cada ensaio.

## Blocos e cenários

Os ensaios seguem em blocos que alternam revisão e aparelho. Um bloco usa uma
revisão em um aparelho. O bloco seguinte usa outra revisão ou o mesmo
aparelho, sem misturar as duas coisas no mesmo bloco.

Cenários são medidos separadamente e nunca são agrupados em um único número:

- conexão fria e conexão reutilizada;
- tela bloqueada e tela ativa;
- alto-falante e Bluetooth;
- transcrição em tempo real e em lote;
- pedido simples, conversacional e com ferramenta;
- pedido depois do bipe, pedido colado à palavra de ativação e continuação.

## Casos reservados

Os casos abaixo são classificados antes de qualquer ensaio. A classificação
não muda depois de ver o resultado.

Simples:

- “qual é a capital da Rússia?” (resposta esperada: Moscou);
- “quanto é dezessete vezes três?” (51);
- “quanto é dezessete vezes vinte e três?” (391);
- “qual é a raiz de pi?” e “qual é a raiz quadrada de pi?” (cerca de 1,77245);
- variações inéditas de números e de países, escolhidas antes do ensaio.

Correção:

- “qual é a capital da Alemanha... desculpa, da Áustria?” (Viena).

Pausas:

- pausa antes e depois de uma expressão completa.

Armadilhas acústicas e de linguagem:

- palavras parecidas com a palavra de ativação;
- “kernel Linux”;
- “ray tracing e path tracing”;
- fala dirigida à Alexa enquanto o Aegis escuta.

Continuidade e informação atual:

- continuidade de conversa;
- pesquisa que exige informação atual.

Dois aparelhos:

- os dois escutando ao mesmo tempo. Exatamente um deve vencer, e pode ser
  qualquer um dos dois.

Casos de falha e ruído:

- ruído de fundo, falsos positivos e falsos negativos;
- palavra de ativação isolada, sem pedido;
- perda de rede;
- troca de identidade;
- cancelamento e interrupção durante o processamento ou durante a fala;
- retomada e eventos atrasados.

## Regras

1. Um caso simples não sai da amostra porque o sistema escolheu uma ferramenta.
   O caminho realmente tomado é registrado no resultado.
2. Exclusões são apenas falhas de bancada definidas antes do ensaio: estímulo
   não reproduzido, gravador com clipe ou parado, e ruído do operador sobre o
   intervalo medido. Cada exclusão é contada e listada com o motivo. O analisador
   também exclui por clipe no próprio arquivo e por estímulo não localizado.
3. Cada revisão e cada aparelho precisam de pelo menos 30 ensaios válidos no
   cenário principal. Se o p95 não estabilizar com 30, amplie a amostra.
4. A telemetria do produto é exportada em lotes, para que nenhum registro seja
   perdido pelo limite do buffer, e antes de fechar o aplicativo. O limite é 24
   no notebook e no celular com versão estável ou anterior ao build de medição;
   o celular com o build de medição guarda mais (64 candidatos). A cadência exata
   de cada aparelho está no passo 4 da
   [sessão com o build de medição](#sessão-com-o-build-de-medição). Cada
   exportação é comparada com `scripts/hands-free/compare-wake-exports.py`.
5. Os materiais de ensaio são apenas de teste. Não há conteúdo privado nas
   gravações, nos arquivos de estímulo nem nos manifestos.
6. Operador marca `answer_start_ms` e `datum_start_ms` por ouvido, em um editor
   de áudio, sobre a gravação. Sem essa marca não há tempo de resposta. Se o
   detector não achar o bipe, o operador pode marcar `beep_start_ms`; só então A
   sai da marca, com `A_source: operator`.
7. O rótulo do operador prevalece sobre a inferência do analisador. Um trial com
   rótulo fica com esse rótulo mesmo sem bipe. Só um trial sem rótulo vira
   `no_activation`, marcado como inferido.
8. Cada grupo de cenário tem sua própria cobertura e suas próprias estatísticas
   de B. Cobertura nunca é somada entre cenários.

## Como rodar o analisador

```
python3 -I scripts/hands-free/acoustic-latency.py --recording REC.wav --manifest TRIALS.json [--json]
```

- `REC.wav`: gravação de 16 bits PCM, em qualquer taxa; é usado o primeiro canal.
- `TRIALS.json`: manifesto com `cue` (o bipe do aparelho em PCM, na mesma taxa
  da gravação, opcional) e a lista `trials`, **em ordem cronológica** (a ordem
  da gravação). Cada trial tem `id`, `stimulus` (na mesma taxa da gravação),
  `kind`, `class`, `expects_answer`, `wake_end_ms`, `request_end_ms` e, depois da
  escuta, `result`, `answer_start_ms`, `datum_start_ms` e, opcionalmente,
  `beep_start_ms`. Com `result` igual a `bench_failure`, o campo `bench_reason`
  é obrigatório e deve estar na lista fechada do analisador.
- `search_from_ms` e `search_to_ms` sobrescrevem a janela de busca. Sem eles, a
  busca começa no fim do último estímulo localizado. Por isso a ordem cronológica
  é obrigatória quando o mesmo estímulo se repete na gravação.
- `bench_reason: stimulus_not_played` marca um estímulo que não saiu do
  alto-falante. Esse trial não é procurado, é contado como falha de bancada e
  não move o cursor de busca.
- `beep_start_ms` é a marca opcional do operador para o início do bipe, em
  posição da gravação. Ela só é usada quando o analisador não encontra o bipe.

O analisador localiza cada estímulo em duas etapas. Primeiro, a correlação
normalizada dos envelopes de amplitude (10 ms e depois 1 ms) propõe candidatos
com correlação de pelo menos `--match-min` (padrão 0,45), na ordem do tempo.
Depois, cada candidato é verificado sobre as amostras: a gravação e o estímulo
são reduzidos a cerca de 8 kHz, o trecho inicial do estímulo (até `wake_end_ms`,
entre 300 e 800 ms) é comparado por correlação de Pearson em ±30 ms e o pico
bruto dá o início do estímulo. O candidato é aceito com correlação de pelo
menos `--wave-min`. Sem candidato aceito, o trial é `stimulus_not_found`.

Limiares padrão e medidas sintéticas: correlação de forma de onda 1,000 para o
estímulo verdadeiro (com e sem pausa interna) e no máximo 0,071 para o ruído de
envelope parecido. O limiar de 0,50 fica no meio dessa folga. Esses números vêm
de áudio sintético e não foram validados em gravações reais. Os testes só
afirmam que o escore do ruído fica abaixo do limiar; os dois números foram
reproduzidos com os sinais sintéticos dos testes (`acoustic_latency_test.py`) e
não são afirmados por nenhum teste.

Depois de localizar o estímulo, o analisador busca o bipe com a correlação do
modelo sobre as amostras (`--cue-min`, padrão 0,5), e mede A. O primeiro som
sustentado depois do pedido dá `B_first_sound_acoustic_ms`. Os tempos de resposta
e de dado vêm somente das marcas do operador.

**Calibração antes de uma sessão longa.** Grave primeiro um arquivo curto, com
poucos ensaios, no mesmo equipamento e na mesma sala. Rode o analisador e leia
os escores do estímulo e do bipe em cada trial. Se o estímulo verdadeiro ficar
perto do limiar de forma de onda, ou se um estímulo tocado aparecer como
`stimulus_not_found`, ajuste `--wave-min` ou `--match-min` antes da sessão. O
relatório imprime os limiares usados. Só depois disso comece a sessão longa.

Saída:

- **attempts, excluded, valid**: contagens por grupo; exclusões com motivo.
- **results**: contagem por categoria (`correct`, `wrong`, `incomplete`,
  `refused`, `silence`, `no_activation`, `stt_error`, `interrupted`,
  `unlabelled`). **O rótulo do operador prevalece.** Quando não há bipe e o
  trial tem rótulo, o resultado fica como foi rotulado, A fica vazio e o caso
  é contado em `beep_not_detected`, com uma nota. Só um trial **sem rótulo**
  recebe `no_activation`, marcado como `result_inferred: true`.
- **A_activation**: p50, p95 e pior caso das ativações com bipe, detectado ou
  vindo da marca `beep_start_ms`. Cada trial traz `A_source`: `detector`,
  `operator` ou vazio quando não há A. Vale mesmo quando a resposta falhou.
- **beep not detected**: quantos trials válidos o detector não achou bipe.
- **coverage**: correto com `B_answer` até 1500, 2000 e 4000 ms, sobre os
  ensaios válidos que esperavam resposta. Esses ensaios são o denominador. Falhas
  de ativação, recusas, silêncios, respostas erradas, incompletas e erros de
  transcrição contam como não cobertos. Clarificações também ficam no
  denominador, mas não são cobertas, e são listadas à parte. As classes
  `interruption` e `silence_expected` ficam fora da cobertura.
- **B_answer**, **B_datum** e **B_first_sound**: p50, p95 e pior caso. B_answer e
  B_datum consideram só respostas corretas com marca.
- p95 pelo método de posição mais próxima (ceil(0,95·n)-ésimo menor valor).
  Com menos de 20 amostras, o analisador imprime “insufficient sample”.
- **failures**: distribuição das falhas, separada das contagens de resultado.

**Cobertura e B são por grupo, nunca somados.** O grupo `overall` traz só
tentativas, exclusões, resultados, A e a contagem de bipes não detectados.
Cobertura, B e falhas aparecem apenas nos grupos `kind/class`, porque misturar
condições distintas esconde o que cada uma faz.

O campo `correct_without_answer_mark` acusa respostas corretas sem marca. Essas
respostas não entram em B e devem ser marcadas antes de fechar o bloco. Enquanto
esse número for maior que zero, o relatório imprime o aviso “coverage is a lower
bound” no grupo, e o JSON traz `coverage_is_lower_bound: true`. A cobertura é,
então, um limite inferior.

## Recursos em repouso e custo por turno

Para comparar duas revisões, meça a base e a revisão nova com a mesma configuração,
um aparelho por vez.

- Android, em repouso: mãos-livres ligado, tela bloqueada, sem falar, por pelo menos
  duas horas por revisão. Exporte o JSON de bateria da própria Aegis no início e no
  fim, e compare como em
  [bateria do Android (v0.8.0)](../v0.8.0/hands-free-battery-20261116.md): horas de
  escuta, de captura e de detecção confirmadas, wake lock de sessão e falhas de captura.
- Linux, em repouso: aplicativo ouvindo, sem ativação, por 30 minutos. Registre CPU e
  memória do processo com `pidstat -u -r -p <pid> 60 30` (pacote sysstat) ou com
  `ps -o %cpu,rss -p <pid>` em intervalos. Confirme com `pgrep -a pw-` que existe só o
  `pw-record` da escuta e nenhum `pw-play`.
- Custo por turno: conte as requisições de transcrição, de chat e de síntese de cada
  turno e compare com a base. Esta linha não acrescentou requisição, chamada paga nem
  tráfego em repouso.
- Erros e cortes: o analisador acústico já separa respostas erradas, cortadas e
  ausentes por categoria.
- Nenhuma dessas medições foi feita nesta linha: não havia aparelho na bancada.

## Decomposição da ativação no Android

- A acústico de cada tentativa vem do analisador acústico, como já descrito.
- Fim da palavra até a amostra de decisão: distribuição offline
  (`scripts/hands-free/wake-end-to-decision.py`). Não existe por tentativa.
- Idade do áudio na leitura: campo `capture` do registro do candidato, resumido pelo
  comparador.
- Da decisão ao primeiro avanço do player: `offsetsMs` até `cue_first_head_observed`.
- Do player ao som: `cue_first_frame_presented_estimate` quando o aparelho fornece;
  senão, o que sobrar do A acústico depois dos outros trechos, marcado como estimativa
  porque mistura uma mediana offline com valores por tentativa.
- Exporte o JSON conforme o passo 4 da [sessão com o build de medição](#sessão-com-o-build-de-medição).
  O número de candidatos guardados depende do build (64 no build de medição, 24 nos
  builds estáveis e anteriores) e os candidatos rejeitados também ocupam lugar.
- Conte como falha de ativação cada chamada sem bipe e anote quantas vezes foi preciso
  repetir a palavra.

## Sessão com o build de medição

Esta seção é o roteiro do dono para a sessão com o build de medição
(`0.10.0-unstable.19`, publicado a partir de `cbed65f`). O que cada chave e
marca significa está no
[glossário](hands-free-latency-20261215.md#telemetria-nova-glossário). Siga os
passos nesta ordem.

1. Antes de atualizar, registre cerca de 10 ativações com a versão atual
   (`0.10.0-unstable.18`), com a montagem acústica deste protocolo, e exporte o
   JSON de telemetria. Guarde o arquivo com a versão e a data no nome. As 10
   ativações cabem nos 24 registros dessa versão; uma exportação no fim basta.
2. Atualize o aplicativo para `0.10.0-unstable.19` e confirme a versão instalada
   antes do primeiro ensaio. Não misture versões dentro de um bloco.
3. Rode os blocos do cenário principal, um bloco por revisão e aparelho, como na
   seção de blocos. O protocolo não define qual é o cenário principal: escolha
   antes do primeiro ensaio e registre a escolha na ficha. Sugestão, não regra:
   tela bloqueada, alto-falante do próprio aparelho, um pedido simples feito
   depois do bipe, um aparelho por vez. A escolha é do dono e deve ser escrita
   na ficha. Cada bloco precisa de pelo menos 30 ensaios válidos no cenário
   escolhido.
4. Exporte em blocos, com a regra do aparelho. Em todos, exporte antes de fechar o
   aplicativo.
   - Celular com `0.10.0-unstable.19`: a prévia guarda os últimos 64 candidatos e
     até 256 eventos, e os registros de turno ocupam no máximo metade desses
     eventos (128). Exporte ao fim de cada bloco de 30 ensaios. Se um bloco passar
     de 50 tentativas de ativação (contando as que falharam), exporte também no
     meio do bloco. Exporte pelo menos a cada 100 turnos.
   - Notebook (qualquer versão): só as últimas 24 tentativas de ativação e os
     últimos 24 turnos ficam guardados. Exporte depois do 15º ensaio de um bloco e
     de novo no fim do bloco; nunca deixe passar mais de 20 tentativas de ativação
     (contando as que falharam) nem mais de 20 turnos entre duas exportações. Nada
     é exportado sozinho quando o aplicativo fecha.
   - Celular com versão estável ou anterior a `0.10.0-unstable.19`: ficam os
     últimos 24 candidatos (os rejeitados também ocupam lugar) e um único anel de
     128 eventos, dividido entre mudanças de estado e registros de turno, sem
     proteção para os de turno; eles saem antes do que no build de medição. Um
     ensaio escreve cerca de 5 mudanças de estado (capturando, processando,
     falando e a volta à escuta) mais o registro do turno; contando repetições, até
     8 eventos, o que mantém cerca de 16 turnos. Exporte a cada 8 ensaios (margem de
     duas vezes) e nunca deixe passar mais de 12 tentativas de ativação entre duas
     exportações. A contagem de eventos por ensaio é uma estimativa lida no código,
     não uma medida.
5. Rode os comandos a partir da raiz do repositório. O comparador lê os arquivos
   exportados; o analisador acústico lê a gravação e o manifesto da sessão acústica.

   ```
   python3 -I scripts/hands-free/compare-wake-exports.py --before ANTES.json --after DEPOIS.json [--json]
   python3 -I scripts/hands-free/acoustic-latency.py --recording REC.wav --manifest TRIALS.json [--json]
   ```

   O script `wake-end-to-decision.py` faz uma medição offline sobre uma pasta de fixtures (fim da palavra até a amostra de decisão); ele não lê dados da sessão e não faz parte dela.

   O comparador mostra as seções novas só quando as chaves existem: claim
   transport, conexão antecipada, turno ligado à ativação (pelo `wakeId`, sem
   juntar por tempo ou ordem), etapas do servidor, marcas descartadas e estado do
   aparelho. Exportações sem essas chaves saem como antes.
6. Envie de volta: os JSON exportados, de cada bloco, com a versão no nome; a
   ficha da sessão (distância, volume, cenário e a lista de ensaios); o manifesto
   `TRIALS.json` com as marcas do operador; a saída dos dois comandos, em texto e
   com `--json`; e a lista de falhas de ativação, com o número de vezes em que a
   palavra foi repetida. Os arquivos de estímulo e as gravações só têm material
   de teste; não inclua outro conteúdo.

## O que a telemetria não prova

A telemetria do aplicativo e do desktop mede momentos internos (candidato
observado, cue enfileirado, reprodução devolvida). Ela não mede quando o som sai
do alto-falante, nem quando o microfone o captura. O atraso de saída de áudio
do sistema operacional, o da placa e o do Bluetooth ficam fora dela. Por isso
a telemetria pode indicar uma tendência, mas não substitui A nem B.
