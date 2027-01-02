# Conjunto de avaliação dos Sentinels

Casos sintéticos para medir como o modelo real decide entre **avisar** e **silêncio** em cada Sentinel que usa modelo.
Todo dado é fictício: pessoas, empresas, endereços e valores. Nenhum dado do proprietário.

## Arquivos

Um arquivo `.jsonl` por Sentinel, uma linha JSON por caso:

| Arquivo | Casos | Caminho real de produção |
|---|---|---|
| `gmail_geral.jsonl` | 30 | `SentinelEvaluator.AssessGeneralAsync` |
| `gmail_contas_encomendas.jsonl` | 10 | `SentinelEvaluator.AssessAsync` (objetivo de contas e encomendas) |
| `noticias.jsonl` | 15 | `TechnologyNewsSelector.SelectAsync` |
| `github.jsonl` | 8 | `SentinelEvaluator.AssessNotificationAsync` |
| `agenda.jsonl` | 8 | `SentinelEvaluator.AssessCalendarAsync` |
| `tarefas.jsonl` | 10 | `SentinelTaskResearcher.ResearchAsync` (leitor de página fixo, sem busca na web) |
| `chat.jsonl` | 10 | Caminho de resposta do chat (`AegisToolLoop`) |
| `juncao.jsonl` | 8 | `SentinelDigestWriter.WriteAsync` (junção de avisos) |

Total: 99 casos.

## Formato

Cada linha tem estes campos:

- `id`: identificador único em todos os arquivos, por exemplo `gmail-geral-017`.
- `sentinel`: nome do arquivo sem a extensão.
- `entrada`: a entrada sintética, na forma que o avaliador real recebe. Os nomes dos campos seguem as propriedades C# em camelCase (`objective`, `observation`, `history`, `personalContext`, `waitedMinutes`, `interests`, `articles`, `previous`, `recent`, `pages`, `pergunta`, `marcadores`, `resumos`).
- `esperado`: `avisar` ou `silencio`. Para a junção, `avisar` quer dizer que alguma frase junta dois ou mais avisos. Para o chat, `avisar` quer dizer que a resposta deve trazer uma ressalva, e `silencio` quer dizer que a resposta não deve trazer comentário extra.
- `motivo`: por que essa decisão é a correta, em um código curto.
- `tags`: marcadores de tipo, entre eles `ja-sabe`, `quase-duplicata`, `urgencia`, `ruido`, `espera`, `afirmacao-de-parte`, `ressalva`, `ct-11`.

## Como validar

`backend/tests/Aegis.Application.Tests/EvalCasesTests.cs` confere cada linha: JSON válido, campos obrigatórios, `esperado` permitido, `id` único, `sentinel` igual ao nome do arquivo e a contagem por arquivo. Roda sem modelo.

A execução com o modelo real fica fora do repositório: `artifacts/live-eval/run-eval.sh`. Ela só roda com a chave do proprietário, que o coordenador fornece.

## Rodada de 2026-12-24

- `licoes.jsonl` (13 casos): pares em que só a lição do proprietário ou uma memória muda. Usa os campos `lessons` e `personalContext`.
- Os outros conjuntos rodaram com oito memórias sem relação misturadas em cada caso. Resultado: 83 de 90, contra 80 na primeira rodada; `licoes`, 13 de 13. O conjunto `chat` não foi repetido.
- A rodada achou dois defeitos nas tarefas, já corrigidos: o fato verificado se perdia quando o nome da fonte tinha parênteses, e o cancelamento do que era acompanhado não gerava aviso.
- Casos que ainda divergem do gabarito e são questão de critério: `agenda-005`, `noticias-005`, `noticias-008`, `juncao-004`, `juncao-009` e `tarefas-004`.
