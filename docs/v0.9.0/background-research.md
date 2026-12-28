# Pesquisa web em segundo plano

A ação explícita de pesquisa cria um trabalho persistente no backend ligado à conversa e à mensagem do usuário. A aceitação do trabalho libera o chat e permite novos turnos. Fechar o aplicativo, abandonar a conexão ou iniciar outro turno não cancela a pesquisa. Clientes antigos podem continuar usando a pesquisa durante o turno comum.

Um trabalhador no backend acompanha cada pesquisa, sem executar ferramentas locais de memória, calendário, e-mail ou lembretes. Ele reutiliza a pesquisa hospedada, contagem de uso, auditoria e citações do fluxo normal. A resposta concluída é salva como mensagem da conversa. A sincronização existente atualiza os clientes conectados, e o resultado fica no histórico ao reconectar.

A API expõe o estado atual, a fase observada e até 128 fontes. Os contadores são cumulativos por URL e refletem observações do provedor. A leitura de trabalhos recentes devolve até 20 resultados, com os ativos primeiro. O andamento não estima percentuais, tempo ou custo.

Pergunte “como está a pesquisa?” no chat ou por voz. A Aegis consulta o estado salvo e informa o que sabe até aquele momento. A consulta cobre pesquisa, Python e vídeo e preserva o trabalho em andamento. Uma nova sessão hands-free pode consultar trabalhos recentes de outra conversa, usando somente tipo, fase, horário e quantidade de fontes para identificá-los. O anúncio inicial e a leitura da resposta pronta continuam sendo as falas automáticas.
[Respostas progressivas no Alexa Skills Kit](https://developer.amazon.com/en-US/docs/alexa/custom-skills/send-the-user-a-progressive-response.html)

O trabalho usa a revisão das instruções personalizadas que estava em vigor no turno que o iniciou. A revisão e o texto usados ficam protegidos junto ao trabalho. Mudanças nas configurações valem para os pedidos seguintes.
[Proteção de dados no ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/introduction)

O cancelamento do trabalho é explícito e persistente. O trabalhador interrompe sua requisição ao detectar o cancelamento. Ações que o provedor já executou podem continuar faturadas. Caso a execução seja interrompida por reinício do backend, um trabalho ainda na fila continua disponível. Um trabalho cuja execução passou do limite de segurança (20 minutos) fica com falha e pode ser solicitado novamente pelo usuário. Um trabalho running cujo último registro é anterior ao início do processo perdeu seu trabalhador no reinício e falha como interrompido, sem esperar o limite de segurança.

## Contrato HTTP

- `POST /api/chat/research-jobs` aceita `jobId`, `conversationId` opcional e `content`, retornando HTTP 202 com o estado. Repetir o mesmo pedido com o mesmo `jobId` recupera o trabalho existente.
- `GET /api/chat/research-jobs/{jobId}` consulta o trabalho.
- `GET /api/chat/research-jobs?conversationId=...` consulta os trabalhos recentes da conversa.
- `DELETE /api/chat/research-jobs/{jobId}` cancela um trabalho ainda ativo e devolve seu estado atual.

## Limite de tempo da pesquisa

O tempo de pesquisa é um limite separado do limite de segurança. Quando ele termina, o modelo não é cancelado: a rodada seguinte é enviada sem as ferramentas de pesquisa web (pesquisa nativa, leitura de páginas, `request_web_search` e `delegate_web_research`), mantém as demais ferramentas e todo o material já encontrado, e recebe uma nota factual curta. O modelo então responde o que confirmou e diz em uma frase o que não confirmou.

A regra vive em um único lugar, o laço compartilhado `AegisToolLoop`, e vale para o chat digitado, a voz e os trabalhos em segundo plano. O limite é decidido em `ResearchTimeLimit.For`:

- Pesquisa pedida por voz: 2 minutos. Ao terminar, a nota pede que a Aegis diga o que encontrou e confirmou e, como última frase, pergunte se o usuário quer uma pesquisa mais aprofundada. A decisão de aceitar é tomada pelo modelo a partir da conversa, sem lista de palavras no código.
- Pesquisa digitada e trabalhos iniciados pelo chat digitado: 10 minutos, sem pergunta.
- Onde o limite age: uma pesquisa real roda todas as buscas dentro de UMA requisição ao provedor (mais as continuações de `pause_turn`), então conferir só entre rodadas nunca dispara. O instante do limite vai em `ModelToolRequest.ResearchStopsAt`. O cliente da Anthropic lê a resposta como fluxo (também quando o chamador pede resposta inteira) e, ao passar o instante, para de ler e não continua `pause_turn`: guarda os blocos completos e as fontes, descarta busca sem resultado e devolve a rodada como encerrada pelo limite (`ResearchStopped`). Se o modelo já escreve o texto final (nenhuma busca nova começa depois), a rodada termina sozinha. O laço então roda UMA rodada a mais sem ferramentas de pesquisa, com a nota de parada (por voz, pergunta pelo aprofundamento) e grava o recibo `limit`. Uso e custo da requisição interrompida são registrados até onde o fluxo informou.
- Sem a ferramenta de pesquisa no pedido, o histórico não leva os blocos nativos (`server_tool_use` e resultados): a documentação de ferramentas de servidor não deixa claro que seriam aceitos, e uma busca sem resultado dá erro 400. Vai o achado como texto simples (buscas, títulos, endereços, trechos de páginas lidas), sem citações; uma rodada que termina em mensagem do assistente recebe um "Continue." do usuário.
- OpenAI: a mesma parada não foi feita. A Responses API roda a pesquisa dentro de uma resposta no servidor e não há um ponto barato para parar e reaproveitar os itens já prontos; lá o limite continua valendo só entre rodadas e pelo limite de segurança de 20 minutos.
- Observado na revisão e ainda aberto: a primeira chamada real à Anthropic sem a ferramenta de pesquisa no pedido (histórico como texto) não foi feita aqui; sem chamadas reais.
- Aprofundamento: `delegate_web_research` aceita `depth: "deeper"`. Essa delegação cria um novo trabalho de voz ou digitado com limite de 10 minutos, sem nova pergunta. O brief deve trazer o pedido, o que já foi confirmado com as fontes e o que falta. Se ele também atingir o limite, a resposta usa o que tem.
- Quando um trabalho termina depois do limite, a resposta persiste o recibo `pesquisa web (parou no limite de tempo de pesquisa)` na mensagem final. O histórico o repassa ao modelo, então a conversa sabe que a pesquisa parou no limite. O próprio laço grava o recibo em `Receipts`, então um turno direto de chat ou voz também o guarda na mensagem do usuário, pelo mecanismo de recibos que já existia (sem tabela nova).

Limitações conhecidas:

- A pesquisa nativa da Anthropic recebe `max_uses` com o saldo restante em cada chamada, então o provedor limita o número de buscas dentro da rodada. A OpenAI não tem teto por chamada: o limite só é checado entre rodadas. Uma chamada nativa que começa antes do limite termina antes da próxima rodada; se ela ultrapassar muito o limite, o limite de segurança de 20 minutos encerra o trabalho.
- Remover ferramentas no meio da conversa invalida o cache do prefixo de ferramentas da Anthropic (fonte: documentação de prompt caching, "What invalidates the cache"). Isso ocorre uma única vez, quando o limite termina. Trocar só `tool_choice` não economiza, porque essa mudança invalida apenas o bloco de mensagens e não atende ao requisito de remover as ferramentas. A nota é enviada como mensagem de desenvolvedor, não como mudança de sistema ou ferramentas.
- Não verificado contra o provedor ao vivo: se a Anthropic e a OpenAI aceitam blocos de busca nativa anteriores no histórico quando a ferramenta não vem mais na requisição. O construtor de histórico reenvia esses blocos como estão. Confirmar em teste real com o proprietário antes de publicar.

Referências consultadas: [Prompt caching (Anthropic)](https://platform.claude.com/docs/en/build-with-claude/prompt-caching); [Web search tool (Anthropic)](https://platform.claude.com/docs/en/agents-and-tools/tool-use/web-search-tool); [Background mode (OpenAI Responses)](https://platform.openai.com/docs/guides/background), que mantém a execução longa no servidor enquanto o cliente apenas consulta, como aqui. Não consultado de novo nesta sessão (sem acesso à rede): foram lidos na pesquisa anterior da funcionalidade.

## Falha, reinício e aplicativo

- Falha do trabalho: antes, só o chip de status do chat ("Pesquisa interrompida") e a frase falada da voz mostravam a falha, e nada ficava na conversa. Agora `ResearchJobStore.FailWithNoticeAsync` grava uma mensagem curta da assistente na conversa ("Tive um problema e não consegui concluir a pesquisa.", ou a variante de tarefa e vídeo), a mesma frase que a voz já fala. Só um trabalho em execução pode falhar, então o aviso nunca se repete. Cancelamento pelo usuário não gera aviso. Não há notificação push de pesquisa hoje, então nada muda ali.
- Limite de segurança: subiu de 3 para 20 minutos. Ao estourar, o trabalho falha com `research_timeout` e o aviso acima avisa o proprietário. O texto já escrito é salvo na conversa seguido da frase fixa "Passei do tempo limite e esta resposta ficou incompleta."; sem texto, só a frase. A regra é a mesma do turno digitado (teste com relógio manual). Sem auditoria de modelo, porque a última rodada não terminou.
- Reinício: como o limite de segurança ficou longo, um trabalho "em execução" cujo trabalhador morreu no reinício não pode esperar 20 minutos. `ResearchWorker.ExecuteAsync` chama `ExpireOrphanedJobsAsync` ao iniciar: todo trabalho em execução perdeu seu trabalhador (há um só processo) e falha como `research_interrupted`, com o mesmo aviso. Trabalhos na fila continuam.
- Cliente e Android: o cliente já consulta enquanto houver trabalho pendente, sem limite fixo de 180 s, e o estado exibido depende só do servidor. O Android vigiava o resultado por 10 minutos; agora vigia por 25 (limite de segurança mais folga). Depois de falar o resultado de uma pesquisa, a conversa por voz abre a janela curta de continuação, para que a pergunta de aprofundar possa ser respondida logo. Se a janela fechar, a resposta funciona ao chamar a Aegis de novo, porque a continuidade mantém a mesma conversa e a mensagem do resultado carrega o recibo do limite.
- Sair do app, bloquear o telefone ou perder a conexão: o trabalho vive no servidor (`ResearchWorker`, no banco), não no cliente; o cliente só consulta. Prova: o trabalhador usa apenas o token do serviço e o prazo do trabalho, e só o cancelamento explícito (`DELETE`) o interrompe (`CancellationIsDurable...`).

Testes: `ResearchTimeLimitTests` (relógio manual: limite de voz com e sem pergunta, limite não atingido, limite de 10 minutos, leitura de `depth`) e `BackgroundResearchTests.VoiceResearchStopsAtItsFirstLimit...` (trabalho completo com relógio manual, recibo gravado e aprofundamento sem parada). `BackgroundResearchTests.AFailedJobTellsTheOwnerOnce...` e `...WorkerDiedWithTheRestart...` cobrem o aviso único e a recuperação no reinício.
