# Resposta em segundo plano

Decisão: uma mensagem digitada, aceita pelo servidor, é respondida e salva no servidor mesmo que o cliente saia do app, o celular suspenda a página ou a rede mude. Quando o proprietário volta, a resposta já está na conversa. Mensagens por voz (modo mãos livres) não mudam.

## Por que antes cancelava

O envio digitado era uma única requisição `POST /api/chat/messages/stream`. O token de cancelamento dessa requisição alimentava a chamada ao modelo, então a queda da conexão cancelava o turno e nada era salvo.

## Referências consultadas

- Modelo de execução em segundo plano: o turno roda no servidor e o cliente apenas acompanha ou consulta o resultado (padrão de "background mode" de APIs de resposta de modelos, por exemplo a documentação de background mode da OpenAI, https://platform.openai.com/docs/guides/background).
- Ciclo de vida no ASP.NET Core: serviços hospedados recebem `StopAsync` no desligamento (https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services). Escopo por turno segue o padrão de `IServiceScopeFactory` do próprio host.
- Fila de eventos em memória: `System.Threading.Channels`, sem bloqueio do produtor.

As fontes acima foram consultadas como documentação oficial; as condições de uso e limites citados aqui são os que a própria documentação descreve no momento da escrita.

## Comportamento no servidor

- `DetachedChatTurns` (Infrastructure) executa o turno com o próprio escopo de DI, e portanto o próprio `DbContext`. O escopo da requisição nunca é usado pelo turno.
- A requisição só retransmite os eventos (`ChannelReader`). Sair dela não cancela o turno.
- Cancelamentos que continuam valendo, no mesmo momento:
  - parada explícita (`DELETE /api/chat/turns/{id}`): o token do turno registrado no `ActiveTurnRegistry` cancela o token ligado ao turno;
  - nova mensagem que substitui o turno, e edição (que substitui o turno anterior);
  - exclusão da conversa (`DELETE /api/chat/conversations/{id}`), que cancela e aguarda, com limite, os turnos da conversa antes de apagá-la.
- Limites: 20 minutos por turno (`DetachedChatTurns.DefaultMaxDuration`, o mesmo limite de segurança de um trabalho de pesquisa, acima dos 10 minutos de pesquisa, que só tiram as ferramentas). O relógio do limite é o `TimeProvider` injetado. Ao estourar, o texto já escrito é salvo como resposta, seguido da frase fixa "Passei do tempo limite e esta resposta ficou incompleta."; sem texto, só a frase (`ResearchTimeLimit.WithSafetyNotice`). Trabalhos de pesquisa seguem a mesma regra; o limite de turnos pendentes e o de turnos ativos do registro continuam os mesmos; encerramento do servidor cancela todos os turnos e espera até 10 segundos.
- Um mesmo `turnId` não roda duas vezes: enquanto estiver ativo, o novo pedido recebe `409 turn_already_used`. Assim a resposta é salva uma única vez.
- `GET /api/chat/conversations/{id}` traz `runningTurnIds`: os turnos que ainda rodam no servidor para aquela conversa. É a mesma fonte que uma futura notificação fixa no celular deve usar.

## Comportamento no cliente (`ChatView.vue`)

- Queda de conexão depois do aceite (`TypeError` ou `AbortError` com o turno aceito): nenhum erro é mostrado, o texto não volta ao campo de digitação e a resposta parcial some da tela. A conversa é relida; enquanto `runningTurnIds` tiver o turno, aparece "A Aegis está respondendo." e a conversa é relida a cada 2,5 segundos. Quando a resposta é salva, ela aparece uma única vez.
- Sair da tela com um turno aceito só encerra a requisição local. O turno continua no servidor. Turnos ainda não aceitos continuam sendo parados como antes.
- Parar (botão de parada) cancela no servidor também os turnos que rodam sem fluxo local, pelo `DELETE /api/chat/turns/{id}`.
- Enquanto há turno em segundo plano, o campo não envia nova mensagem (igual a um turno ativo).

## Edição e memória

- Edição de mensagem (`editar-mensagem.md`): o registro cancela o turno anterior da conversa, como antes; a mensagem substituída só é ocultada na aceitação do novo turno.
- Extração de memória: o caminho do turno e a persistência do job não mudaram; o turno só muda de dono do cancelamento.

## Testes

- `DetachedChatTurnsTests` (servidor): queda de leitura não cancela e a resposta é salva uma vez; parada explícita cancela a chamada ao modelo e não salva resposta; excluir a conversa cancela o turno; mesmo `turnId` é recusado enquanto roda; limite de duração termina com `TimeoutException` e nada salvo; encerramento cancela os turnos. `DroppedConnectionAnswerIsSavedInPostgres` repete a queda com PostgreSQL real (roda com `backend-test.sh`/`backend-test2.sh`, que definem a conexão de teste).
- `chat-detach-browser.mjs` (Chromium real, servidor falso): queda no meio da resposta sem erro e sem texto de volta ao campo; resposta salva aparece uma vez; reabrir o app com turno em execução mostra "A Aegis está respondendo." e depois a resposta; parada explícita cancela e não duplica texto.
- Antes da mudança, o mesmo teste de navegador falha na primeira etapa (o aviso de execução não existe e a queda mostrava erro).

## Limites conhecidos

- A notificação fixa no celular existe (veja `aviso-de-resposta-em-andamento.md`).
- Resposta digitada que falha no servidor depois de o app sair (erro do provedor ou desligamento do servidor): é salvo o texto já escrito mais uma frase fixa ("Tive um problema e não consegui terminar esta resposta."), uma única mensagem. Se o app ainda está lendo, nada é salvo e só o aviso de erro dele aparece, para a mesma frase não aparecer duas vezes. Parada explícita, edição, turno novo e exclusão da conversa não salvam nada.
- Fala do anúncio no chat digitado (`ChatView.vue`): depois do anúncio, o resto é falado também quando a reprodução do anúncio falhou ou foi trocada por outro áudio que já terminou. Se o anúncio não foi ouvido inteiro, a resposta toda é lida de novo (repetir é melhor que perder texto). Fica em silêncio só depois de um pare explícito, com a fala automática desligada, com o app escondido ou em outra conversa. Teste: `chat-speech-browser.mjs`.
- O limite de 20 minutos é fixo para todos os modelos e ferramentas (atalho declarado no código).
- Não verificado: celular Android real com a página suspensa pelo sistema, e a retomada depois de reinício do servidor com turno em andamento (o turno não sobrevive a reinício do processo; ao encerrar, ele é cancelado e nada é salvo).
- Não verificado no aparelho físico: o comportamento de `AbortError`/`TypeError` do WebView do Android ao suspender a página.
