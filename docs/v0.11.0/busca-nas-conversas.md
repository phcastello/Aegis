# Procurar nas conversas antigas

Entrega B1. Ele pergunta "Onde a gente falou daquele restaurante?" e a Aegis acha a conversa e leva até a mensagem. Também há um campo **Buscar** na lista de conversas.

## O que foi feito

- A busca é por **palavras**, nas mensagens que já estão no banco. Não há cópia do texto, serviço novo, permissão nova nem migração.
- Duas portas para a mesma consulta: a ferramenta `conversation_search` (texto e voz) e `GET /api/chat/search?q=` (campo da lista).
- No chat, a resposta cita cada conversa como `[título, data](aegis-message:conversa:mensagem)`. Tocar no link abre a conversa já na mensagem, pelo mesmo caminho dos avisos. Se a mensagem não existe mais, a conversa abre e aparece "Essa mensagem não está mais aqui."
- Na voz, só o título e a data são falados. O endereço do link nunca é lido.

## Regras da busca

- "restaurantes", "Restaurante" e "restaurante" se acham entre si. Acento e maiúscula não contam. A palavra tem de **começar** igual: "taurante" não acha "restaurante". Até 3 letras, a palavra tem de ser inteira.
- Entram mensagens dele e da Aegis, inclusive os avisos dela, e a conversa principal (que fica fora da lista).
- Ficam de fora: conversa apagada, mensagem trocada por edição, **o que ele mandou esquecer** (a mesma tabela do esquecer da memória), a pergunta que está sendo respondida, as perguntas que já fizeram busca e as respostas delas.
- No máximo 3 achados por conversa. Conversa cujo título combina vem antes, sem mensagem.
- No campo da lista, todas as palavras precisam estar. Na ferramenta, basta uma: o modelo manda a palavra e até 4 parecidas ("restaurante", "jantar", "pizzaria"), o que cobre parte da falta de busca por sentido.
- Entradas estranhas (`"`, `(`, `%`, `\`, 200 caracteres) não dão erro: só não acham nada. A palavra vai ao Postgres como parâmetro, escrita como expressão já protegida.
- O trecho é montado no servidor (cerca de 160 caracteres) com as posições das palavras; a tela escreve tudo como texto, nunca como HTML.
- A busca para em 3 s e diz "A busca demorou. Tente de novo.". O registro guarda só duração, número de mensagens lidas e de achados, nunca a palavra nem o trecho.

## Medição

Hipótese do desenho: ler todas as mensagens leva menos de 1 s. Medido com 100 mil mensagens inventadas, Postgres 16 descartável, máquina com carga alta de outros trabalhos:

| Forma | Tempo |
|---|---|
| Tirar o acento no banco com `translate` em cada mensagem | 3,6 s (reprovou) |
| Expressão que já aceita as letras com acento e maiúscula, sem `translate` | cerca de 0,3 s |

Por isso a consulta não tira o acento do texto: cada letra do termo vira um grupo com suas formas acentuadas e maiúsculas. O texto e o termo seguem a mesma tabela em C#, um caractere por um caractere, então as posições do destaque valem no texto original. O teste de 100 mil mensagens exige menos de 3 s; o número de cada execução aparece no resultado do teste. Se passar de 1 s no uso real, entra um índice, com migração própria. Isso não foi medido com o histórico real.

## Limites

- Busca por palavra: "jantar" só acha "restaurante" se o modelo mandar as duas.
- O esquecer de hoje exclui a mensagem de origem e as que repetem um trecho de 12 caracteres ou mais. Outra forma de dizer a mesma coisa pode aparecer, como já aparece ao abrir a conversa.
- O aplicativo antigo mostra o título e a data, mas o link não faz nada.
- Sem rede, o campo diz "Sem conexão. A busca precisa do servidor."

## Referências

- Claude: pedir na conversa e receber o link, https://support.claude.com/en/articles/11817273-use-claude-s-chat-search-and-memory-to-build-on-previous-context
- ChatGPT: campo de busca na lista, https://help.openai.com/en/articles/10056348-how-do-i-search-my-chat-history-in-chatgpt
- Postgres, início de palavra `\m` em expressões: https://www.postgresql.org/docs/16/functions-matching.html

Nenhum serviço externo, nenhuma chamada paga nova além de uma ida a mais ao modelo do chat quando ele usa a ferramenta.

## Testes

- Servidor, em Postgres descartável: `ConversationSearchTests` (plural, acento, maiúscula, principal, apagada, editada, esquecida e de volta sem a exclusão, pergunta atual e buscas antigas, 3 por conversa, título, entradas hostis, 100 mil mensagens, ferramenta, fala).
- Cliente: `packages/aegis-client/tests/conversationSearch.test.mjs` (resposta antiga descartada, trecho com `<b>` como texto, link inválido, mensagens de erro).
- Tela: `apps/aegis-node/tests/conversation-search-browser.mjs` monta a barra lateral e a resposta de verdade em 360, 390 e 1280 px, com resposta inventada (não há servidor). Confere destaque como texto, link que abre a conversa, link quebrado como texto e as três mensagens de erro.

## Limites que a conferência encontrou

- A data que a Aegis cita na resposta usa o horário de Brasília (o mesmo das outras ferramentas), não o horário do servidor. A lista do aplicativo usa o horário do aparelho.
- A data não traz o ano. Uma conversa de mais de um ano atrás aparece como "12/12".
- O título de uma conversa pode conter palavras que ele mandou esquecer: o esquecer age nas mensagens, não no título, e o título já aparece na lista de conversas.
