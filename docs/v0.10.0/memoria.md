# Memória por afirmações (v0.10.0)

Contrato técnico do rework aprovado em 23/12/2026. O porquê, as falhas reproduzidas e as metas estão em
[Rework da memória](../propostas/memoria-rework.md). Este documento diz como. Decisões podem mudar com
evidência melhor: registre o motivo aqui.

**Regra que vale para todo o rework:** nenhum tratamento por assunto, nome, idioma ou construção de frase, nem no
código nem no prompt. Um teste que só passa com um caso especial está reprovado.

## 1. Decisões

| Decisão | Motivo |
|---|---|
| Evoluir `memory_records` por acréscimo, sem segunda base | A memória atual já é uma afirmação em texto com evidência. Voltar atrás é desligar a chave, sem copiar dados |
| Tudo novo atrás de `AEGIS_MEMORY_CLAIMS_ENABLED`, desligada por padrão | A troca em produção depende do proprietário |
| O texto da afirmação carrega a própria ressalva, além dos campos | Se a chave for desligada, "Segundo a Dalva, talvez…" continua dizendo isso |
| Versões na mesma tabela, com quando valia e quando a Aegis soube | Usa `CreatedAt` e `SupersededAt`, que já existem. Não exige tabelas temporais, ausentes no PostgreSQL 16 |
| O modelo decide a identidade entre opções oferecidas, e o código confere | Nome igual não prova que é a mesma pessoa |
| O código confere trechos citados, não palavras | Funciona com qualquer assunto e com verbo sem sujeito |

## 2. Dados

Migration única, só com acréscimos. Registros antigos ficam com os campos novos vazios, que significam "não informado".

**Registros antigos.** Com `AEGIS_MEMORY_CLAIMS_ENABLED` ligada, o worker vincula em lotes, após o start-up, as memórias ativas sem participantes a entidades: por relação que as cita ou por nome/apelido inteiro, sem acento e sem caixa. Nome de duas entidades vira `Pending` sem entidade, nunca `Resolved`. Não altera texto, datas, status, evidência ou `Basis`; é repetível sem duplicar e só registra contagens no log. O dono recebe `IsOwner` quando o nome configurado casa uma única entidade.

**`memory_records`, campos novos**

| Campo | Conteúdo |
|---|---|
| `Mode` | `Actual` (é ou aconteceu) ou `Intended` (pretende, planeja, decidiu fazer) |
| `Certainty` | `Firm` ou `Tentative`, conforme quem afirma |
| `Basis` | `Stated` (declaração do proprietário), `Impression` (ele acha) ou `Reported` (ele conta o que outro disse) |
| `AttributedEntityId`, `AttributedText` | Quem disse, quando `Reported`. O texto guarda a cadeia, se houver |
| `Condition` | Condição de uma intenção, em texto |
| `TimeText`, `TimePrecision` | Expressão original e `Exact`, `Approximate` ou `Unknown` |
| `LineageId` | Agrupa as versões da mesma afirmação |
| `SupersessionKind` | `Correction` (nunca foi verdade) ou `Revision` (o que se sabia mudou) |
| `LastConfirmedAt` | Última vez que o proprietário contou isso. Só alimenta a ordem por recência e o "contado em"; não diz que é verdade, isso fica em `Certainty` e `Basis`. Busca e leitura não alteram |

**Tabelas novas**

| Tabela | Conteúdo |
|---|---|
| `memory_participants` | Afirmação, entidade (pode ser vazia), papel, menção original, trecho e mensagem que o sustentam, e o vínculo: `Resolved`, `Probable` ou `Pending` |
| `memory_claim_links` | Efeito de uma afirmação sobre outra (seção 5) |
| `memory_restrictions` | Não aprender, não mencionar, só nesta conversa e limite de esquecimento |
| `memory_context_exclusions` | Mensagens que deixam de ir a qualquer modelo |

**`memory_entities`, campos novos:** `IsOwner`, com no máximo uma entidade marcada, e `MergedIntoId`.

### 2.1. Dois tempos

- **Valia:** `ValidFrom` e `ValidUntil`.
- **A Aegis soube:** de `CreatedAt` até `SupersededAt`.

Encerrar um período não edita a linha. A versão antiga recebe `SupersededAt` e `Revision`, e uma nova, da mesma linhagem, traz o fim. "O que se sabia em janeiro" lê as linhas conhecidas naquela data. "O que valia em janeiro, com o que sei hoje" lê as linhas ativas.

A passagem do tempo nunca confirma nada. Uma `Intended` só está encerrada quando existe `MemoryClaimLink` com efeito que encerra (`Realizes`, `RealizesOtherWay`, `Replaces`, `Abandons`) apontando para qualquer versão da mesma linhagem (`LineageId ?? Id`). `ValidFrom`/`ValidUntil` de uma `Intended` sem esse vínculo são o período previsto.

### 2.2. Unir e separar pessoas

Unir aponta `MergedIntoId`, e a leitura segue o ponteiro. Nada muda de dono, então separar é limpar o ponteiro. Vínculos criados depois da união voltam a `Probable` na separação.

## 3. Aprendizado

O extrator recebe a mensagem, as falas recentes, as afirmações e as entidades candidatas, cada uma com uma referência curta e o bastante para distinguir homônimos. A mensagem vem por último: com as memórias depois dela, o modelo imitava o estilo delas e guardava pedidos e desabafos como planos. O limite é de 50 afirmações por mensagem, com espaço de resposta e tempo mínimos para isso garantidos no código.

Para cada afirmação ele devolve: texto, operação, modo, certeza, base, tempo, participantes com papel, efeitos sobre afirmações existentes e **o trecho e a mensagem que sustentam cada parte**.

O código aceita se:

1. o trecho principal está na mensagem atual e é do proprietário;
2. o trecho de cada participante está na mensagem atual ou em uma fala recente do proprietário;
3. a referência de entidade ou afirmação foi oferecida ao modelo;
4. nenhuma restrição ou esquecimento impede;
5. não há segredo.

Um participante sem sustentação vira `Pending`. A afirmação não é descartada por causa dele, e todo descarte tem motivo contado. Uma data ilegível custa a data, nunca o fato; data sem fuso é o dia em que o proprietário está, e "2018" ou "2018-03" valem o período inteiro.

Cada afirmação diz uma coisa que pode mudar sozinha: a viagem de alguém, a mudança do proprietário e a intenção dele são três, e a que depende de outra a cita. O desfecho de um plano é um fato próprio com efeito sobre o plano, que continua no histórico.

**Identidade.** O trecho prova o que foi dito, não de quem se falava. As duas coisas são decididas em separado:

1. **Candidatos.** Entram as entidades citadas na mensagem e nas até dez falas anteriores, por nome inteiro ou por parte dele ("Lia" traz Lia Fernanda e Lia Beatriz), e as pessoas a quem as falas anteriores da conversa já foram ligadas. Até 12, cada uma com os fatos que a distinguem (as relações) antes dos mais recentes. Parte de nome só torna candidato. Cada fala leva `about`, de quem ela tratava.
2. **Primeira leitura.** O modelo diz quem é quem antes de escrever a frase, com o trecho da conversa que mostra isso.
3. **Prova por nome.** Nome inteiro, dito na mensagem e que só uma entidade tem, encerra a questão.
4. **Segunda leitura.** Pronome, papel ou parte de nome, quando há mais de um candidato do mesmo tipo, vai a uma segunda chamada do mesmo modelo, com mais raciocínio, que não vê a primeira resposta. As duas concordam: `Resolved`. Só a segunda decide, e é alguém da conversa: `Resolved`; se não é, `Probable`. Discordam ou há dúvida real: `Pending`. Falhou: `Probable`. É uma chamada por mensagem, com todas as dúvidas dela, em segundo plano.
5. **Frase.** O código ajusta o texto ao vínculo: quem ficou em aberto aparece pela palavra dita ("ela"), quem é provável leva "(não confirmado)", e um nome que contradiz o vínculo é trocado. Quem a frase cita sem estar na lista de participantes também é ligado, com a mesma certeza do resto da mensagem. Assim busca, vetor, grafo, mapa e contexto dizem a mesma coisa.

- Homônimo novo cria outra entidade. Nome igual ao de alguém conhecido nunca cria outra em silêncio.
- Pronome em aberto nunca é ligado depois por coincidência de palavra, nem dentro da mesma conversa. Uma fala posterior que esclarece corrige a afirmação (`correct`), e um pendente que tem nome próprio é ligado como `Probable` quando esse nome passa a ter um único dono.
- Outro nome da mesma pessoa só vira apelido quando o proprietário o declara e ninguém mais o usa.
- Reclamar de uma memória ("por que você guardou que…") não é afirmação nova. Leitura atrasada ou repetida de uma mensagem não traz de volta quem ou o que o proprietário já corrigiu nela (`corrected_away`).
- O proprietário é `IsOwner`. O nome não participa de nenhuma decisão.

**Ordem.** A posição da mensagem de origem acompanha a gravação. Se uma versão posterior da mesma linhagem veio de mensagem mais nova, o resultado atrasado só acrescenta evidência.

**Diagnóstico.** `OutcomeJson` do trabalho guarda, só com ids e códigos, o modelo que respondeu, os candidatos oferecidos, a segunda leitura, o nível de cada vínculo, o motivo de cada descarte e se a frase foi ajustada. Nenhum texto entra ali.

**Referências.** A separação entre candidato por nome e decisão com contexto segue o [Graphiti](https://github.com/getzep/graphiti), que também mantém fatos com dois tempos e não apaga o anterior. A segunda leitura independente segue o [Chain-of-Verification](https://arxiv.org/abs/2309.11495) (conferir sem ver a resposta), acionada só nos casos difíceis como no [FrugalGPT](https://arxiv.org/abs/2305.05176). Tratar "ambíguo" como resposta própria vem do [AmbiCoref](https://arxiv.org/abs/2302.00762). Não adotamos fusão por semelhança de vetor nem reinterpretação periódica do banco: custam mais e erram em homônimos.

**Repetição.** Duas afirmações são a mesma quando texto, participantes, modo, certeza, base e quem disse coincidem.

### 3.1. Importação em lote e proveniência

`Aegis.MemoryAdmin import` grava um lote `aegis-staging-1` com `LastConfirmedAt` igual ao instante mais recente de contar a afirmação, nunca ao da importação. `ValidFrom` e `ValidUntil` ficam vazios: a data em que algo foi contado não é a data em que valeu. Uma afirmação `Tentative` ou `Impression` continua assim por mais vezes que seja repetida; só ganha evidências. `Realizes` encerra uma intenção apenas quando a afirmação nova é `Exact` e traz data completa ("18 de junho de 2025"); nos demais casos só liga as duas.

A pasta `--state` guarda `provenance/<id do proprietário>/<provedor>.jsonl` (acréscimo apenas, com um `.sha256` ao lado) e `runs/` (ledger). Ela diz de onde cada afirmação veio e o que a manutenção fez com ela depois (`edit` e `revert` acrescentam o destino). `trace <id local>` mostra isso. **Essa pasta entra no backup junto com o banco**: com linhas importadas e sem o arquivo, a importação seguinte recusa aplicar, porque não saberia o que já foi importado.

### 3.2. Manutenção com `Aegis.MemoryAdmin`

`backend/tools/Aegis.MemoryAdmin` trabalha direto no PostgreSQL, com as operações de domínio, sem conversas simuladas e sem modelo. A conexão vem de `AEGIS_MEMORY_ADMIN_DATABASE`. Todo comando que grava só simula por padrão: roda tudo em uma transação, desfaz no fim e guarda a impressão digital das tabelas `memory_*`. `--apply` exige uma simulação da mesma entrada e recusa se algo mudou desde então; nesse caso, basta simular de novo.

| Comando | O que faz |
|---|---|
| `status` | Conta os registros e classifica cada execução anterior. |
| `edit <plano.json>` | Corrige, consolida, reclassifica, liga ou apaga. Apagar aqui é manutenção: não cria restrição de esquecimento. |
| `import <pasta> --provider <nome> --decisions <arquivo> [--only <arquivo>]` | Importa um lote. O que depende de decisão aparece na simulação e fica de fora até ser decidido. |
| `revert <execução>` | Desfaz uma execução inteira. Mantém o que foi feito depois dela e não traz de volta o que o proprietário esqueceu. |
| `recover` | Depois de uma queda, confere no próprio PostgreSQL se a transação foi confirmada e completa a proveniência. |
| `trace <id local>` | Mostra de qual conversa, mensagem e execução veio a afirmação. |
| `ask` | Faz perguntas à busca local, uma por linha em JSON na entrada padrão. Os textos só aparecem com `--show`. |
| `check [--show]` | Confere inconsistências entre afirmações ativas só lendo (transação somente leitura, sem modelo nem rede). Conta por tipo e lista ids; textos só com `--show`. Sai com 0 mesmo com achados. |

Entidades marcadas como `match_required` no lote pedem uma decisão cada (`new`, `hold`, o id local ou `ext:<outra>`): nome parecido não prova identidade.

Para outro lote no mesmo formato, repita `import` com a pasta e as decisões dele. O que já entrou é reconhecido pelos identificadores de origem, mesmo depois de corrigido, unido, renomeado ou esquecido.

**Papel do proprietário.** O nome dele no texto não prova participação. A ferramenta decide pela estrutura da frase e das relações; o que ela não consegue decidir entra sem ligação e aparece como `owner_undetermined`.

**Depois de gravar**, os workers normais projetam no Neo4j e geram os embeddings com o modelo configurado. Importar tem, portanto, o custo dos embeddings do lote.

### 3.3. Correção pela conversa

`memory_update` troca texto, pessoas, papéis, certeza, modo (fato ou plano), quem contou, condição e datas, sempre como versão nova da mesma linhagem.

- **Pessoas:** `people` traz a lista completa, e quem saiu perde o vínculo. Sem `people`, só muda de vínculo quem o texto novo identifica sem dúvida. Nome de duas pessoas devolve as candidatas e nada é gravado. Nomear alguém ligado como provável confirma o vínculo.
- **Datas:** data nova sem expressão nova apaga a expressão antiga ("março de 2027"), que descrevia outra data.
- **Plano:** `mode: intended` ou uma data nova reabre um plano encerrado.
- **Relações:** seguem para a versão nova só quando a frase é a mesma com os nomes trocados.
- **Retorno:** `changed`, `before` e `after` dizem o que mudou de fato. `related` lista memórias da mesma conversa que podem ter o mesmo erro, sem corrigi-las.
- **Leitura atrasada:** a mesma mensagem processada de novo não recria o texto nem o vínculo corrigido (`corrected_away`).

`memory_remember` aceita `mode` e `timeText`, para um plano entrar como plano.

**O que se faz aos poucos.** Uma leitura, um jogo, um curso, uma obra ou um tratamento tem uma única afirmação de andamento, que cresce com `revise` e guarda os marcos anteriores. O avanço conta mesmo quando vem dentro de uma pergunta. O que a assistente só sugeriu não entra como fato. Para isso o extrator pensa antes de responder (`Careful`) e tem ao menos 8.000 tokens de saída. Medido em 26/12/2026 com Haiku 5.5 em nove conversas inventadas: antes, o jogo gerava três frases soltas sem os marcos; depois, uma afirmação com todos eles, e as três conversas sem nada a guardar continuaram vazias. Cada mensagem levou no máximo 14 segundos, em segundo plano.

## 4. Relações e índices

`memory_relations` continua sendo gravada a partir das afirmações, só para as que são `Actual`, `Firm` e `Stated`. Ela alimenta o Neo4j e mantém a volta possível. A conversa recebe afirmações, nunca a relação solta. O Neo4j é comparado com a consulta por `memory_participants` antes de qualquer decisão sobre ele.

## 5. Intenções

Não há máquina de estados. Uma novidade aponta o efeito que teve sobre o que já se sabia:

| Efeito | Encerra a intenção |
|---|---|
| Refina, satisfaz a condição, realiza em parte, adia, aproxima | Não |
| Realiza, realiza por outro caminho, substitui, abandona | Sim, como versão nova |
| Contradiz | Não. O conflito fica visível |

Exemplo: "quero convidar quando ela voltar" e depois "ela me convidou para sábado". A segunda aproxima o objetivo e não realiza o convite. O encontro continua no futuro, com `Mode` `Intended`.

O código só aplica efeito sobre afirmação oferecida ao modelo e só encerra uma `Intended`.

O desfecho deixa de valer em dois casos: a afirmação que o contou foi esquecida, ou uma versão posterior do plano o reabriu. Mensagem antiga processada depois não encerra um plano que o proprietário já repetiu. "Realizado" nunca vem com o dia previsto nem com o dia em que foi contado: a data está no fato que realizou o plano.

Plano aberto cujo período previsto passou aparece como "a data passou e não há confirmação do que aconteceu". Continua na busca e em `OpenIntentionsAsync`. `FindIntentionOutcomesAsync` devolve o efeito que encerrou cada intenção, por linhagem: o mais recente vence, e `Postpones` só conta quando nada encerrou.

## 6. Busca

1. **Foco**, por código: entidades citadas na frase e, se faltar, nas falas recentes. Limite de palavra, sem tamanho mínimo.
2. **Candidatas**: afirmações dos participantes em foco e busca textual. A semântica entra quando o caminho permite e as anteriores não bastam.
3. **Aprofundar** por participantes em comum quando a pergunta pede e ainda há orçamento de tempo e de itens. O orçamento é configurável, e não um número fixo de ligações.
4. **O proprietário nunca é ponto de partida automático.** Para perguntas sobre ele, `memory_search` recebe esse alvo como parâmetro.
5. **Entrega**: cada linha traz texto, quem disse, certeza, período e se está desatualizada. Se faltar espaço, sai a linha inteira.
6. **Situação**: encontrado, não encontrado, falhou ou em conflito. O modelo recebe a diferença.

`memory_search` consulta a frase do proprietário e a reformulação do modelo e junta os resultados.

**Frase do tempo.** `MemoryTimePhrase` é a única fonte da frase de tempo: a linha que vai ao modelo (busca, recuperação automática, contexto observado) e a frase do mapa. Data prevista que passou não prova que aconteceu; o cabeçalho diz isso.

**Ordem das linhas.** Com um histórico longo, as afirmações mais recentes de alguém não são as que respondem à pergunta. Todas as afirmações da entidade em foco são comparadas com as palavras da pergunta, sem o nome dela, e as palavras raras pesam mais. Vêm primeiro as que respondem, depois as que a semântica achou, as que sustentam uma relação ativa ("quem é") e, por fim, as demais por data. A semântica roda no chat quando as afirmações com palavras em comum são menos que o limite. Uma única palavra em comum só conta quando aparece em poucas afirmações.

**Implementação com a chave ligada (`MemoryClaimRetriever`).** O foco vem de nomes e apelidos inteiros, sem tamanho mínimo; quando um nome casa entidades diferentes, todas entram e o status é `conflict`. A expansão por afirmações compartilhadas roda só enquanto houver menos itens que o limite, com orçamento de itens e de tempo, sem número fixo de saltos. O dono nunca abre a vizinhança. Sem o flag, o caminho antigo é usado sem alteração.

Medição da leitura local (PostgreSQL descartável, 200 consultas por tamanho, `MemoryClaimPerformanceTests` com `AEGIS_MEMORY_PERF=1`):

| Afirmações | Leitura p50 / p95 (ms) | Busca completa p50 / p95 (ms) |
|---|---|---|
| 100 | 103 / 117 | 203 / 222 |
| 1.000 | 105 / 117 | 233 / 251 |
| 10.000 | 106 / 116 | 411 / 443 |

A leitura não cresce com o tamanho até 10.000, então nenhum índice novo foi criado. O custo de ~100 ms é fixo por chamada e ainda não foi investigado.

**Não verificado nesta etapa:** a comparação com Neo4j (travessia versus `memory_participants`) não foi medida, então não há recomendação sobre o grafo. Os embeddings entram só como último degrau (abaixo), e a fusão de frase literal com reformulação é união ordenada por degrau, não RRF. A desambiguação de homônimos usa só o tipo da entidade. As mensagens excluídas do contexto não são filtradas na recuperação.

### Diferenças do contrato depois da integração (aprendizado e recuperação juntos)

- **Embedding como degrau final.** O contrato pedia embedding só quando a evidência local não bastasse. A recuperação agora o usa (`MemorySemanticSearch`, que já cai na busca lexical quando desligado) apenas quando o total local é menor que o limite e a leitura não é histórica (sem `knownAt`, sem `validAt`). Falha do embedding não derruba a busca. Motivo: o nome de uma entidade pode vir parcial ("o Vento" para "Projeto Vento") e só o texto da pergunta liga ao fato. A frequência fica em `memory.claims_semantic`.
- **Intenções futuras.** A busca textual e o carregamento por id escondiam registros com `ValidFrom` futuro. Registros `Intended` agora aparecem mesmo assim, como a decisão da etapa 2 já exigia para a leitura por entidade. Com a chave desligada nenhum registro `Intended` é criado, então nada muda.
- **Rótulo de relação.** O predicado da relação precisa ser MAIÚSCULAS_COM_SUBLINHADO sem acentos, e um rótulo livre do modelo ("faz hemodiálise em") derrubava a afirmação inteira. Agora os acentos são retirados e, se ainda assim o grafo não aceitar, só o rótulo cai (`relation_invalid`). A afirmação fica. Limite: predicados em outros alfabetos nunca viram relação.
- **Candidatos a entidade.** A seleção de candidatos do aprendizado só achava entidades pelo nome inteiro no texto. Passou a incluir também as entidades participantes das afirmações conhecidas já escolhidas. Sem isso, uma menção parcial criava uma entidade nova a cada mensagem. A seleção não reutiliza o recuperador: ela exclui nomes ambíguos (o modelo recebe só entidades inequívocas), o recuperador devolve ambos os homônimos para a pergunta.
- **Avaliação offline.** O executor lê `AEGIS_MEMORY_CLAIMS_ENABLED=true` e passa a usar o extrator roteirizado do contrato novo e o recuperador de afirmações. O roteiro usa o proprietário como participante `owner` e traduz os efeitos do gabarito para os do contrato. `AEGIS_MEMORY_EVAL_ONLY` agora filtra as histórias.

Resultado da avaliação roteirizada (64 perguntas, condição real; relatórios em `artifacts/memory-eval/stage2-off` e `stage2-on`): chave desligada 54/64 corretas, chave ligada 59/64, nenhuma pergunta pior com a chave ligada, zero violações de privacidade. A primeira rodada com a chave ligada teve 48/64 e 8 perguntas piores que a chave desligada. As causas, todas corrigidas: nome parcial sem busca por embedding, predicado com acento derrubando a afirmação, e entidades duplicadas por menção parcial. Duas diferenças eram do roteiro de teste (efeito e rótulo não traduzidos, proprietário fora dos participantes).

**Ainda não medido:** extração real (nenhum provedor foi chamado), custo, o efeito do prompt, Neo4j/Qdrant reais e a comparação com `memory_participants`. O índice vetorial offline usa embeddings de hash.

## 7. Voz

1. A leitura local, sem provedor externo, corre junto com a montagem do pedido.
2. Sem lembrança pertinente, nada muda.
3. Com lembrança, o pedido espera o aceite **positivo** e sai com ela.
4. A decisão tem três resultados: dirigida, alheia e **indisponível**. No terceiro, a conversa segue como hoje, sem lembrança automática nova. A fala fica em quarentena para o aprendizado até haver sinal de que era para a Aegis, como a continuação da conversa.
5. Sem juiz paralelo, em outro provedor, o próprio pedido principal decide. Nesse caminho a lembrança entra por `memory_search`, depois do aceite.

**Decisões de implementação (fase de aceite por voz)**

- Resultado do juiz: `VoiceDirectionOutcome` com `Directed`, `NotDirected` e `Unavailable`. `NotDirected` só com "IGNORAR" claro do juiz principal ou da segunda opinião. `Unavailable` quando nenhum dos dois dá veredito no prazo ou falha. Antes, a ausência de veredito virava `true`.
- Indisponível mantém a disponibilidade: a fala é aceita e respondida como antes. Ela não faz recuperação automática nova e não gera aprendizado enquanto estiver em quarentena.
- Sem juiz paralelo (outro provedor ou `AEGIS_VOICE_DIRECT_REPLY` desligado), o próprio pedido principal decide. Uma resposta sem chamada de descarte é uma decisão positiva e produz `Directed`, porque o modelo escolheu falar. Esse critério não depende de provedor.
- Quarentena: o turno aceito como `Unavailable` cria o job de extração no estado `Held` somente com `AEGIS_MEMORY_CLAIMS_ENABLED=true`. Com a chave desligada, o comportamento é o de hoje. Motivo: a quarentena muda o que a memória aprende em produção, onde a escrita automática já vem ligada; por isso segue a regra de "tudo novo desligado por padrão".
- Liberação: um turno aceito como `Directed` ou uma mensagem digitada (sempre `Directed`, porque não passa pelo juiz) libera os jobs `Held` da mesma conversa. Nenhum outro sinal libera. Sem sinal, a fala nunca ensina.
- Fala interrompida ainda sem veredito: continua sendo levada como contexto da resposta seguinte, como já era exigido pelos testes de interrupção. O job da mensagem resultante nasce `Held` somente com `AEGIS_MEMORY_CLAIMS_ENABLED=true`, porque a fala descartada não pode ensinar; com a chave desligada, o comportamento é o de hoje. Fala já julgada `NotDirected` continua fora do pedido.
- Esquecimento com a chave ligada: `memory_forget` também suspende os jobs não processados (`Held`, `Pending`, `Processing`) criados até o momento do esquecimento, em qualquer conversa. Com a chave desligada, nada muda. Limite: um esquecimento sem memória observada não chega a esse código e não suspende os jobs; isso precisa ser resolvido antes de ligar a chave.
- Migration `20261224000000_HeldMemoryExtractionJobs`: somente amplia a restrição `CK_memory_extraction_status` com `Held`. Não cria coluna nem altera dados. Desfazer converte `Held` em `Suppressed`, nunca em `Pending`.
- Recuperação automática no mãos livres (com `AEGIS_MEMORY_CLAIMS_ENABLED`): a leitura local de afirmações corre com prazo de 250 ms (`LocalRecallTimeoutMs`), sem embedding. Sem lembrança, o pedido segue sem espera. Com lembrança, o pedido espera o juiz e leva as linhas só em `Directed`; `Unavailable` e `NotDirected` não as enviam. Sem juiz paralelo, nada é acrescentado; o aquecimento não tem memória. Linhas ficam só no pedido do turno, sem persistência.

**Inspeção das entradas enviadas a modelos (§7.2, sem exclusões ainda)**

Cada envio de texto da conversa, com arquivo e linha do ponto de chamada:

- Principal, pedido e rodadas: `ChatService.cs:757` (histórico, pedido atual, estado pendente, contexto de memória); `AegisToolLoop.cs:79` e `:264` (rodadas, inclusive ferramentas).
- Memória automática e observada: `ChatService.cs:752` (pedido atual para busca híbrida) e `:754` (contexto observado da conversa).
- Juiz de direção: `ChatService.cs:220` → `VoiceDirectionGate.cs:37` (`GateInput`: até 6 mensagens da conversa, 400 caracteres cada, e a fala atual) e `:63`.
- Segunda opinião: `VoiceDirectionSecondOpinion.cs:24` (mesma entrada do juiz).
- Classificador de interrupção: `VoiceInterruptionDecision.cs:150` (fala atual, pedido anterior, resposta anterior, posição de reprodução; até 1800 caracteres cada). Chamado também por `VoiceController.cs:52`.
- Extrator: `OpenAiMemoryExtractionClient.cs:66` (mensagem alvo, até 6 mensagens recentes, memórias e relações existentes).
- Embeddings: `MemorySemanticSearch.cs:42` (consulta: pedido atual ou `memory_search`) e `MemorySemanticProjectionProcessor.cs:37` (conteúdo da memória).
- Títulos: `ChatService.cs:947` (primeira mensagem do usuário e primeira resposta) → `OpenAiTitleGenerator.cs:34`.
- Pesquisa em segundo plano: `ResearchWorker.cs:114` (brief, instruções do proprietário, anexos).
- Sentinelas: `SentinelDigestWriter.cs:61` (resumos), `SentinelNotificationPreview.cs:134` (resumo), `SentinelEvaluator.cs:231` (observação, histórico, contexto pessoal de `SentinelPersonalContext.cs:37-60`), `TechnologyNewsSelector.cs:86` (interesses, artigos, anteriores).
- Lembretes proativos: `ProactiveMessageGenerator.cs:35` (até 2000 caracteres de cada mensagem da conversa de origem).
- Aquecimento: `VoiceTurnWarmer.cs:17` (prompt sem histórico e com "."); `AegisToolLoop.cs:558` → `AnthropicMessagesClient.cs:63` (mesmo payload, `max_tokens` zero).

Proposta de ponto único: um decorador de egresso aplicado nos três transportes (`IAegisModelClient`, `AuxiliaryModelClient.SendAsync` e `OpenAiMemoryEmbeddingClient`). Cada envio declara uma finalidade obrigatória, e o decorador aplica as exclusões dessa finalidade antes do transporte. Os testes inspecionam as entradas que o decorador recebe, com dados sintéticos.


## 8. Esquecimento e restrições

Esquecer apaga o conteúdo da afirmação e de todas as versões. Ficam identificadores, datas e o motivo.

No momento do pedido, enquanto o conteúdo ainda existe, o código procura nas conversas as mensagens que o repetem e guarda só os identificadores em `memory_context_exclusions`. Essas mensagens continuam visíveis ao proprietário e deixam de ir ao modelo principal, ao juiz, à segunda opinião, ao extrator, aos embeddings e aos resumos.

O limite de esquecimento guarda as entidades envolvidas e a data. Uma mensagem anterior a ela não ensina de novo sobre esse conjunto de participantes, mesmo que nunca tenha sido processada. Uma declaração nova ensina, salvo com "não aprender".

**Limite conhecido:** em um reprocessamento histórico, um fato antigo e independente sobre a mesma pessoa também fica de fora e precisa de revisão manual. Cópias de segurança anteriores ainda contêm o texto. Uma restauração reaplica as restrições antes de liberar a leitura.

Unir entidades soma as restrições. Separar mantém nas duas até o proprietário decidir.

**Implementação (esquecer e restringir por conversa, só com a chave ligada):** `memory_forget_entity` resolve uma entidade; nome ambíguo devolve só nome, tipo e contagem e nada muda. O primeiro passo informa o alcance (afirmações, ligações, afirmações compartilhadas) e uma confirmação presa à entidade e ao conjunto; só a executa uma mensagem do proprietário posterior ao preparo e o conjunto idêntico, senão recalcula e pergunta de novo. Executar apaga as afirmações e todas as versões, esquece as ligações, grava o limite e as exclusões e suspende os jobs de extração pendentes. `memory_restrict_entity` aplica `do_not_learn` e `do_not_mention` e os levanta; a recuperação automática respeita `do_not_mention`, a pergunta direta continua respondida. Mensagens excluídas também saem do juiz, da segunda opinião, do classificador de interrupção e do título.
**Fora desta entrega:** avisos proativos de memória ainda não existem, então `do_not_mention` não tem onde atuar neles; resumos de Sentinel, pesquisa em segundo plano e mensagens proativas não passam pelo filtro de exclusões; o §9 (atividade herdada por mensagem proativa) não foi verificado. A chave da confirmação vive na memória do processo: reiniciar a API obriga a perguntar de novo.

## 9. Indicador

Um evento só nasce de mudança real no banco. Reforço, repetição e reenvio não geram "Guardou". Mensagem proativa não herda a atividade do turno de origem.

## 10. Volta

Desligar a chave volta à leitura e ao extrator antigos sobre a mesma tabela. O texto continua com a ressalva, os esquecidos não têm conteúdo a ressuscitar e os campos novos ficam guardados. O extrator antigo não pode editar afirmações com `Basis` preenchida, só criar novas.

## 11. Verificação

- Testes determinísticos primeiro, com os casos de controle das falhas reproduzidas.
- Orçamento pago do rework: US$ 2 no total, com registro de cada gasto.
- Cenários classificados antes de rodar: memória indispensável, complementar, irrelevante, enganosa e evidência insuficiente.
- Histórias contrafactuais: a mesma história com um só dado trocado, e a mesma pergunta.
- Contagem separada: esperadas, propostas, aceitas, persistidas, integralmente corretas e indevidas.

## Medição da lembrança local da voz (s6, sem mudança na recuperação)
Máquina: Linux kernel 6.12, PostgreSQL 16 e SDK .NET 8 em contêineres descartáveis (3 CPUs, 4 GB, com outros testes na mesma máquina); dados inventados: 856 entidades (25 homônimas, cerca de 120 apelidos), 1.500 memórias, 4.062 participantes, sem relações. Medição opt-in com AEGIS_MEMORY_VOICE_PERF=1, em conexão com pool, como na produção.
Voz local sem limite, 200 chamadas após aquecimento: p50 47 ms, p95 88 ms, máximo 111 ms, 14 consultas por chamada, nenhuma passaria de 250 ms. Primeira chamada após iniciar: cerca de 1.000 ms e 22 consultas (única que estoura; a voz a descarta e segue sem lembrança). Listar os nomes: p50 5 ms. Busca de nomes do memory_remember: p50 8 ms, máximo 11 ms.
Esquecer (alcance, caminho explícito, fora da voz): p50 955 ms, máximo 1.159 ms. Uma primeira rodada sem pool deu 500 ms de p50 só porque cada consulta abria uma conexão nova; foi artefato do banco de teste, não da recuperação.
Nada foi alterado na recuperação: o p95 está abaixo de 100 ms e nenhuma chamada além da primeira passa de 250 ms. Ao iniciar, o servidor faz uma busca local e descarta o resultado (`WarmRecallAsync`): a primeira chamada caiu de 994 para 143 ms na mesma medição. Pendente: medir o alcance do esquecimento se ele passar a ser usado fora do pedido explícito.
