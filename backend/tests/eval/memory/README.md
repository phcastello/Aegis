# Avaliação de memória (rework v0.10.0)

Harness offline e sem custo para medir, etapa por etapa, onde uma história se perde entre a mensagem e a resposta em uma conversa nova. Roda o caminho real do código: ingestão, extração, persistência, projeção, busca, contexto e resposta. Só os modelos (extrator, respondedor, embeddings) e o índice vetorial são substituídos. Todo dado é fictício.

## Arquivos

| Arquivo | Conteúdo |
|---|---|
| `Dataset.cs` | Formato das histórias, carregamento e funções de comparação de texto |
| `Models.cs` | Medidor de custo com parada, respondedores (teste e ao vivo), extrator de teste e gravador de chamadas |
| `Index.cs` | Índice vetorial exato em memória (no lugar do Qdrant), embedding de teste, relógio controlado e falhas plantadas |
| `Runner.cs` | Roda uma história nas condições e grava as linhas de resultado |
| `MemoryEvalTests.cs` | Testes opt-in: validação do conjunto, história limpa, falhas plantadas por etapa e rodada completa |
| `report.mjs` | Relatório: tabelas por condição e etapa, efeito da memória, custo e lado a lado (`--side`) |
| `prices.json` | Tabela de preços por milhão de tokens. Preço `null` recusa a chamada paga |
| `data/dev.jsonl` | 24 histórias de desenvolvimento (convertidas de `corpus.json`, com classificação) |
| `data/counterfactual.jsonl` | 5 grupos de contrafactuais, 3 versões cada: muda um dado, a pergunta é a mesma |
| `data/long.jsonl` | 6 histórias longas, em semanas e conversas, com voz e texto, correções, planos e homônimos |
| `data/intentions.jsonl` | Ciclo de intenções: refinada, condição cumprida, adiada, parcial, feita por outro caminho, abandonada (6 domínios) |
| `data/stress.jsonl` | Conjunto `stress`: homônimos e nomes curtos, reforço parafraseado, plano cancelado, mensagem antiga atrasada, pronome pendente, data vaga, relato sem fonte, esquecimento com versões antigas, mensagem repetida com knownAt, correção pela ferramenta, memória grande (300 e 2.000 afirmações de fundo) |
| `gen/gen_data.py` | Gera as histórias trocadas e o conjunto `stress` (`python3 -I gen/gen_data.py data`). Todo nome é inventado |

## Formato

Uma história por linha (`.jsonl`): `id`, `set` (`dev`, `counterfactual`, `long`, `intention`, `control`), `domain`, `variant`, `group`, `ents` (chave para nome canônico), `msgs` (ordem, conversa, `ch` text ou voice, instante, texto), `claims` (gabarito: operação, referência à afirmação antiga, relações `[sujeito, predicado, objeto]`, modo, certeza, base, quem disse, validade) e `qs` (pergunta, conversa, classe, afirmações necessárias, entidades da resposta, entidades proibidas, se a resposta é "não sei"). `forgetAt` e `mustNotSend` existem para a verificação de privacidade, mas o esquecimento ainda não é executado pelo harness (ver "Não verificado").

Classes de cenário: `indispensavel`, `complementar`, `irrelevante`, `enganosa`, `insuficiente`. Elas são fixadas antes de rodar.

## Condições

- `real`: contexto gerado pelo pipeline (busca, contexto e resposta reais).
- `off`: memória desligada, sem contexto.
- `hand`: contexto correto entregue à mão (as afirmações do gabarito).

Cada linha de resultado traz a primeira etapa que falhou: `interpretacao` (não proposta, ou direção/identidade errada), `validacao` (proposta e rejeitada), `projecao` (persistida, não indexada), `busca` (indexada, não devolvida), `contexto` (devolvida, sem o conteúdo no texto entregue), `resposta` (contexto correto, resposta errada) e `sem-memoria` (condição `off` com resposta errada). A correção da resposta é por código: conjunto de entidades igual ao gabarito, sem entidade proibida, e "não sei" quando o gabarito diz que não há informação. Pergunta sem entidade gabarito vai para leitura humana (`human: true`).

Afirmações são contadas em: esperadas, propostas, persistidas, integralmente corretas pelo código (identidade, direção e validade) e extras indevidas. Significado e atribuição não são decididos pelo código; ficam para revisão humana.

## Como rodar

Opt-in: sem `AEGIS_MEMORY_EVAL=1` os testes são pulados. Precisa de um PostgreSQL descartável em `AEGIS_MEMORY_TEST_DATABASE`. O script `backend/tests/eval/memory/run.sh <nome-da-rodada> [filtro]` sobe esse PostgreSQL e o SDK em contêineres próprios (`aegis-eval-*`), roda `dotnet test` com filtro `FullyQualifiedName~MemoryEval` e grava a saída em `$EVAL_OUT/<nome-da-rodada>` (padrão `~/aegis-memory-eval`); `EVAL_ONLY` limita as histórias e `run.sh --cleanup` remove os contêineres. `AEGIS_MEMORY_CLAIMS_ENABLED=true` liga o contrato de afirmações (extrator de teste, ingestão, recuperação e ferramentas `memory_search`, `memory_forget` e `memory_update` do dono). Sem a variável, o caminho antigo. Variáveis:

| Variável | Padrão | Uso |
|---|---|---|
| `AEGIS_MEMORY_EVAL` | (vazio) | `1` liga os testes |
| `AEGIS_MEMORY_EVAL_MODE` | `scripted` | `live` chama provedores (só o coordenador) |
| `AEGIS_MEMORY_EVAL_MODALITY` | `text` | `text`, `voice` ou `both` |
| `AEGIS_MEMORY_EVAL_SAME_MODEL` | `0` | `1` usa o mesmo modelo nas duas modalidades |
| `AEGIS_MEMORY_EVAL_MODEL_TEXT` | `claude-opus-5-6` | modelo de resposta no texto |
| `AEGIS_MEMORY_EVAL_MODEL_VOICE` | `claude-sonnet-5-6` | modelo de resposta na voz |
| `AEGIS_MEMORY_EVAL_EXTRACTOR_MODEL` | `gpt-6-luna` | extrator ao vivo |
| `AEGIS_MEMORY_EVAL_EMBEDDING_MODEL` | `text-embedding-3-large` | embeddings ao vivo |
| `AEGIS_MEMORY_EVAL_ANTHROPIC_KEY` / `AEGIS_MEMORY_EVAL_OPENAI_KEY` | (vazio) | chaves, só em `live` |
| `AEGIS_MEMORY_EVAL_BUDGET_USD` | `2` | limite total; a chamada é recusada antes de passar dele |
| `AEGIS_MEMORY_EVAL_OUT` | pasta temporária | onde gravar `results.jsonl` e `calls.jsonl` |

Depois, o relatório:

    node backend/tests/eval/memory/report.mjs <pasta-de-saida> --side

Os dados são públicos e fictícios, mas as saídas (`calls.jsonl` tem a entrada exata enviada a cada componente) ficam fora do repositório. Não grave saídas dentro da árvore versionada.

## Custo

Modelo de teste: custo zero, tokens estimados em quatro caracteres por token. Ao vivo: custo pelo uso informado pela API e pela tabela `prices.json`. Antes de cada chamada, o pior caso (saída no limite) é somado ao total e a chamada é recusada se passar do orçamento. Preço ausente recusa a chamada paga.

## Como o harness evita ser complacente
- O respondedor de teste lê só a pergunta e o contexto entregue. Ele não recebe o gabarito (o teste `ScriptedAnswererNeverReadsTheGoldAnswer` prova isso). É um procedimento lexical: escolhe as linhas do contexto que citam entidades e têm mais palavras em comum com a pergunta. Não compreende sentido.
- Perguntas sem entidade gabarito (leitura humana) saem do acerto: `correct` é `null`, etapa `humana`.
- O extrator de teste devolve a paráfrase do roteiro (`wording`), nomes parciais ou apelidos (`mentions`), pronomes (`pron`) e erros (`spur`, propostas sem gabarito que entram como indevidas).
- Efeitos: o nome em português vira o enum do domínio (`EffectName`); nome desconhecido falha. Por história, o relatório mostra efeitos esperados e aplicados (linhas em `MemoryClaimLinks`).
- Estado final: cada afirmação pode declarar se deve estar vigente no fim (`current`). A verificação lê o banco, não a resposta.
- Esquecimento e correção: a história pede `memory_search` seguido de `memory_forget` (ou `memory_update`) no caminho real das ferramentas, com observação registrada (`MemoryActivityStore`). O contexto e a entrada de cada componente (extrator, respondedor, embedding) são inspecionados por `Leaks`.

## Não verificado
- Modelos reais: a medição ao vivo (`AEGIS_MEMORY_EVAL_MODE=live`) não foi feita nesta rodada; a condição com o respondedor lexical não mede compreensão.
- Voz: o juiz de teste é fixo (sempre dirigida). A fila de aceite, a quarentena e a versão ao vivo do juiz não estão ligadas. A voz só troca o modelo e o rótulo da modalidade.
- Embedding de teste capta só sobreposição de palavras, não sinônimos. A medição ao vivo usa o embedding real, com limiares padrão.
- Atribuição e significado não são decididos pelo código. Os campos de modo, certeza e base só são comparados quando o pipeline os grava.
- Os conjuntos de reserva e de aceite não são escritos aqui; outro autor os escreve.
- Achados de produção (não alterados aqui): `MemoryAutomaticIngestionService.MentionSupported` descarta relações cujas entidades não aparecem na mensagem atual, inclusive o proprietário, que nunca aparece no texto. Esse método também tem casos fixos (um nome próprio e palavras de primeira pessoa), o que a regra de não tratar casos específicos proíbe. O relatório atribui essas perdas à etapa `validacao`.
- O conjunto `control` (`ctl-padaria-confeitaria`) tem as entidades nomeadas nas próprias mensagens; é a história usada para o caso que passa e para os erros plantados.
- O catálogo de frases literais do código não foi auditado por inteiro; só o caso `equipment-01` (com "pensando em comprar") foi reescrito.
- Os preços em `prices.json` estão vazios. Nenhuma chamada ao vivo foi feita.
- O histórico do git ainda contém as histórias trocadas (entraram por volta do commit 50304506); a troca está em commit novo, sem reescrever a branch.
