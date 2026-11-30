# Sentinels e Gmail

Pelo chat ou por voz, peça à Aegis para acompanhar um objetivo no Gmail.
Por exemplo, “Me avisa se o prazo do trabalho de cálculo mudar”. É possível
listar, ajustar, pausar, reativar e excluir o Sentinel e consultar seu histórico.
A primeira fonte é o Gmail já conectado à Aegis. O intervalo padrão é de cinco
minutos. Pausar e reativar abre um novo ponto de partida na fonte.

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

Se o Gmail desconectar, a Aegis informa o incidente na conversa. Depois de
reconectar a conta, reative o Sentinel se ele estiver pausado. Fontes novas podem
implementar o mesmo contrato de cursor, observações e rechecagem.
