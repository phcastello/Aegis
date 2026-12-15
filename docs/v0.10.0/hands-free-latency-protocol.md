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
4. A telemetria do produto é exportada em lotes antes de 24 ativações e antes de
   fechar o aplicativo de desktop, para que nenhum registro seja perdido pelo
   limite do buffer. Cada exportação é comparada com
   `scripts/hands-free/compare-wake-exports.py`.
5. Os materiais de ensaio são apenas de teste. Não há conteúdo privado nas
   gravações, nos arquivos de estímulo nem nos manifestos.
6. Operador marca `answer_start_ms` e `datum_start_ms` por ouvido, em um editor
   de áudio, sobre a gravação. Sem essa marca não há tempo de resposta.

## Como rodar o analisador

```
python3 -I scripts/hands-free/acoustic-latency.py --recording REC.wav --manifest TRIALS.json [--json]
```

- `REC.wav`: gravação de 16 bits PCM, em qualquer taxa; é usado o primeiro canal.
- `TRIALS.json`: manifesto com `cue` (o bipe do aparelho em PCM, na mesma taxa
  da gravação, opcional) e a lista `trials`. Cada trial tem `id`, `stimulus`,
  `kind`, `class`, `expects_answer`, `wake_end_ms`, `request_end_ms` e, depois da
  escuta, `result`, `answer_start_ms` e `datum_start_ms`. Opcionalmente, `search_from_ms` e `search_to_ms`
  restringem a janela de busca, o que evita localizações erradas quando há
  várias cópias do estímulo. Com `result` igual a `bench_failure`, o campo
  `bench_reason` é obrigatório e deve estar na lista fechada do analisador.

O analisador localiza cada estímulo pela correlação normalizada dos envelopes
de amplitude (10 ms e depois 1 ms). Localização com correlação abaixo de 0,45 é
falha de bancada. Depois busca o bipe com a correlação do modelo sobre as
amostras, e mede A. O primeiro som sustentado depois do pedido dá
`B_first_sound_acoustic_ms`. Os tempos de resposta e de dado vêm somente das
marcas do operador.

Saída:

- **attempts, excluded, valid**: contagens por grupo; exclusões com motivo.
- **results**: contagem por categoria (`correct`, `wrong`, `incomplete`,
  `refused`, `silence`, `no_activation`, `stt_error`, `interrupted`,
  `unlabelled`). Uma ativação sem bipe vira `no_activation`, mesmo que o operador
  tenha marcado outro resultado.
- **coverage**: correto com `B_answer` até 1500, 2000 e 4000 ms, sobre os
  ensaios válidos que esperavam resposta. Falhas de ativação, recusas, silêncios,
  respostas erradas, incompletas e erros de transcrição contam como não cobertos.
  Clarificações e as classes `interruption` e `silence_expected` ficam fora da
  cobertura e são listadas à parte.
- **A_activation**: p50, p95 e pior caso de todas as ativações com bipe, mesmo
  quando a resposta falhou.
- **B_answer**, **B_datum** e **B_first_sound**: p50, p95 e pior caso. B_answer e
  B_datum consideram só respostas corretas com marca.
- p95 pelo método de posição mais próxima (ceil(0,95·n)-ésimo menor valor).
  Com menos de 20 amostras, o analisador imprime “insufficient sample”.
- **failures**: distribuição das falhas, separada das contagens de resultado.

O campo `correct_without_answer_mark` acusa respostas corretas sem marca. Essas
respostas não entram em B e devem ser marcadas antes de fechar o bloco.

## O que a telemetria não prova

A telemetria do aplicativo e do desktop mede momentos internos (candidato
observado, cue enfileirado, reprodução devolvida). Ela não mede quando o som sai
do alto-falante, nem quando o microfone o captura. O atraso de saída de áudio
do sistema operacional, o da placa e o do Bluetooth ficam fora dela. Por isso
a telemetria pode indicar uma tendência, mas não substitui A nem B.
