# Agente delegado: como evitar o "vou pesquisar" repetido sem perder tempo (estudo)

Pedido: estudar um modelo rápido que chama um agente com mais raciocínio só quando precisa, e fazer a chamada direto quando não precisa. Objetivo: menos anúncios repetidos ("vou pesquisar", "vou conferir") e sem perder latência.

Base: código em `backend/src` no HEAD `ded1afa`, sem alterar nada, sem chamar API de modelo. Os números de latência vêm de medições feitas hoje (10 perguntas curtas por modelo, via API direta, sem ferramentas). Nada disto foi testado com a Aegis em produção.

## 1. O problema

- Em chat, o modelo escreve uma frase antes de cada ferramenta. Com três pesquisas, o dono lê três "vou pesquisar".
- Essas frases são mostradas e guardadas na resposta, e atrasam a fala por voz.
- A causa principal é o modo de pensamento do Sonnet 5.5 (`between_tools`), que transforma as frases entre ferramentas em texto visível.
- Pedir "fale uma vez só" no prompt ajuda pouco: o modelo continua escrevendo texto entre as chamadas.

## 2. Como a Aegis faz hoje (resumo do mapa de código)

- Um único modelo e um único esforço (`claude-sonnet-5-5`, `low`) para chat, voz e pesquisa. Não há seletor por conversa. Padrão em `AiProviderOptions.cs:20-22`, variáveis em `DependencyInjection.cs:112-115`.
- Já existe delegação de pesquisa: a ferramenta `delegate_web_research` (`ResearchDelegation.cs:10-22`). Ela recebe uma frase para falar agora (`intent`) e o pedido completo (`brief`). A rodada termina com essa chamada.
- O pedido vai para um trabalho em segundo plano (`ResearchWorker.cs`, `ResearchJobStore.cs`). Prazo de 3 minutos. Usa o mesmo modelo do chat, sem modelo próprio mais forte.
- Chat: a resposta vira mensagem na conversa quando o trabalho termina. Voz: o app espera o texto final pelo endpoint de fala (`ResearchJobsController.cs:42-60`).
- Antes da pesquisa existe um "portão" (`request_web_search`, `AegisToolLoop.cs:30-40`). Em voz ou quando a delegação está disponível, ele é oferecido em toda rodada até a pesquisa ser liberada (`AegisToolLoop.cs:556-575`), então o modelo passa por ele antes de pesquisar. Não foi verificado se ele provoca texto antes da chamada.
- Hands-free: o texto de cada rodada fica em buffer (`AegisToolLoop.cs:252`) e, fora do modo direto, só o da rodada final sem ferramentas é falado (`:438-452`). No modo direto, trechos marcados são falados na hora (`:428-436`); esse modo não foi estudado a fundo.
- Em `AnthropicPayload.cs:145-162`, o campo `thinking` só é tratado para `claude-sonnet-5-5` e `claude-haiku-5-5`. Não há regra para os modelos 5.6.

## 3. Opções

Todas as opções partem de um fato vindo do levantamento do pedido (não confirmado na página de esforço): o Sonnet 5.6 e o Opus 5.6 não aceitam raciocínio desligado. Os níveis são `low` a `max`, com padrão `medium`. Por isso o "none" pedido pelo dono não existe nesses modelos; o mais baixo é `low`.

### Opção A: trocar para 5.6 com raciocínio adaptativo e instrução de status único (sem delegação)

- Como funciona: troca o modelo para `claude-sonnet-5-6` (voz) e `claude-opus-5-6` (chat), com `effort` `low` na voz e `high` no chat. Ajusta `AnthropicPayload.cs` para mandar `thinking: {type: "adaptive"}` nos 5.6. Acrescenta no prompt a regra de não escrever texto entre ferramentas.
- Latência medida hoje, mediana até a primeira palavra: Sonnet 5.5 sem raciocínio 0,94 s; Sonnet 5.6 `low` 0,62 s; Opus 5.6 `high` 0,69 s.
- Em `adaptive`, as frases entre ferramentas foram para o raciocínio oculto, mas a primeira palavra demorou 3 a 9 s no Sonnet 5.5. Esse ponto ainda não foi medido no 5.6.
- Custo: Sonnet 5.6 $2/$10 e Opus 5.6 $4/$20 por milhão de tokens, mesmo preço da 5.5. O Opus custa o dobro do Sonnet por token.
- Riscos: o Opus em `high` pode ser mais lento em perguntas simples. O prompt sozinho pode não impedir todo texto entre ferramentas.
- Para o dono: a mudança mais barata. Você passa a ter Opus 5.6 no chat por padrão, sem nenhum agente novo.

### Opção B: advisor tool da Anthropic

- Como funciona: o modelo executor (ex.: Sonnet 5.6) pode chamar um conselheiro (Opus 5.6) dentro da mesma requisição `/v1/messages`. Cabeçalho `anthropic-beta: advisor-tool-2026-03-01` e ferramenta `advisor_20260301` (verificado na documentação, 2026-12-21). O executor não faz tarefa extra de rede: o conselho volta como bloco do próprio fluxo.
- Latência: o fluxo do executor pausa enquanto o conselheiro roda. A documentação não dá número; cita apenas pings de keep-alive a cada cerca de 30 s. Não há medição aqui.
- Custo: o conselheiro é cobrado na taxa do Opus. O parâmetro `max_uses` limita as consultas por turno. A documentação informa que o conselho costuma ter 400 a 700 tokens de texto (1.400 a 1.800 com raciocínio); em tarefas difíceis sem limite o benchmark da página mediu 4.200 a 5.900 tokens, e cerca de 630 a 840 com `max_tokens: 2048`.
- Voz: com Opus 5.6, o conselho pode vir criptografado (`advisor_redacted_result`). O executor lê, mas o app não consegue exibir. Isso serve para "pensar melhor", não para "ir buscar". A documentação exige que o conselheiro seja pelo menos tão capaz quanto o executor.
- Riscos: não resolve a narração do executor sozinho. Não faz pesquisa web por conta própria. É um recurso beta, sujeito a mudança.
- Para o dono: boa opção para perguntas que pedem raciocínio, sem mudar o fluxo de pesquisa. Não substitui a delegação para buscas longas.

### Opção C: modelo rápido + ferramenta "delegar" para um agente com mais raciocínio (a ideia do dono)

- Como funciona: o modelo rápido (Sonnet 5.6, `low`) responde curto. Quando a tarefa é longa, chama `delegate_web_research` com `intent` curto ("Vou pesquisar.") e `brief` completo. Um agente mais forte (Opus 5.6) faz a tarefa. A interface mostra o status da ferramenta em vez de texto narrado.
- Reuso: a Aegis já tem a maior parte. Falta dar ao `ResearchWorker` um modelo configurado à parte (hoje o cliente de modelo lê o mesmo `ChatModel`, em `AnthropicPayload.cs:143`, então é preciso passar o modelo por requisição) e fazer o chat mostrar um status em vez da frase (hoje a frase `intent` é emitida como texto, `AegisToolLoop.cs:349-366`).
- Latência: a frase de anúncio sai na hora (a ferramenta já foi desenhada para isso). Depois, a resposta completa demora o tempo do Opus mais a busca. Em voz, o app espera o resultado final.
- Custo: é o mais caro por consulta. Cada delegação paga o Opus mais as buscas. Um agente separado pode gastar mais tokens que o chat sozinho.
- Riscos:
  - O anúncio pode continuar repetido se o modelo rápido chamar a delegação várias vezes. Hoje o código recomenda uma chamada só, mas não impede duplicidade.
  - O worker já observa cancelamento (`ResearchWorker.cs:74`); falta confirmar no backend que parou antes de dizer ao dono que parou.
  - Três minutos de prazo podem ser curtos para pesquisas mais profundas.
  - Mais uma etapa para testar e manter.
- Para o dono: resolve o caso de pesquisa, mas exige mudança em backend e interface. Não resolve a narração em perguntas simples que não passam pela delegação.

### Opção D: outras opções (o que a pesquisa encontrou)

- OpenAI, voz com delegação ("live delegation"): o modelo de voz conversa e o backend pensa. A delegação acontece quando o prompt manda, não em toda ferramenta. Preâmbulos curtos são recomendados; "Hmm..." e "Let me think..." são desaconselhados. Fontes: https://developers.openai.com/api/docs/guides/live-delegation.md e https://developers.openai.com/api/docs/guides/voice-prompting
- LiveKit, padrão de subagente: um agente rápido atende todos os turnos e um agente mais lento faz o raciocínio. Avisos: cancelar o subagente explicitamente e testar muitas vezes. Fonte: https://docs.livekit.io/agents/logic/patterns/subagent-delegation/
- Anthropic, sistema multiagente: um agente principal delega a subagentes. Consultas simples devem usar um só agente. Fonte: https://www.anthropic.com/engineering/multi-agent-research-system (os números de custo que circulam, cerca de 4x e 15x, vêm de resumos e não foram conferidos no texto original).

## 4. Recomendação

Começar pela Opção A, medindo, e só depois decidir sobre a C.

Motivo: a narração repetida nasce do modo de pensamento do modelo, não da falta de delegação. Trocar para o 5.6 e ajustar o campo `thinking` ataca a causa, com pouca mudança de código. A Opção C já existe em parte (`delegate_web_research`), então o ganho extra dela é menor do que parece. A Opção B fica para perguntas de raciocínio, se a medição mostrar necessidade.

Primeiro passo mensurável (sem mudar a produção):

1. Em um ambiente de teste, ajustar `AnthropicPayload.cs` para os modelos 5.6 com `thinking: adaptive` e uma regra de texto único entre ferramentas.
2. Rodar 20 perguntas com pesquisa e 20 sem, nos três cenários (Sonnet 5.6 `low` na voz, Opus 5.6 `high` no chat, Sonnet 5.5 atual como controle).
3. Medir por resposta:
   - tempo até a primeira palavra;
   - tempo total;
   - número de frases de anúncio (contar "vou pesquisar", "vou conferir" e frases parecidas);
   - custo em tokens de entrada, saída e raciocínio.

Critérios para abandonar a ideia (ou a opção testada):

- Tempo até a primeira palavra acima de 2 s em mais de 20% das perguntas simples.
- Anúncio repetido em mais de uma frase por resposta em mais de 10% dos casos.
- Custo por resposta acima de 2 vezes o atual sem ganho de qualidade percebido.
- Falhas 400 ou respostas vazias em qualquer caso.

Se a medição mostrar que a Opção A não basta, passar para a C, reaproveitando `delegate_web_research` e dando ao worker um modelo próprio.

## 5. Perguntas para o dono

1. Pode trocar o chat para Opus 5.6 com esforço `high` como padrão? Recomendação: sim. É o pedido feito.
2. Na voz, aceita `low` no Sonnet 5.6 no lugar de "none"? Recomendação: sim. O "none" não existe nesses modelos; `low` é o mínimo e é o que a medição testou.
3. Pode testar a Opção A em ambiente de teste antes de mexer na produção? Recomendação: sim.
4. Quer que o worker de pesquisa use o Opus 5.6, mesmo custando mais por pesquisa? Recomendação: sim, só depois da medição da Opção A.
5. Aceita um status de ferramenta ("pesquisando") no lugar do texto narrado na tela? Recomendação: sim, porque reduz o ruído sem custo extra.
6. Aceita o custo de mais uma etapa (advisor ou agente delegado) se a medição pedir? Recomendação: decidir depois da medição, não agora.

## 6. Fontes

- Advisor tool (verificada hoje): https://platform.claude.com/docs/en/agents-and-tools/tool-use/advisor-tool
- Esforço e raciocínio (a página não pôde ser lida no trecho necessário; a regra de `low` como mínimo vem do levantamento do pedido, não desta leitura): https://platform.claude.com/docs/en/build-with-claude/effort
- Anthropic, sistemas multiagente: https://www.anthropic.com/engineering/multi-agent-research-system
- OpenAI, delegação em voz: https://developers.openai.com/api/docs/guides/live-delegation.md
- OpenAI, prompts de voz: https://developers.openai.com/api/docs/guides/voice-prompting
- LiveKit, subagente: https://docs.livekit.io/agents/logic/patterns/subagent-delegation/
- OpenAI, busca na web no ChatGPT (apenas para ver o status leve): https://help.openai.com/en/articles/9237897-searching-the-web

## Não verificado

- Nenhuma chamada de modelo real foi feita. Os tempos de 0,62 s, 0,69 s e 0,94 s são de medição direta na API, não da Aegis.
- Comportamento do Sonnet 5.6 e do Opus 5.6 com texto entre ferramentas: não testado.
- Se o `thinking` de 5.6 pode ser omitido: não testado.
- Parte final (cerca de 20 mil caracteres) da página do advisor, com a lista de pares executor/conselheiro válidos, não foi lida; não se sabe se Sonnet 5.6 como executor com Opus 5.6 como conselheiro é par válido.
- Que o Sonnet 5.6/Opus 5.6 rejeitam raciocínio desligado e que `low` é o mínimo: a página de esforço, como lida na revisão, trata do Opus 5.5 e não confirma os modelos 5.6; a afirmação vem do levantamento do pedido.
- Produção: configuração e persistência final da narração no `ChatService` não foram lidas.
- `scripts/check-docs.mjs` falha por um link quebrado em outro arquivo (`docs/v0.10.0/links-para-itens-encontrados.md`), anterior a este estudo; por isso as regras de documentação deste arquivo não foram checadas pelo script.
