# Sentinels e Gmail

Com o Gmail conectado, peça uma vez pelo chat ou pela voz “Ative o
acompanhamento geral do Gmail”. A Aegis acompanha os novos acontecimentos da
caixa e publica avisos na conversa **Aegis**. Repetir
o pedido reaproveita o acompanhamento e seu histórico. É possível consultar,
pausar e reativar pelo chat ou pela voz. A ativação e a retomada começam no
estado atual da caixa. O intervalo padrão é de cinco minutos.

No Android, ao tocar no link de um e-mail, a Aegis tenta abrir a conversa
no app do Gmail. Se o Gmail não puder receber o link, o navegador abre o
mesmo endereço. [Abertura de links no Android](https://developer.android.com/training/package-visibility/use-cases)

Um pedido como “Fica de olho na resposta do estágio até sexta” cria um
acompanhamento específico. Ele pode ter um horário de encerramento e também
avisa na conversa **Aegis**. O histórico continua disponível depois que o prazo
acaba.

## Como a Aegis decide se vale avisar

O Gmail combina sinais de leitura, interação e assunto para marcar mensagens
importantes. O Outlook usa relações e interações e reduz a prioridade de e-mail
em massa. A Aegis prioriza a caixa inteira e exige uma consequência concreta
para avisar. [Marcadores de importância do Gmail](https://support.google.com/mail/answer/186543?hl=en) · [Caixa de Entrada Destaques do Outlook](https://support.microsoft.com/en-us/outlook/what-is-focused-inbox-1).

A avaliação combina o que o e-mail diz com instruções do proprietário, memórias
autorizadas e trechos relacionados de conversas recentes ou lembretes. Uma
obrigação ou risco claro no próprio e-mail também pode justificar aviso.
Respostas de recebimento e atualizações de baixo impacto ficam em silêncio.
Um aviso exige uma citação literal que sustente a conclusão. O contexto pessoal
usado na avaliação é limitado e fica redigido na auditoria.

## Execução e avisos

O motor guarda um cursor por fonte e confirma a página somente após salvar suas
decisões. O Gmail entrega alterações pelo histórico em vez de reenviar a caixa de
entrada a cada consulta. Quando o cursor vence, o conector restabelece a linha de
base em silêncio. O histórico registra essa recuperação. [Sincronização Gmail](https://developers.google.com/workspace/gmail/api/guides/sync) · [Referência do histórico](https://developers.google.com/workspace/gmail/api/reference/rest/v1/users.history/list).

Um evento de fonte pode antecipar a próxima execução. Uma decisão que pede uma
checagem posterior mantém sua própria data, validade e referência. A rechecagem
consulta a fonte novamente. Uma execução interrompida volta à fila depois do
vencimento da reserva no banco. [Bloqueios no PostgreSQL](https://www.postgresql.org/docs/current/sql-select.html#SQL-FOR-UPDATE-SHARE).

Uma mudança material gera uma mensagem na conversa **Aegis** e usa a entrega
nativa dos Nodes. Respostas de recebimento, alterações de leitura e repetição do mesmo
fato ficam no histórico. Ler a mensagem do Gmail, receber o aviso, reconhecê-lo e
confirmar a conclusão são estados independentes. O modelo recebe os dados do
e-mail como evidência sem ferramentas disponíveis. O diagnóstico mantém a
referência, a hora e o motivo da decisão.

O acompanhamento geral e um específico podem reconhecer o mesmo e-mail. O
aviso aparece uma vez na conversa **Aegis**. O outro acompanhamento registra
que o fato já foi comunicado. O mesmo critério vale se um deles só
confirmar o fato numa rechecagem.

Se uma fonte precisar de autorização, a Aegis informa o incidente na mesma
conversa e inclui um link de reconexão quando o conector oferece um. No Gmail, o
link usa a entrada OAuth que gera um estado novo quando é aberta no navegador.
A reconexão reinicia a leitura do acompanhamento geral no estado atual da caixa
e preserva a preferência de pausa. Fontes novas podem implementar o mesmo
contrato de cursor, observações e rechecagem.

## Conversa contínua e notificações

A conversa **Aegis** abre ao iniciar o app e tem um atalho fixo na barra
lateral. Ela reúne texto e avisos dos Sentinels. Se o acompanhamento geral do
Gmail já tem uma conversa, o servidor usa o mesmo ID e mantém as mensagens
existentes. No ChatGPT, a conversa com o Dot reúne pedidos, respostas e
atualizações de trabalho em segundo plano.
[Conversa com o Dot](https://learn.chatgpt.com/docs/dots/channels)

Dizer “Aegis” para iniciar uma interação de voz abre uma conversa nova quando
o pedido é aceito. A continuação e a interrupção de uma sessão de voz em
andamento usam o contexto da própria sessão.

Ao abrir um aviso pelo push ou terminar de ouvi-lo no app, responda pelo campo
de mensagem ou pelo microfone do chat. O próximo envio usa o aviso aberto como
contexto na própria conversa. Um rascunho já iniciado conserva o contexto em
que foi escrito. Isso também vale para lembretes proativos que aparecem no
chat. A Apple associa a resposta ao conteúdo que acabou de ser anunciado.
[Responder a anúncios da Siri](https://support.apple.com/en-ie/102536)

O push traz um título específico e uma frase curta sobre o que mudou e o que
importa agora. A Aegis usa `gpt-6-luna` com `reasoning.effort=none` para redigir
a prévia a partir do resumo já validado pelo Sentinel. A prévia salva é
reutilizada entre dispositivos e tentativas de entrega. Em caso de falha, o
push usa o resumo validado. O link da fonte acompanha a mensagem no chat.

No exemplo do Projeto Horizonte, o título é **Prazo do Projeto Horizonte mudou**.
O corpo é **A entrega passou de 10 para 11 de dezembro, às 18h.**

Tocar na notificação abre a mensagem exata. No Fedora, o processo do Node
precisa estar em execução para receber os cliques do serviço de notificações,
inclusive quando a janela estiver fechada.

Notícias selecionadas e avisos excepcionais de clima usarão a mesma conversa
quando entrarem na v0.10.0.

[Lembretes falados](lembretes-falados.md) também usam a conversa **Aegis** e
aceitam reconhecimento ou adiamento pela voz.
