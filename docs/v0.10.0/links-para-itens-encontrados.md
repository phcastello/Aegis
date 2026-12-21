# Links para itens encontrados

## Objetivo

Quando a Aegis acha o item que Pedro procurou (por exemplo, o e-mail de um ingresso), ela
pode dar o link para abri-lo. No Android, o link do Gmail abre o aplicativo Gmail instalado.

## Escopo implementado

- E-mail: `email_search`, `email_read` e `email_read_thread` devolvem o campo `link` de cada
  mensagem, no formato `https://mail.google.com/mail/#all/<threadId>`. É o mesmo formato
  dos avisos do Sentinel (`GmailService.Sentinel.cs`, agora via `GmailLinks.ThreadUrl`).
  Sem `threadId`, o campo fica `null`. Nenhuma URL é inventada.
- Calendar: `calendar_*` já devolve `htmlLink` do Google Calendar em `CalendarEventData`.
  Nada novo foi necessário.
- Não receberam link: pesquisa web (a URL já é a entrada ou vem da própria fonte), lugares
  (sem URL no contrato), e não há ferramentas de GitHub nem de Drive no backend.

## Modelo

A descrição de `email_search` pede uma citação curta como link markdown, com um rótulo
como "Abrir no Gmail", e proíbe inventar URL. O texto falado não contém links: o filtro
de fala (`SpeechTextFilter`) tira o endereço de todo link. Um rótulo de botão, que começa com
"Abrir", também sai da fala; outro rótulo, como o nome de um evento, é falado como texto comum,
conforme AGENTS.md ("links, códigos e rótulos de botão ficam fora da fala").

## Cliente

- Links de mensagens (`MarkdownMessage.vue`, `ChatMessage.vue`) passam por
  `openClientLink` → `configureClient.openExternalUrl` → `openNativeLink` no Android
  (`apps/aegis-node/src/main.ts`). Links de Gmail do formato canônico vão para o comando
  nativo `node_open_gmail_thread`; os demais usam o opener do sistema (`plugin:opener|open_url`).
- Não foi preciso mudar o cliente. A rota já era a mesma para mensagens e avisos.

## Referências

- Gmail, formato de link de thread usado pelos avisos do Sentinel: `GmailService.Sentinel.cs`
  e `packages/aegis-client/src/services/mailLinks.ts`.
- Google Calendar API, recurso Event, campo `htmlLink`:
  https://developers.google.com/calendar/api/v3/reference/events
- Android App Links (verificação de domínio; o SO escolhe o app verificado para o https):
  https://developer.android.com/training/app-links
- Tauri opener (`openUrl`, Android via intent ACTION_VIEW):
  https://v2.tauri.app/plugin/opener/

Essas referências não foram reabertas nesta execução; o comportamento de App Links de Google
Calendar, GitHub e Drive no Android não foi verificado num aparelho.

## Verificação

- Testes de backend com fake de Gmail: `EmailToolLinkTests` (link por mensagem, link ausente
  sem thread, link na leitura, fala sem link).
- Teste do cliente Android: `apps/aegis-node/tests/native-links.test.mjs` (fiação
  `openExternalUrl` → `openNativeLink`).
- Não validado: abertura real do aplicativo Gmail num Android físico.
