# Sentinels e Gmail

Com o Gmail conectado, peça uma vez pelo chat ou pela voz “Ative o
acompanhamento geral do Gmail”. A Aegis acompanha os novos acontecimentos da
caixa e publica avisos na conversa **Acompanhamento geral do Gmail**. Repetir
o pedido reaproveita o acompanhamento e seu histórico. É possível consultar,
pausar e reativar pelo chat ou pela voz. A ativação e a retomada começam no
estado atual da caixa. O intervalo padrão é de cinco minutos.

Um pedido como “Fica de olho na resposta do estágio até sexta” cria um
acompanhamento específico. Ele pode ter um horário de encerramento e avisa na
conversa do pedido. O histórico continua disponível depois que o prazo acaba.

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

Uma mudança material gera uma mensagem na conversa e usa a entrega já existente
nos Nodes. Respostas de recebimento, alterações de leitura e repetição do mesmo
fato ficam no histórico. Ler a mensagem do Gmail, receber o aviso, reconhecê-lo e
confirmar a conclusão são estados independentes. O modelo recebe os dados do
e-mail como evidência sem ferramentas disponíveis. O diagnóstico mantém a
referência, a hora e o motivo da decisão.

O acompanhamento geral e um específico podem reconhecer o mesmo e-mail. O
primeiro aviso fica na conversa em que foi emitido. O outro acompanhamento
registra que o fato já foi comunicado. O mesmo critério vale se um deles só
confirmar o fato numa rechecagem.

Se o Gmail desconectar, a Aegis informa o incidente na conversa. A reconexão
reinicia a leitura do acompanhamento geral no estado atual da caixa e preserva
a preferência de pausa. Fontes novas podem implementar o mesmo contrato de
cursor, observações e rechecagem.
