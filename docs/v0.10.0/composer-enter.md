# Enter no campo de mensagem

Decisão: no telefone, Enter insere nova linha e nunca envia; enviar é só pelo botão. No computador (Windows/Linux), Enter envia e Shift+Enter insere nova linha, como antes.

## Como o cliente decide a plataforma

- O host já informa `voiceMeterProfile` (`apps/aegis-node/src/main.ts`): `mobile` no Android, `desktop` nos demais. Esse é o sinal usado.
- Sem host (web), usa-se `(pointer: coarse)`, o mesmo critério de `RecordingComposer.vue`.
- Regra em `packages/aegis-client/src/services/composerEnter.ts`; teste em `packages/aegis-client/tests/composerEnter.test.mjs`.

## Teclado do telefone

- `enterkeyhint="enter"` no textarea: o teclado mostra a tecla de nova linha, não "enviar".
- A dica "Enter para enviar" fica oculta no telefone. Durante gravação continua a dica "Esc para cancelar".
- IME: no telefone o Enter nunca é interceptado, então a composição de texto segue o teclado normalmente.

## Referências

- Relatos de usuários do ChatGPT no app móvel (Enter só quebra linha, pedido de Shift+Enter para enviar): https://community.openai.com/t/request-enable-shift-enter-to-send-messages-in-mobile-app-bluetooth-keyboard-support/1273619
- Relato de inversão no Android (Enter como enviar, Grok, março-abril de 2026): https://piunikaweb.com/2026/04/09/new-grok-android-update-makes-enter-key-send-messages-instead-of-adding-new-lines/
- Essas fontes são relatos de usuários, não documentação oficial. O comportamento varia por teclado e versão.

## Limites

- Não verificado em aparelho Android nem em teclado físico: o teste cobre a regra, não a inserção nativa de nova linha.
- Desktop mantém o comportamento atual, inclusive Enter durante composição IME, que ainda envia (fora do escopo).
