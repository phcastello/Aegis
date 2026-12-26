# Editar e reenviar mensagem

Decisão: editar uma mensagem do próprio usuário substitui essa mensagem e tudo o que veio depois dela. Não há árvore nem ramificações. Reenviar é a mesma ação com o texto original, usada quando a resposta falhou ou não veio.

## Contrato do servidor

- `POST /api/chat/messages` e `POST /api/chat/messages/stream` aceitam `replaceMessageId` (opcional). Sem ele, o comportamento é o de sempre.
- Só vale para uma mensagem do usuário (não proativa) que ainda esteja visível na conversa do pedido. Caso contrário: HTTP 400, código `invalid_message_edit`, texto "Não consegui editar essa mensagem. Atualize a conversa e tente de novo.". Também é recusado junto com mensagem de mãos livres, interrupção de voz, pesquisa em segundo plano ou resposta a aviso. Nada muda nesses casos.
- O modelo recebe o histórico até antes da mensagem substituída, depois a nova mensagem. A mensagem substituída, as respostas, os recibos de ferramentas, as pesquisas e os avisos que vieram depois dela não entram no contexto do modelo, do juiz de direção, do gerador de título nem da extração de memória.
- Quando o turno é aceito, a mensagem substituída e as mensagens não proativas seguintes ficam ocultas (`SupersededAt`). Nada é apagado. Avisos proativos não são ocultados. Lembretes, e-mails e agendas criados antes não são desfeitos.
- Os arquivos da mensagem substituída passam para a nova mensagem. Arquivos novos podem ser anexados na edição.
- Extrações de memória pendentes ou em espera das mensagens ocultas são canceladas. Memórias já aprendidas permanecem. Pesquisas em segundo plano pendentes dessas mensagens são canceladas.
- O evento `conversation` do stream traz `userMessageId`. Ele chega antes da chamada ao modelo e é o único sinal de que o turno foi aceito.
- Falha do modelo depois da aceitação mantém a edição e grava a auditoria da chamada (status, motivo e tipo do erro, sem corpos).
- Um `turnId` já usado responde HTTP 409, código `turn_already_used`, texto "Esta mensagem já foi enviada. Atualize a conversa e tente de novo.". O app deve gerar outro `turnId` para tentar de novo.
- Duas edições simultâneas da mesma mensagem: uma é aceita e a outra recebe 400. A conversa fica válida.

## Memória de evidência

Diagnóstico de memória, "como você sabe disso" e a lista de contexto esquecido continuam lendo mensagens ocultas, para que as memórias já aprendidas tenham origem.

## Limites

- Nesta primeira versão, os arquivos da mensagem editada não são reenviados ao modelo na própria resposta da edição. Eles ficam com a nova mensagem.
- O título gerado não é recalculado quando a primeira mensagem é editada depois que o título já existe.
- Não verificado em aparelho: o contrato é coberto por testes de servidor sobre PostgreSQL e memória.
