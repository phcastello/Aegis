# Agente delegado: como evitar o "vou pesquisar" repetido sem perder tempo (estudo)

Pedido: estudar um modelo rápido que chama um agente com mais raciocínio só quando precisa, e fazer a chamada direto quando não precisa. Objetivo: menos anúncios repetidos ("vou pesquisar", "vou conferir") e sem perder latência.

Base: código em `backend/src` no HEAD `ded1afa`, sem alterar nada, sem chamar API de modelo. Os números de latência vêm de medições feitas hoje (21/12/2026) com o probe ao vivo, em amostra pequena. Nada disto foi testado com a Aegis em produção.

## 1. O problema

- Em chat, o modelo escreve uma frase antes de cada ferramenta. Com três pesquisas, o dono lê três "vou pesquisar".
- Essas frases são mostradas e guardadas na resposta, e atrasam a fala por voz.
- Pedir "fale uma vez só" no prompt ajuda pouco: o modelo continua escrevendo texto entre as chamadas.
- Hoje, com o modo de pensamento adaptativo do 5.6, a narração visível quase sumiu. O problema que sobrou é outro: o silêncio até a primeira palavra (ver seção 3).

## 2. Como a Aegis faz hoje

Premissa: este mapa assume `AEGIS_AI_PROVIDER=anthropic`. O padrão do código é OpenAI (`AiProviderOptions.cs:12`); a configuração de produção não foi lida.

- Um modelo e um esforço para chat, voz e pesquisa, no padrão do código: `claude-sonnet-5-5` com `low` (`AiProviderOptions.cs:20-22`, variáveis em `DependencyInjection.cs:111-114`). Não há seletor por conversa.
- Já existe delegação de pesquisa: `delegate_web_research` (`ResearchDelegation.cs:10-22`). Recebe `intent` (frase para falar agora) e `brief` (pedido completo). Há também `delegate_python` e `delegate_video_analysis` (`ResearchDelegation.cs:12-14, 24-36`). Os três vão para trabalho em segundo plano (`ResearchWorker.cs`, `ResearchJobStore.cs`), com prazo de 3 minutos e o mesmo modelo do chat.
- A delegação não se repete: a chamada precisa ser a única da rodada (`ResearchDelegation.cs:64-68`), o loop termina depois dela (`AegisToolLoop.cs:348-373`) e ela só é oferecida antes de a pesquisa ser liberada (`AegisToolLoop.cs:567-571`).
- Antes da pesquisa há um portão, `request_web_search` (`AegisToolLoop.cs:30-40`). Em voz, ou quando a delegação está disponível, ele é oferecido em cada rodada até a pesquisa ser liberada. Cada rodada extra é uma nova chance de texto antes da ferramenta.
- Status de ferramenta já existe ponta a ponta: "Pesquisando na web…" e "Busca concluída" (`AnthropicStream.cs:78-80`; `AegisToolLoop.cs:268-269, 489, 501`; `ChatService.cs:276-278`; `ChatView.vue:967-969`). Os jobs delegados informam a fase por `ResearchProgress` e `ResearchJobStore.ReportAsync`.
- Modo direto ou em buffer (voz): o texto de cada rodada fica em buffer (`AegisToolLoop.cs:252`, `:287-313`). Fora do modo direto, só o texto da rodada final, sem ferramentas, é falado (`:424-451`). No modo direto, trechos marcados são falados na hora.
- Voz: o app espera o resultado final pelo endpoint de fala (`ResearchJobsController.cs:41-64`). É aí que está o silêncio.
- Chat sem buffer: o texto é transmitido à medida que chega (`AegisToolLoop.cs:287-298`). Dois caminhos geram o anúncio duplicado:
  1. Texto escrito antes de uma ferramenta, em rodada anterior ou na mesma rodada, já é transmitido ao chat (`:287-298`).
  2. Ao delegar, a frase `intent` é anexada depois desse texto como `"\n\n" + intent` (`:365`). Resultado possível: "Vou pesquisar." seguido de "Vou pesquisar X.".
- No worker, `content.Append(chunk.Content)` (`ResearchWorker.cs:117`) junta o texto de todas as rodadas do próprio loop. Se houver narração entre ferramentas, ela entra na resposta delegada.
- Em `AnthropicPayload.cs:158-164`, o campo `thinking` só é enviado com esforço `low`, `medium` ou `high`, e só para `claude-sonnet-5-5` (`between_tools`) e `claude-haiku-5-5` (`disabled`). Com `xhigh` ou `max`, nenhum campo `thinking` é enviado, em nenhum modelo. Não há regra para os modelos 5.6 hoje.

## 3. Dados de hoje (21/12/2026)

Medições com o probe ao vivo, que roda o loop real de ferramentas em contêiner dotnet de teste descartável. Uma execução por pergunta. Amostra pequena: servem de orientação, não de prova.

Com raciocínio adaptativo no 5.6, a narração visível ("Vou pesquisar", "Vou conferir") não apareceu. O primeiro texto visível chegou só no fim.

Tempo até a primeira palavra visível:

| Pergunta | Opus 5.6 high | Sonnet 5.6 low |
| --- | --- | --- |
| "Posso entrar no show com bebida?" (busca e leitura de páginas) | 29,4 s | 10,8 s |
| "Nine Sols está em promoção?" | 15,0 s | 7,0 s |
| "Capital da Austrália" | 1,0 s | 0,5 s |

Direta na API, sem ferramentas, 10 perguntas por modelo, mediana até a primeira palavra: Sonnet 5.5 com raciocínio desligado 0,94 s; Sonnet 5.6 `low` 0,62 s; Opus 5.6 `high` 0,69 s.

Leitura: a troca para 5.6 (Opção A) pode tirar quase toda a narração. O problema que sobra é o silêncio de 7 a 30 s nas buscas, na voz e no chat. Isso favorece um anúncio marcado pelo código (Opção D).

## 4. Opções

Todas as opções partem de um fato que ainda não foi lido na página oficial de esforço: Sonnet 5.6 e Opus 5.6 não aceitam raciocínio desligado, e o mais baixo é `low`. O "none" pedido pelo dono não existe nesses modelos.

### Opção A: trocar para 5.6 com raciocínio adaptativo (sem delegação)

- Como funciona: troca o modelo para `claude-sonnet-5-6` (voz, `low`) e `claude-opus-5-6` (chat, `high`). Ajusta `AnthropicPayload.cs` para mandar `thinking: {type: "adaptive"}` nos 5.6 e acrescenta ao prompt a regra de não escrever texto entre ferramentas.
- Medido hoje: sem narração visível na amostra; ver seção 3.
- Custo: Sonnet 5.6 $2/$10 e Opus 5.6 $4/$20 por milhão de tokens (entrada/saída). O Opus custa o dobro do Sonnet por token.
- Riscos: o silêncio até a primeira palavra continua. O Opus em `high` é mais lento em perguntas simples. O prompt sozinho pode não impedir todo texto entre ferramentas.
- Para o dono: a mudança mais barata, sem nenhum agente novo.

### Opção B: advisor tool da Anthropic

- Como funciona: o modelo executor (Sonnet 5.6) chama um conselheiro (Opus 5.6) dentro da mesma requisição `/v1/messages`. Cabeçalho `anthropic-beta: advisor-tool-2026-03-01` e ferramenta `advisor_20260301`.
- Par válido: a documentação aceita Sonnet 5.6 como executor com Opus 5.6 como conselheiro. Ela exige que o conselheiro seja pelo menos tão capaz quanto o executor e o Sonnet 4.6.
- Latência: o fluxo pausa enquanto o conselheiro roda, com pings de keep-alive a cada cerca de 30 s. A página não dá tempo médio.
- Custo: o conselho é cobrado na taxa do Opus. Conselhos costumam ter 400 a 700 tokens de texto (1.400 a 1.800 com raciocínio). Em tarefas difíceis sem limite, a página mediu 4.200 a 5.900 tokens; com `max_tokens: 2048`, cerca de 630 a 840. `max_uses` limita as consultas por turno.
- Voz: com Opus 5.6, o conselho pode vir criptografado (`advisor_redacted_result`). O executor lê, mas o app não consegue exibir. Serve para "pensar melhor", não para "ir buscar".
- Riscos: não resolve a narração sozinho. Não faz pesquisa web por conta própria. É recurso beta.
- Para o dono: bom para perguntas que pedem raciocínio. Não substitui a delegação para buscas longas.

### Opção C: modelo rápido + delegação para agente mais forte (a ideia do dono)

- Como funciona: o modelo rápido responde curto. Em tarefa longa, chama `delegate_web_research` com `intent` curto e `brief` completo. Um agente mais forte faz o trabalho.
- O que já existe: a delegação, o trabalho em segundo plano, a espera pelo resultado e o status "Pesquisando na web…" (seção 2). Falta:
  - dar ao `ResearchWorker` um modelo próprio, porque o cliente lê o mesmo `ChatModel` (`AnthropicPayload.cs`); seria preciso passar o modelo por requisição;
  - decidir se a frase `intent` continua sendo falada. O status que já aparece na tela basta para o chat.
- Proposta de texto: tirar a frase escrita pelo modelo e deixar só o status existente. Na voz, a frase `intent` fica como única fala de anúncio.
- Latência: o anúncio sai na hora. A resposta completa demora o tempo do Opus mais a busca, e na voz o app espera o resultado final.
- Custo: o mais caro por consulta, porque cada delegação paga o Opus mais as buscas.
- Riscos:
  - O anúncio não se repete pela delegação, que é única por rodada (seção 2). Ele se repete pelo texto escrito antes das ferramentas, pelo portão de pesquisa e pelo `"\n\n" + intent`.
  - Narração no worker entra na resposta (`ResearchWorker.cs:117`).
  - O worker observa cancelamento (`ResearchWorker.cs:74`). Falta confirmar no backend que a tarefa parou antes de dizer ao dono que parou.
  - Três minutos podem ser curtos para pesquisas mais profundas.
  - Mais uma etapa para testar e manter.
- Para o dono: resolve o caso de pesquisa longa. Não é necessária se a Opção A já bastar.

### Opção D: o código anuncia, por tempo (mecanismo da OpenAI, sem o modelo escrever nada)

- Como funciona: o modelo não escreve "vou pesquisar". O backend envia uma frase fixa curta, ou o status, somente se nenhuma resposta começou depois de N segundos. Se a resposta chegar antes, o anúncio é cancelado.
- Mecanismo da OpenAI (Live delegation): `delegation.acknowledgement_delay_ms` define o atraso. A página diz: "The delay controls when the automatic acknowledgment is requested; the model may still speak earlier." Qualquer texto ou raciocínio enviado depois cancela os anúncios pendentes. A página ressalva que isso "does not stop audio already generated or prevent independent model speech". O objetivo declarado é "avoid a spoken acknowledgment while your backend runs".
- Na Aegis: o backend já sabe quando a resposta começou. Em voz, o texto já passa pelo buffer (`AegisToolLoop.cs:252`). No chat, o status já existe. Basta um temporizador e um cancelamento. Não exige novo modelo.
- Custo: nenhum token de modelo.
- Riscos: N mal escolhido gera anúncio em resposta que ia ser rápida, ou silêncio longo. Deve ser medido. Precisa de teste de cancelamento: resposta que chega no limite não pode dar dois anúncios.
- Para o dono: é a única opção que garante no máximo um anúncio por resposta, e o custo é baixo. Sugestão inicial: N = 3 s, a medir.

### Opção E: outras referências (não recomendadas para já)

- OpenAI, voz com delegação: o prompt manda delegar. Preâmbulos curtos são recomendados; "Hmm..." e "Let me think..." são desaconselhados. https://developers.openai.com/api/docs/guides/live-delegation.md e https://developers.openai.com/api/docs/guides/voice-prompting
- LiveKit, padrão de subagente: um agente rápido atende e um mais lento raciocina. Avisos: cancelar o subagente explicitamente e testar muitas vezes. https://docs.livekit.io/agents/logic/patterns/subagent-delegation/
- Anthropic, sistema multiagente: consultas simples devem usar um só agente. https://www.anthropic.com/engineering/multi-agent-research-system (números de custo de resumos, não conferidos no texto original).

## 5. Recomendação

Começar pela Opção A, medindo, e em paralelo testar a Opção D no mesmo ambiente. A Opção C só entra se a medição mostrar que a busca longa precisa de um modelo mais forte.

Motivo: a narração repetida nasce do texto escrito entre ferramentas e do `"\n\n" + intent`, não da falta de delegação. A troca para 5.6 atacou a causa na amostra de hoje. O silêncio até a primeira palavra é o que sobra, e a Opção D trata isso sem custo de modelo. A Opção C já existe em parte, então seu ganho extra é menor do que parece.

Escopo: a prioridade é a voz (Sonnet 5.6 `low`, modo em buffer e direto). No chat o padrão passa a ser Opus 5.6 `high`, e a delegação importa menos lá.

Medição (sem mudar a produção):

1. Ambiente: o probe ao vivo que roda o loop real de ferramentas em contêiner dotnet de teste descartável. Nunca produção, nunca dados pessoais reais.
2. Conjunto: 20 perguntas com pesquisa e 20 sem. Cenários: Sonnet 5.6 `low` (voz), Opus 5.6 `high` (chat), Sonnet 5.5 atual (controle). Variantes: A; A + D (N = 3 s); C se for o caso.
3. Por resposta:
   - tempo até a primeira palavra e tempo total;
   - anúncios na rodada do portão (`request_web_search`), contados à parte;
   - anúncios nas rodadas de busca, contados à parte;
   - anúncios por resposta, contando "vou pesquisar", "vou conferir" e frases parecidas;
   - tokens de entrada, saída e raciocínio.
4. Qualidade: o dono escolhe às cegas, entre duas respostas de variantes diferentes, nas 20 perguntas com pesquisa. Critério concreto: se ele escolher a versão atual ou "tanto faz" em pelo menos 14 das 20, a troca não ganhou qualidade e a variante é descartada.

Critérios para abandonar a variante testada:

- Tempo até a primeira palavra acima de 2 s em mais de 20% das perguntas simples.
- Mais de um anúncio por resposta em mais de 10% dos casos.
- Custo por resposta acima de 2 vezes o atual, sem vitória na escolha cega.
- Falhas 400 ou respostas vazias em qualquer caso.

## 6. Perguntas para o dono

Responda sim ou não. Cada pergunta traz a recomendação.

1. Pode trocar o chat para Opus 5.6 com esforço `high` como padrão? Recomendação: sim. É o pedido feito.
2. Na voz, aceita Sonnet 5.6 com esforço `low` no lugar do "none"? Recomendação: sim. O "none" não existe nesses modelos; `low` é o mínimo.
3. Pode testar a Opção A no ambiente de teste antes de mexer na produção? Recomendação: sim.
4. Podemos tirar a frase escrita pelo modelo e deixar só o status que já existe ("Pesquisando na web…") no chat? Recomendação: sim. O status já aparece hoje.
5. Aceita que o código fale ou mostre uma frase fixa curta só se a resposta demorar mais de N segundos, com N medido (sugestão: 3 s)? Recomendação: sim. É a única forma de garantir no máximo um anúncio sem custo de modelo.
6. Quer que o worker de pesquisa use Opus 5.6, mesmo custando mais por pesquisa? Recomendação: decidir depois da medição, não agora.
7. Aceita o custo de mais uma etapa (advisor ou delegação) se a medição pedir? Recomendação: decidir depois da medição, não agora.

## 6.1 Respostas do dono (21/12/2026)

- 1 e 2: sim (chat em Opus 5.6 alto; voz em Sonnet 5.6 baixo, trocada só depois da medição que mostrou que ele é mais rápido).
- 3: sim, medir no ambiente de teste.
- 4: não. No chat a frase do modelo fica: no chat a prioridade é a precisão; na voz, a latência.
- 5: não. Nenhuma frase fixa escrita pelo código.
- 6 e 7: decidir depois da medição.
- Depois: o anúncio de intenção escrito pelo modelo é bem-vindo quando o pedido exige pesquisa, várias ferramentas ou análise, uma vez por resposta. Implementado e medido em `docs/v0.10.0/latencia-ponta-a-ponta.md` (seção 12.8).

## 7. Fontes

- Advisor tool (verificada hoje): https://platform.claude.com/docs/en/agents-and-tools/tool-use/advisor-tool
- Esforço e raciocínio: https://platform.claude.com/docs/en/build-with-claude/effort (a leitura cobriu o Opus 5.5, não os 5.6)
- OpenAI, delegação em voz (verificada hoje, mecanismo de confirmação automática): https://developers.openai.com/api/docs/guides/live-delegation.md
- OpenAI, prompts de voz: https://developers.openai.com/api/docs/guides/voice-prompting
- LiveKit, subagente: https://docs.livekit.io/agents/logic/patterns/subagent-delegation/
- Anthropic, sistemas multiagente: https://www.anthropic.com/engineering/multi-agent-research-system

## Não verificado

- Nenhuma chamada de modelo real foi feita neste estudo. Os tempos da seção 3 são de medição ao vivo com amostra pequena (uma execução por pergunta; 10 perguntas na medição direta). Não são medidas da Aegis em produção.
- Comportamento do Sonnet 5.6 e do Opus 5.6 com texto entre ferramentas: não testado com o loop da Aegis em produção.
- Se o `thinking` de 5.6 pode ser omitido, e que `low` é o mínimo: a página de esforço, como lida, trata do Opus 5.5 e não confirma os 5.6. A afirmação vem do levantamento do pedido.
- Produção: configuração de provedor e persistência final da narração no `ChatService` não foram lidas.
- Confirmação no backend de que o trabalho delegado parou ao ser cancelado (Opção C).
- Limites reais de N na Opção D: só a medição decide.
- `scripts/check-docs.mjs` falha por um link quebrado em outro arquivo (`docs/v0.10.0/links-para-itens-encontrados.md`), anterior a este estudo. Por isso as regras de documentação deste arquivo não foram checadas pelo script.
