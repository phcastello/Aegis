# Proatividade (v0.10.0, etapas 3 e 4)

O objetivo é a Aegis avisar do que importa sem ninguém pedir, e aprender o que não interessa pela conversa.

Exemplo de aceite (dados inventados): ela sabe que a proprietária está no último ano de Enfermagem. Por conta própria, pensa que pode haver uma prova obrigatória, procura a regra no site oficial, confere se vale para o caso e avisa do prazo. Se não valer, fica em silêncio e guarda o motivo.

## 1. Lições sobre avisos

O proprietário corrige falando: "isso é spam, não me avise mais disso", "esse tipo de aviso foi ótimo". Não há joinha obrigatório.

- A lição fica na tabela `notice_lessons`, separada da memória comum: texto curto nas palavras dele, a fonte (ou todas), a mensagem de origem e a data. Pode ser listada e apagada pela conversa.
- Entra em toda decisão de aviso. Nunca entra em conversa comum: o chat só a vê pela ferramenta, quando o assunto é aviso.
- A frase que só ensina sobre avisos não vira memória comum.
- A lição orienta o modelo. Ela não cria regra de código por palavra, remetente ou assunto.

## 2. Contexto pessoal nos avisos

As memórias comuns entram em todas as decisões de aviso que passam por modelo, pela busca nova (`MemoryClaimRetriever`), com autoria, dúvida e período. "Não puxa mais esse assunto" vale aqui.

## 3. Iniciativa

Uma fonte de Sentinel, `initiative`, uma rodada por dia. Três passos, com separação de dados por estrutura:

1. **Pensar.** Um modelo sem ferramentas lê memórias vigentes, planos em aberto, lembretes e compromissos próximos, as lições e os assuntos já investigados. Devolve até duas perguntas que valem pesquisa, cada uma com o motivo e as memórias que a sustentam, ou nenhuma.
   A rodada cabe em 40 mil caracteres: lembretes (até 12 mil), depois o que está perto no tempo (últimos 30 dias ou próximos 60, até 15 mil) e, com o resto, uma fatia de todas as outras memórias que anda a cada dia, agrupada por pessoa principal e com os planos abertos primeiro. Onde a fatia parou fica no cursor, junto do livro de assuntos; cursor antigo (só a lista) continua valendo. Com 1.500 memórias de cerca de 140 caracteres, todas passam em até 10 rodadas.
   O juiz não recebe o bloco inteiro: recebe as memórias que sustentam o assunto e o que a busca nova encontra para ele e a pergunta (até 6 mil caracteres).
2. **Investigar.** O pesquisador das tarefas programadas recebe **só a pergunta pública**. Nenhum dado pessoal vai para a busca. O código recusa pergunta que contenha nome completo de pessoa conhecida, ou um primeiro nome conhecido escrito com inicial maiúscula (também no início da frase; interrogativas e artigos como "Qual" ou "Como" nunca contam como nome), e-mail, telefone (com DDD, código de país, `98765-4321`, `11987654321` ou `+351 912 345 678`), CEP (com a palavra CEP ou qualquer sequência de oito dígitos), CPF, CNPJ, número de cartão e endereço (rua, avenida e similares seguidos de número, inclusive `número 120` ou `n. 120`). Na dúvida, recusa. Leis, resoluções, versões, anos, intervalos de anos como `2019-2026`, datas, preços e nomes de lugares públicos não são recusados. Pessoas são as entidades de tipo vazio, `pessoa`, `pessoas`, `person` ou `people`; `personagem` não conta.
3. **Julgar.** Um modelo sem ferramentas cruza o que foi achado com o contexto pessoal: vale para ele? ele já sabe? muda algo que ele faria agora? Avisa em até 400 caracteres, dizendo por que pensou nisso e a fonte, ou fica em silêncio com motivo.

O registro dos assuntos (pergunta, resultado, motivo e quando rever) fica no cursor da fonte. Um assunto não volta antes da data de revisão. `sentinel_history` explica por que avisou ou calou.

Cada rodada grava um motivo. Silêncio normal não avisa e não gera alarme; falha técnica é repetida na própria rodada e, depois de três dias seguidos com falha, gera um único aviso na conversa, que só se repete depois de a etapa que falhou voltar a funcionar e falhar de novo.

| Motivo | Tipo | O que acontece |
| --- | --- | --- |
| `nothing_to_ask` | Normal | O modelo não viu assunto que valha pesquisa. Volta amanhã. |
| `no_new_subject` | Normal | Os assuntos da rodada já foram investigados e ainda não chegou a data de revisão. |
| `daily_limit_reached` | Normal | O limite diário de avisos do Sentinel foi atingido. Na iniciativa, os avisos contam pelo dia UTC da rodada que os encontrou, não pela hora em que foram salvos; a rodada do dia seguinte roda normalmente. |
| `contains_email`, `contains_phone`, `contains_postal_code`, `contains_document_number`, `contains_street_number`, `contains_person_name` | Normal (proteção) | A pergunta não vai para a busca. Fica no registro como recusada e o assunto pode voltar em outra rodada. |
| `nothing_found` | Normal | A pesquisa não trouxe fonte com link. O assunto é revisto na data indicada pelo modelo. |
| Motivo do juiz, como `not_relevant` ou `already_known` | Normal | O juiz decidiu que não vale avisar agora. O assunto espera a data de revisão. |
| `reason_invalid` | Normal, registrado | O juiz devolveu um motivo ilegível. Conta como silêncio; o assunto espera a revisão. |
| `text_invalid` | Normal, registrado | O aviso veio vazio, longo demais ou com caractere de controle. É descartado; o assunto espera a revisão. |
| `research_failed` | Falha | Uma pesquisa falhou mesmo após nova tentativa. A mesma pergunta pode ser tentada de novo no mesmo dia; a rodada é repetida em 1 hora, até três vezes por dia. |
| `model_output_invalid` | Falha | O modelo respondeu algo que não é JSON válido. Repetida em 1 hora, até três vezes por dia. A posição da fatia avança, para que uma fatia ruim não trave a rotação. |
| `evaluation_timeout` | Falha | A rodada passou do limite próprio da iniciativa, 30 segundos antes dos 6 minutos da concessão, para que um aviso já encontrado seja salvo e o cursor gravado. Repetida em 1 hora, até três vezes por dia. Nova pergunta só começa nos 3 primeiros minutos. |
| `evaluation_failed` | Falha | Erro interno na rodada. Repetida em 1 hora, até três vezes por dia. |
| `memory_read_failed` | Falha | Não foi possível ler as memórias ou as lições. Repetida em 1 hora, até três vezes por dia. |

Três dias seguidos com falha geram uma mensagem na conversa com o motivo da última falha. A sequência termina só quando a etapa que falhou volta a funcionar: pensar (o modelo respondeu), pesquisar (uma pesquisa concluída) ou julgar (um veredito concluído). Uma rodada que não chega a essa etapa, como uma sem perguntas ou com assunto já investigado, mantém a sequência: os dias continuam contando, o aviso de três dias sai uma única vez mesmo nessa rodada e `sentinel_history` continua mostrando a falha. A sequência mantida não acrescenta rodadas: a repetição vem só depois de uma falha, em 1 hora, no máximo três vezes por dia, então a sequência soma no máximo três rodadas extras por dia. Fora disso, nenhuma falha técnica aparece na conversa.

`sentinel_history` traz o bloco `initiative`: os dez assuntos mais recentes com data, resultado e motivo em linguagem simples, a próxima rodada, quanto da memória já passou pela rotação neste ciclo (`covered` de `pool`) e a falha atual, se houver. Em uma rodada, a iniciativa tem 6 minutos e a concessão do Sentinel dura 9 minutos.

Ela não envia mensagem, não compra, não cria compromisso e não entra em conta. Só pesquisa e avisa.

## 4. Referências

- [ChatGPT Pulse](https://openai.com/index/introducing-chatgpt-pulse/): pesquisa a partir de memória, histórico e retorno direto da pessoa.
- [Claude Duet, segundo o 9to5Mac](https://9to5mac.com/2026/10/21/anthropic-takes-on-chatgpt-dots-and-meta-muse-with-claude-duet/): usa a mesma memória do chat, avisa quando algo precisa da pessoa e pede permissão antes de agir.
- Limite: a página oficial dos dots recusou a leitura automática; não foi usada como fonte.
