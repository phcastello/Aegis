# Editar e reenviar mensagem

Decisão: editar uma mensagem do próprio usuário substitui essa mensagem e tudo o que veio depois dela. Não há árvore nem ramificações. Reenviar é a mesma ação com o texto original, usada quando a resposta falhou ou não veio.

## Contrato do servidor

- `POST /api/chat/messages` e `POST /api/chat/messages/stream` aceitam `replaceMessageId` (opcional). Sem ele, o comportamento é o de sempre.
- Só vale para uma mensagem do usuário (não proativa) que ainda esteja visível na conversa do pedido. Caso contrário: HTTP 400, código `invalid_message_edit`, texto "Não consegui editar essa mensagem. Atualize a conversa e tente de novo.". Também é recusado junto com mensagem de mãos livres, interrupção de voz ou pesquisa em segundo plano. Nada muda nesses casos.
- O modelo recebe o histórico até antes da mensagem substituída, depois a nova mensagem. A mensagem substituída, as respostas, os recibos de ferramentas, as pesquisas e os avisos que vieram depois dela não entram no contexto do modelo, do juiz de direção, do gerador de título nem da extração de memória.
- Quando o turno é aceito, a mensagem substituída e as mensagens não proativas seguintes ficam ocultas (`SupersededAt`). Nada é apagado. Avisos proativos não são ocultados. Lembretes, e-mails e agendas criados antes não são desfeitos.
- Os arquivos da mensagem substituída passam para a nova mensagem. Arquivos novos podem ser anexados na edição.
- Extrações de memória pendentes ou em espera das mensagens ocultas são canceladas. Memórias já aprendidas permanecem. Pesquisas em segundo plano pendentes dessas mensagens são canceladas na mesma transação e mudam a revisão, então um trabalhador que termina no mesmo instante perde. Uma tarefa que ainda apontar para mensagem oculta é cancelada ao ser pega e nunca trava a fila.
- Resultados de ferramentas vistos nas mensagens ocultas (referências de memória, listas de lembretes, agenda, e-mail) são aposentados na mesma transação e não entram no próximo prompt. Resultados anteriores à mensagem editada continuam.
- Se a resposta do turno antigo for gravada depois da edição, ela e sua pesquisa são ocultadas logo após a gravação. O mesmo vale para os resultados de ferramentas que o turno antigo guardar tarde. Essa verificação trava a linha da mensagem antiga: se a edição ainda está aberta, a gravação tardia espera por ela e depois vê que foi substituída. Um trabalho de memória que já estava em andamento para a mensagem substituída perde a vaga e não grava nada.
- Opiniões dadas a respostas depois editadas continuam na lista de opiniões.
- O evento `conversation` do stream traz `userMessageId`. Ele chega antes da chamada ao modelo e é o único sinal de que o turno foi aceito.
- Falha do modelo depois da aceitação mantém a edição e grava a auditoria da chamada (status, motivo e tipo do erro, sem corpos).
- Um `turnId` já usado responde HTTP 409, código `turn_already_used`, texto "Esta mensagem já foi enviada. Atualize a conversa e tente de novo.". O app deve gerar outro `turnId` para tentar de novo.
- Duas edições simultâneas da mesma mensagem: uma é aceita e a outra recebe 400. A conversa fica válida.

## No app

- O lápis fica disponível enquanto a Aegis pensa ou responde, em toda mensagem própria que o servidor já conhece (a que ainda está sendo enviada não tem lápis). Tocar nele abre a edição e o aviso diz que enviar interrompe a resposta; nada é interrompido ao abrir. Se a resposta termina antes, vira uma edição comum. Cancelar a edição não muda nada. O rascunho que estava na barra, com seus arquivos e a resposta a um aviso, espera de lado e volta ao enviar ou cancelar; nada dele vai junto com a edição. Interromper uma edição que ainda envia arquivos a devolve para a caixa como edição. Reenviar continua só com a conversa parada.
- Durante a resposta, o botão redondo envia a edição quando há algo para enviar, e interrompe quando não há. Ao enviar, o app interrompe o turno desta conversa e espera o servidor confirmar o cancelamento; só então manda a edição. A resposta interrompida e tudo depois da mensagem editada saem da tela, e a fala em andamento para. Enquanto espera, o texto e os arquivos enviados continuam visíveis na caixa, sem poder mudar, e o X, o Escape e os lápis ficam desativados. Se o cancelamento falhar ou não terminar em 8 segundos, o app mostra o erro, o texto continua na caixa como edição e o envio não segue. Trocar de conversa durante a espera não cancela o envio: a edição sai na conversa dela, com os arquivos dela, e o que for anexado nesse intervalo fica para a próxima mensagem da conversa em que foi anexado. Um turno ainda enviando arquivos devolve seu texto e seus arquivos para a caixa depois da edição, sem misturar com ela.
- Reenviar manda só a mensagem que falhou: os arquivos e a resposta a aviso que estão na caixa de texto não vão junto. Se o reenvio for recusado, o texto volta para a caixa como edição da mesma mensagem, então enviar de novo substitui em vez de duplicar.
- Depois de uma falha de resultado incerto (erro 5xx, 409, edição recusada ou conexão perdida), o app lê a conversa antes de mostrar o texto de volta: se a mensagem já foi gravada, mostra uma vez e não reenvia; se a mensagem editada não existe mais, fecha a edição e deixa o texto como rascunho comum.
- Outro aparelho que receba o aviso de conversa alterada remove as mensagens que a edição ocultou.

## Memória de evidência

Diagnóstico de memória, "como você sabe disso" e a lista de contexto esquecido continuam lendo mensagens ocultas, para que as memórias já aprendidas tenham origem.

## Limites

- Os arquivos da mensagem editada seguem com a nova mensagem e vão ao modelo na própria resposta da edição (ver [imagens](imagens.md)).
- O título gerado não é recalculado quando a primeira mensagem é editada depois que o título já existe.
- Não verificado em aparelho: o contrato é coberto por testes de servidor sobre PostgreSQL e memória.

## Texto que ainda não foi enviado

O que está sendo escrito fica guardado por conversa, só no aparelho, e volta quando o app é fechado e aberto de novo. Vale para textos de 6 a 99.999 caracteres. O texto some do aparelho quando a mensagem é enviada, quando é apagado da barra ou quando a conversa é excluída. Durante uma edição, o que fica guardado é o rascunho que estava na barra antes dela. Arquivos anexados ainda não enviados não são guardados. Se o espaço do aparelho acabar, os rascunhos mais antigos saem primeiro. O conteúdo não vai para o servidor nem para a memória da Aegis.
