# Aviso de resposta em andamento no celular

Decisão: enquanto a Aegis prepara uma resposta que demora, o celular mostra um aviso fixo e silencioso, não importa onde a pergunta foi feita (celular, Windows, Fedora, web ou um nó sem tela).

## Fonte única no servidor

- `AnswerWorkTracker` (`Aegis.Application/Turns/AnswerWork.cs`) é a única fonte de "a Aegis está respondendo na conversa X".
- Alimentada por: turnos digitados (`DetachedChatTurns`), turnos de mãos livres (`ChatController`, fluxo direto, via `TrackAnswerWork`) e pesquisa em segundo plano (lida da tabela `ResearchJobs`, estados `queued` e `running`; sobrevive a reinício do servidor).
- Lembretes, avisos proativos e jobs de memória não passam por ela.
- Só trabalho com mais de 5 s é anunciado (`AnnounceAfter`): respostas curtas terminam antes de alguém ler o aviso e piscariam na tela. O valor é uma escolha de produto, não vem de documentação. O anúncio sai no ciclo de 2 s seguinte, portanto entre 5 e 7 s.
- Quem foi anunciado sempre recebe o fim (`done`, `spoken`, `stopped`, `failed`). Trabalho que passa do limite do servidor (limite + 1 min) é encerrado como `stopped`.
- `GET /api/chat/answer-work` devolve a lista atual (id, conversa, fase) para o app conferir.

## Entrega

- Mensagem de dados FCM `answer.status`, só para nós que anunciam a capability `answer.status` (Android). Apps antigos não anunciam e nada é enviado a eles.
- Conteúdo: ids, fase, número de sequência e prazo. Nenhum texto de pergunta ou resposta.
- Vida de 1 minuto. Prioridade alta só quando o celular vai mostrar algo (primeiro aviso e `done`); fases e fins silenciosos vão com prioridade normal.
- O banco de dados não muda.

## Celular

- `AnswerStatusModel` guarda o estado (JVM testável) e `NodeAnswerStatus` desenha. Canal próprio de importância baixa, sem som nem vibração, notificação em andamento, indeterminada, com texto genérico ("A Aegis está preparando a resposta", "A Aegis está pesquisando", "A Aegis está preparando N respostas"). Na tela de bloqueio aparece só "Aegis".
- Toque abre a conversa (uma só) ou o app (várias).
- Um fim que chega antes do início vence (o id fica lembrado por 24 h). Sequência antiga é ignorada. Reinício do celular descarta os trabalhos (as notificações somem com ele). Fim perdido: `setTimeoutAfter` no prazo do servidor, e o modelo também descarta pelo prazo.
- Escondido enquanto o app está aberto na conversa. O app (`App.vue`, só Android) informa a conversa aberta e a lista do servidor ao abrir, ao voltar ao app e quando a conversa muda; só consulta a cada 5 s enquanto o servidor lista trabalho e o app está visível (parado ou escondido, sem relógio); o celular remove o que o servidor não lista mais (exceto notícias com menos de 15 s). Ao sair do app, o aviso volta.
- Resposta pronta: não existia aviso de "pronta" (a `conversation.notify` é aviso proativo). Em `done`, se o dono não está na conversa, aparece "A resposta está pronta" (dispensável, silencioso, uma por resposta; repetição não duplica). Respostas faladas por mãos livres (`spoken`), paradas e falhas não geram esse aviso. Um resultado de pesquisa que o mãos livres falou neste celular também não gera: o celular sabe o que falou (`NodeAnswerStatus.heard`), na ordem em que o "pronta" do servidor chegar, e apaga um aviso de pronta já mostrado. O aviso fixo e o de pronta da mesma resposta nunca aparecem juntos (o fim tira a resposta da lista antes de mostrar o aviso). Aproximação: o aviso fixo e o de pronta são duas notificações, não a mesma transformada.
- Respeita a permissão e o canal desligado: sem permissão nada é mostrado. O aviso do microfone não mudou.
- Novo comando do app para o Android: `node_answer_view` (ACL em `node-identity.json`, JNI `answerView` no R8).

## Referências

- FCM, prioridade de mensagens no Android (https://firebase.google.com/docs/cloud-messaging/android-message-priority), lida em 2026-12-28: prioridade alta é para conteúdo visível e urgente; mensagens altas que não geram notificação visível são rebaixadas (janela de 7 dias por instalação); com notificações desligadas também são rebaixadas; prioridade normal pode atrasar no Doze. Por isso só início e "pronta" vão com prioridade alta.
- Canais de notificação, Android 14 e ongoing, permissão `POST_NOTIFICATIONS` (Android 13+): páginas em developer.android.com/develop/ui/views/notifications. Nesta execução a leitura automática dessas páginas não devolveu o trecho útil; os pontos usados (canal de importância baixa sem som, permissão do Android 13 já tratada por `granted`, usuário poder dispensar notificação "ongoing" de app sem serviço em primeiro plano a partir do Android 14) não foram reconfirmados na fonte e ficam como pendência de conferência.
- Padrão adotado por apps de chat e entrega: notificação de progresso silenciosa com fim explícito e prazo próprio.

## Limites e não feito

- Limite de pesquisa: descrito em `docs/v0.9.0/background-research.md` (agora também corta a rodada nativa do provedor).
- Testado: servidor (origens, curtas sem aviso, fim sempre enviado, push falho, reinício de pesquisa, prazo, payload FCM sem texto), JVM (ordem, prazo, vários, visível, reinício, reconciliação). Não testado em aparelho real nem com FCM real.

## Fim da notificação (prioridade e vida)

- O fim (`done`, `spoken`, `stopped`, `failed`) vive o mesmo tempo que a notificação que ele apaga: até o prazo do servidor mais a margem (FCM e verificação do próprio celular). Antes, vivia 1 minuto e, com o celular parado (Doze), expirava antes de chegar e a notificação ficava até cerca de 21 minutos.
- O fim de um trabalho que foi anunciado (só esses recebem fim) vai com prioridade alta, para sumir na hora também em celular ocioso.
- Compromisso: o FCM pode rebaixar mensagens de prioridade alta que não resultam em notificação visível, e o fim só apaga uma. Se houver rebaixamento, o fim volta à prioridade normal e chega na próxima janela do Doze, o que a vida longa já cobre.
- Reinício do servidor com resposta digitada em andamento: o controle em memória se perde, o celular não recebe o fim e a notificação some pelo próprio prazo ou ao abrir o app.
