# Provedores de IA da Aegis

A seleção acontece no backend. Os aplicativos mantêm os mesmos eventos de texto,
voz, ferramentas e fontes. Uma instalação sem as novas opções continua usando
OpenAI e começa com o fallback desligado.

## Configuração

Exemplo de Anthropic como principal e OpenAI como reserva no `.env` privado do servidor.
Substitua os marcadores pelas chaves de API dos provedores selecionados. As chaves
não pertencem ao aplicativo, ao repositório ou aos logs.

```dotenv
AEGIS_AI_PROVIDER=anthropic
AEGIS_AI_FALLBACK_PROVIDER=openai
ANTHROPIC_API_KEY=<chave-da-anthropic>
OPENAI_API_KEY=<chave-da-openai>
```

- Para usar apenas a Anthropic nessas tarefas, deixe `AEGIS_AI_FALLBACK_PROVIDER=` ou use `null`.
- Para voltar ao comportamento anterior, use `AEGIS_AI_PROVIDER=openai` e fallback vazio.
- A API valida a configuração explícita no início. Provedores desconhecidos,
  principal e reserva iguais ou chave ausente na rota impedem a inicialização.
- O Compose entrega as variáveis ao serviço `aegis-api`. O contêiner precisa ser
  recriado para carregar mudanças de ambiente. Na [instalação privada](operacao-privada.md),
  reconcilie o Compose com o ambiente real antes da [publicação](publish-dev.md).
  O publicador verifica divergências e preserva as credenciais existentes.

| Tarefa | OpenAI | Anthropic |
| --- | --- | --- |
| Conversas, ferramentas e pesquisas do chat | `AEGIS_CHAT_MODEL` | Escolha do proprietário no app; o padrão do código é Opus 5.6 com esforço alto |
| Mãos livres e juízes da voz | `AEGIS_CHAT_MODEL` | `AEGIS_ANTHROPIC_VOICE_MODEL` (Sonnet 5.6, low) |
| Avisos, tarefas programadas e iniciativa própria | `AEGIS_CHAT_MODEL` | `AEGIS_ANTHROPIC_BACKGROUND_MODEL` (Sonnet 5.6, low) |
| Títulos, extração de memória e prévias de notificações | Configurações existentes de cada tarefa | `AEGIS_ANTHROPIC_UTILITY_MODEL` (Haiku 5.5) |

O segundo plano passou do Sonnet 5.5 para o 5.6 depois de uma comparação em 26/12/2026 com 94 casos inventados de aviso: 89 certos em cada um.
O 5.6 acertou uma notícia e uma tarefa que o 5.5 perdeu, e avisou de duas mudanças sem importância que o 5.5 calou.
O preço por token é o mesmo.

Os identificadores completos e as opções de cada serviço ficam em
[.env.example](../.env.example). A transcrição usa sua própria configuração
`AEGIS_STT_*`. A busca semântica continua usando embeddings com
`AEGIS_MEMORY_EMBEDDING_API_KEY` ou, na ausência dela, `OPENAI_API_KEY`.
Desative `AEGIS_MEMORY_SEMANTIC_ENABLED` se não quiser enviar memórias para esse serviço.
Trocar o modelo de conversa preserva a integração do Gmail e as permissões das ferramentas.

## Transcrição de voz

Para reduzir hesitações, gaguejos e falsos começos que confundem a interpretação
de comandos, a Aegis pede a limpeza na própria transcrição. Isso mantém uma
única chamada no fluxo normal e dispensa uma segunda revisão pelo modelo de chat.

- O Scribe v2 recebe `no_verbatim=true` no [envio da gravação](https://elevenlabs.io/docs/api-reference/speech-to-text/convert)
  e no [WebSocket em tempo real](https://elevenlabs.io/docs/api-reference/speech-to-text/v-1-speech-to-text-realtime).
  A mesma regra vale quando o aplicativo precisa reenviar a gravação após uma falha do WebSocket.
- No envio da gravação à OpenAI, o [prompt do gpt-4o-transcribe](https://developers.openai.com/api/docs/guides/speech-to-text#prompting)
  pede que o modelo limpe a fala e preserve negações, autocorreções, nomes e valores.
- Para o áudio de anexos, a ElevenLabs mantém `no_verbatim=false` e marcações
  por palavra. A OpenAI continua sem o prompt de voz e sem idioma imposto.

Os testes de HTTP e WebSocket conferem as opções enviadas e a preservação dos
trechos devolvidos. Para avaliar a qualidade do reconhecimento, grave “Me acorda
às sete, não, às oito” e “Não cancele o alarme” nos dois modos. Verifique na
transcrição se a correção para oito e a negação ficaram claras antes de testar
qualquer ação. A limpeza do provedor pode variar conforme a fala e o ruído.

## Quando a reserva recebe dados

Habilitar a reserva permite que o segundo provedor receba o pedido completo, inclusive
o histórico, anexos e contexto pessoal incluídos na chamada. Ter uma chave cadastrada
por si só não habilita esse envio. Cada pedido novo volta a tentar o provedor principal.

A Aegis permite uma troca no início do pedido em falhas de conexão, timeout do
provedor, HTTP 408, 429 ou 5xx. Cancelamento pelo usuário, erro de autenticação,
entrada inválida ou falha na validação da resposta encerram a tentativa sem troca.
No streaming, o primeiro evento entregue já fixa a rota. Rodadas seguintes, inclusive
resultados de ferramentas e retomadas de uma pesquisa do Claude, ficam no mesmo
provedor. Isso evita repetir uma ação já executada, como enviar um e-mail.
Uma chamada auxiliar independente segue a mesma configuração e tem seu próprio prazo.

A troca também acontece quando a conta do provedor principal está sem crédito. Nesse caso o chat
mostra uma linha discreta acima da barra de mensagem, como "Respondendo pela OpenAI. A Anthropic
está sem crédito.", que some quando o principal volta a responder. O estado fica só na memória do
servidor e chega ao aplicativo no campo `creditNotice` de `GET /api/chat/model-settings`, lido ao
abrir ou voltar ao aplicativo e depois de cada resposta. Falhas temporárias não mostram a linha, e ela não é falada.

## Como funciona

A interface `IAegisModelClient` e o `AegisToolLoop` continuam comuns. O roteador resolve
o cliente pelo nome registrado na injeção de dependências. A separação de chat e
embeddings segue o desenho do [Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai).
Reutilizamos o contrato da Aegis para manter as validações locais e o streaming de fala.

- A [Responses API](https://developers.openai.com/api/reference/resources/responses/methods/create)
  continua no cliente OpenAI. Claude usa [Messages](https://platform.claude.com/docs/en/api/versioning)
  com versão `2026-10-21`. Cada adaptador traduz mensagens, resultados de ferramentas,
  uso de tokens e fontes para o fluxo comum.
- A [busca](https://platform.claude.com/docs/en/agents-and-tools/tool-use/web-search-tool) do Claude
  respeita `AEGIS_WEB_SEARCH_ENABLED` e `AEGIS_WEB_SEARCH_MAX_SEARCH_ACTIONS`.
  A [leitura de página](https://platform.claude.com/docs/en/agents-and-tools/tool-use/web-fetch-tool)
  é registrada como `open_page`. Apenas buscas consomem a cota local. URLs vindas dos
  resultados de ferramentas privadas ficam desabilitadas como origem para o leitor.
- O adaptador preserva os blocos originais em até quatro retomadas de
  [pause_turn](https://platform.claude.com/docs/en/agents-and-tools/tool-use/server-tools).
  Quando a Aegis altera as instruções ou o catálogo de ferramentas entre rodadas,
  descarta blocos de raciocínio com [assinatura incompatível](https://platform.claude.com/docs/en/build-with-claude/preserved-thinking/fix-bound-to-a-different-conversation).
  A auditoria do cliente Claude registra contagens e estado, sem os blocos originais.
- Imagens compatíveis e PDFs seguem diretamente para o Claude. Documentos Office
  usam o texto indexado pela Aegis via `read_attachment`. Tamanho, formato e janela
  de contexto continuam sujeitos aos limites de cada API.
- `AuxiliaryModelClient` centraliza as chamadas sem ferramentas, incluindo
  [saídas estruturadas](https://platform.claude.com/docs/en/build-with-claude/structured-outputs).
  A validação do resultado permanece com o consumidor de cada tarefa.

### Cache de prompt no Claude

O [cache do Claude](https://platform.claude.com/docs/en/build-with-claude/prompt-caching)
compara o início do pedido, na ordem ferramentas, instruções de sistema e mensagens.
Qualquer diferença invalida tudo o que vem depois dela. O adaptador marca três pontos:

- o bloco de identidade, que cobre também o catálogo de ferramentas;
- o pedido atual do proprietário, último item que o turno seguinte repete;
- o fim do pedido, que as rodadas de ferramentas do mesmo turno reaproveitam.

O contexto que só vale para o turno (hora atual, contexto de voz, orientações de anexo)
segue depois do histórico, como uma
[mensagem de sistema na conversa](https://platform.claude.com/docs/en/build-with-claude/mid-conversation-system-messages).
Nas instruções de sistema ele mudaria a cada turno e o histórico inteiro seria regravado.
O `PromptBuilder` informa em `StableInputCount` quantos itens iniciais se repetem.
Modelos que não aceitam essa mensagem, como o `claude-sonnet-5`, mantêm o contexto
nas instruções de sistema e reaproveitam apenas ferramentas e identidade.

Medição de 2026-12-16 no `claude-sonnet-5-5`, com todas as ferramentas e um histórico
curto: 35 mil tokens de ferramentas e identidade já eram lidos do cache. Os cerca de
2 mil tokens de histórico eram regravados a cada turno; passaram a ser lidos, e cada
turno grava apenas a troca anterior (cerca de 350 tokens). A entrada dura 5 minutos
sem uso. Trocar o catálogo de ferramentas entre rodadas ainda invalida o cache daquela rodada.

As chamadas que declaram uma única rodada (`MaxIterations: 1`, como a resposta de recusa) não pedem a
entrada no fim do pedido, que nunca seria lida e custa 25% a mais que a entrada comum.

### Uso e custo de IA

Quase toda chamada paga a um modelo deixa uma linha em `model_usage`: quando, para quê
(`chat`, `voice`, `voice_judge`, `voice_warm`, `research`, `sentinel_*`, `reminder_intervention`,
`preview`, `title`, `memory_learning`, `embedding`, `refusal`), provedor, modelo, tokens de
entrada (sem cache), leitura de cache, gravação de cache, saída, buscas e se deu certo.
Nenhum texto e nenhum identificador de conteúdo. A resposta de recusa tem finalidade própria
(`refusal`) e uma única rodada. Uma gravação que falha apenas registra o tipo do erro; a resposta segue.
As linhas com mais de 13 meses saem uma vez por dia.

Chamada interrompida (o proprietário aperta parar, estouro de tempo, erro de rede ou evento `error`
do fluxo) deixa uma linha com `Succeeded=false`. No Claude, ela leva as contagens que o provedor já
tinha enviado em `message_start` (entrada, leitura e gravação de cache); se nada chegou, ou nos
clientes OpenAI e auxiliares, que só recebem a contagem no fim, a linha tem zeros. Uma resposta HTTP de
erro também deixa a linha vazia.

Não deixam linha:

- a transcrição de voz (o código não conhece o tamanho cobrado);
- o aquecimento de cache da voz (`WarmAsync`) que falha ou é cancelado, e a chamada de incorporação
  (`embedding`) que falha;
- a resposta de recusa que falha ou estoura o tempo (a chamada de recusa bem-sucedida deixa linha);
- uma resposta 200 cujo corpo não traz o bloco `usage`;
- a gravação que não termina: a linha é escrita fora do caminho da resposta, com limite de 5 segundos,
  e falha em silêncio se o banco não responde;
- chamadas feitas antes desta versão.

Uma resposta 200 que o código não consegue ler deixa uma linha vazia e com falha, mesmo que o
provedor tenha cobrado. Os nomes seguem as
[convenções GenAI do OpenTelemetry](https://opentelemetry.io/docs/specs/semconv/gen-ai/gen-ai-metrics/)
(`input`, `output`, leitura e criação de cache), em uma tabela bem menor do que a do
[LiteLLM](https://docs.litellm.ai/docs/proxy/spend_logs) ou do [Langfuse](https://langfuse.com/docs/model-usage-and-cost).

A tabela de preços está em `ModelPricing`, com o link e a data da fonte. Só modelos conhecidos
pelo nome exato (com ou sem sufixo de data) têm preço: um modelo novo, mesmo de uma família
conhecida, mostra os tokens e fica sem preço até alguém ler a página de preços. O preço do
Haiku 5.5 vale até 100 mil tokens de entrada por pedido; acima disso o valor real é maior e a
estimativa fica abaixo. O total é sempre uma estimativa.
A tela Configurações, Uso de IA mostra hoje, 7 e 30 dias por finalidade. Não avisa nem limita.

Cache de 1 hora: estudado e descartado. O saldo medido era de cerca de US$ 0,52 em 14 dias e uma
troca do catálogo de ferramentas entre a busca e a pesquisa nativa (cerca de US$ 0,045 a 0,09 por
turno) consumia o ganho; todo o cache continua no tempo padrão de 5 minutos.

Para integrar outro provedor, registre um novo cliente e suas opções, valide a rota
e implemente os formatos auxiliares e capacidades que ele oferecer. Novos provedores
devem passar pelos testes de cancelamento, privacidade, continuidade e ferramentas.
Kimi e DeepSeek não estão habilitados. Um futuro executor do Foundry pode ter uma
rota própria, sem receber as conversas e os dados pessoais dos Sentinels.

## Validação

```sh
dotnet test backend/Aegis.sln
node scripts/check-compose.mjs
python3 scripts/publish_dev_test.py
```

Os testes de rota exercitam as duas direções e usam serviços simulados. Os testes
de HTTP e streaming do Claude verificam o corpo enviado, as assinaturas, os anexos,
a cota, as citações, o uso de cache e a retomada de buscas. O teste de Compose usa
credenciais fictícias e verifica o isolamento das chaves no serviço da API.

Antes de ativar a reserva em produção, valide com as credenciais da instalação
uma pergunta simples, uma pesquisa pública com fontes, uma ferramenta de leitura,
um pedido por voz e um título. Confira o provedor e o modelo registrados, os eventos
recebidos pelo aplicativo e a contagem no painel de uso. Repita a verificação após
inverter a rota. A simulação não mede latência real nem comprova permissões da conta.
