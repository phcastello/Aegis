# Sentinels

## Gmail

Com o Gmail conectado, peça uma vez pelo chat ou pela voz “Ative o
acompanhamento geral do Gmail”. A Aegis acompanha os novos acontecimentos da
caixa e publica avisos na conversa **Aegis**. Repetir
o pedido reaproveita o acompanhamento e seu histórico. É possível consultar,
pausar e reativar pelo chat ou pela voz. A ativação e a retomada começam no
estado atual da caixa. O intervalo padrão é de cinco minutos.

O acompanhamento geral reúne as mudanças relevantes em um resumo do Gmail.
O primeiro item inicia uma janela de 15 minutos. Novos itens entram no mesmo
resumo até o fim da janela, sem adiar a entrega. O resumo diz o que
aconteceu, sem cabeçalho e sem contar itens. Avisos do mesmo tipo viram uma
frase que cita só o que muda entre eles, com um link por e-mail logo abaixo.
O push e a voz usam essas mesmas frases. Se o mesmo fato mudar mais de uma
vez na janela, o resumo traz a atualização mais recente e o histórico
preserva as decisões. Uma janela muito cheia pode gerar mais de um resumo
para manter o tamanho das mensagens limitado. Veja
[Avisos curtos e que valem a interrupção](#avisos-curtos-e-que-valem-a-interrupção).

Um risco já em curso ou uma ação com prazo confirmado nos próximos 30
minutos gera aviso assim que a Aegis a detecta. O e-mail precisa trazer um
trecho que sustente essa urgência. Os acompanhamentos específicos continuam
a avisar assim que encontram a mudança solicitada. Pausar o acompanhamento
geral descarta os avisos ainda na fila e a retomada começa no estado atual da
caixa. O resumo é gerado no servidor para reduzir as interrupções também
na conversa e nos diferentes Nodes. [Agrupamento de notificações no Android](https://developer.android.com/develop/ui/views/notifications/group)

No Android, ao tocar no link de um e-mail, a Aegis tenta abrir a conversa
no app do Gmail. Se o Gmail não puder receber o link, o navegador abre o
mesmo endereço. [Abertura de links no Android](https://developer.android.com/training/package-visibility/use-cases)

Um pedido como “Fica de olho na resposta do estágio até sexta” cria um
acompanhamento específico. Ele pode ter um horário de encerramento e também
avisa na conversa **Aegis**. O histórico continua disponível depois que o prazo
acaba.

### Contas a pagar e rastreio de encomendas (Gmail geral)

Sem modelo extra: o mesmo JSON de avaliação traz `bill` ou `parcel` quando o e-mail é
uma conta com valor e vencimento ou uma atualização de encomenda. O código monta o aviso.

- **Conta:** "Conta de {emissor} de {valor} vence em {dd/mm}. Quer que eu crie um
  lembrete?". O valor sai como "R$ 123,45" em reais e com o código da moeda em
  outras moedas (ex.: "USD 12,00"). Aceita valores como 1.234,56, 1234,56,
  1,234.56 e 1234.56; um número ambíguo como "1.234" não monta o aviso. Nada é
  criado sozinho: o lembrete sai só se você aceitar no chat. Mesma conta (emissor,
  moeda, valor e vencimento) em outra conversa não avisa de novo. O emissor conta pela
  primeira palavra que não é genérica (sem "banco", "do", "companhia", "S.A.", "Ltda" etc.),
  então "ENEL" e "Enel SP" são o mesmo emissor. Nesta versão a chave mudou: uma conta já
  avisada antes pode aparecer uma vez de novo.
- **Encomenda:** avisa só quando o status muda para saiu para entrega, problema,
  retirada ou taxa, ou entrega. Pedido enviado (`shipped`) passa pelo modelo, que
  avisa só se o e-mail traz algo que muda o que você faz. Mesmo status duas vezes
  não avisa. Entrega fecha o rastreio: e-mails posteriores do mesmo código ficam em
  silêncio. Sem consulta à transportadora.
- **Validação:** se os campos de conta ou encomenda não passam na validação (valor
  ilegível, código de rastreio ausente, moeda inválida), o e-mail segue como um
  aviso comum do Gmail, com o resumo que o modelo escreveu. Nada é descartado em
  silêncio por causa do formato.
- Remetente silenciado ou bloqueado não chega ao modelo. Nenhum valor, código,
  comerciante ou assunto vai para o log.
- Limite conhecido: emissores diferentes que começam pela mesma palavra (ex.: "Banco do
  Brasil" e "Brasil Seguros") compartilham a chave e avisam uma vez só. Upgrade: lista de
  emissores conhecidos, se isso aparecer.

## Como a Aegis decide se vale avisar

O Gmail combina sinais de leitura, interação e assunto para marcar mensagens
importantes. O Outlook usa relações e interações e reduz a prioridade de e-mail
em massa. A Aegis prioriza a caixa inteira e exige uma consequência concreta
para avisar. [Marcadores de importância do Gmail](https://support.google.com/mail/answer/186543?hl=en) · [Caixa de Entrada Destaques do Outlook](https://support.microsoft.com/en-us/outlook/what-is-focused-inbox-1).

A avaliação combina o que o e-mail diz com instruções do proprietário, até
três memórias vigentes e trechos relacionados de conversas recentes ou
lembretes. A busca de memórias é textual e respeita a configuração de contexto
automático. Um nome no assunto e no domínio aparente do remetente pode ajudar
a recuperar memórias de uso antigo e de desinstalação mais recente. O modelo
recebe a data de validade inicial ou de criação da memória. A evidência do
aviso vem do próprio e-mail. O contexto pessoal fica oculto na auditoria.

Uma cobrança material inesperada ou um incidente dirigido à conta do usuário
pode justificar aviso pelo impacto direto. Um boletim crítico recebido do
aparente fornecedor também pode merecer aviso preventivo quando descreve um
risco concreto e ainda existe dúvida sobre o uso ou a exposição. Nesse caso,
o resumo pede que o usuário confira se o aviso se aplica. Uma memória de
desinstalação encerra o vínculo com um risco restrito ao programa instalado.
Para riscos sobre conta ou dados, importa se a conta ainda existe. Notícias
genéricas de segurança, assuntos alarmistas e atualizações de baixo impacto
ficam em silêncio. O cabeçalho de remetente serve como indício para busca,
com verificação da origem feita pelo usuário no serviço quando necessário.
O aviso aponta para a mensagem original no Gmail.
[Boletins de segurança por produto e gravidade](https://www.microsoft.com/en-us/msrc/faqs-security-update-guide) ·
[Alertas de segurança de conta](https://support.google.com/accounts/answer/6063333)

## Avisos curtos e que valem a interrupção

Cada aviso é uma frase curta com o fato novo e o nome que o identifica. O
pedido ao modelo declara esse limite e proíbe explicar o que é óbvio naquele
tipo de mensagem, como dizer que um convite pode ser aceito ou recusado.
Prazo, valor e ressalva entram só quando mudam o que o proprietário faz. O
código continua aceitando até 400 caracteres, para que um aviso mais longo
não seja descartado.

No acompanhamento geral, o modelo responde três perguntas antes de decidir:

- O proprietário já sabe disso porque ele mesmo acabou de provocar o e-mail?
  Compra, cadastro, pedido e confirmação do que ele fez contam. Evento de
  segurança da conta nunca conta como sabido.
- É um estado passageiro cujo próximo e-mail costuma chegar em minutos e cuja
  falta importaria, como pagamento pendente ou em análise numa compra? Pedido
  recebido, inscrição recebida e processamento iniciado confirmam o que ele
  fez: não esperam, ficam em silêncio.
- O que ele perde se não for avisado agora?

Se ele já sabe e não perde nada, o e-mail fica em silêncio com o motivo
`already_known`. Um aviso urgente e um aviso preventivo de segurança não passam por esse filtro. Se o modelo não
devolver as respostas, vale a decisão que ele tomou. Os acompanhamentos
específicos não usam as perguntas.

Um estado passageiro espera 30 minutos pelo próximo e-mail, com o motivo
`awaiting_follow_up`. O prazo é o critério dado pelo proprietário: avisar de
um pagamento pendente só faz sentido se a confirmação não chegar. Enquanto a
espera dura, o fato aparece no histórico que o modelo recebe ao avaliar um
e-mail de outra conversa. Se esse e-mail continua o mesmo processo, o modelo
reutiliza a chave do fato e a espera termina com `resolved_by_follow_up`, sem
aviso. O e-mail novo é julgado pelas regras normais: a confirmação do que ele
fez fica em silêncio e uma recusa é novidade. Ao fim da espera, a Aegis lê
primeiro os e-mails novos, se já for hora de consultar a caixa. Se nada
chegou, ela relê a conversa no Gmail e informa ao modelo quanto tempo esperou. O aviso só sai se
o estado pendente ainda tiver consequência e o processo normalmente não levar
mais que a espera, e entra no resumo seguinte; nessa chamada o modelo só
responde avisar ou silêncio, sem nova espera. Um e-mail novo na mesma conversa
encerra a espera sem nova chamada (`resolved_by_follow_up`). O aviso fica
cancelável até ser entregue: uma confirmação lida em qualquer sondagem antes
disso o substitui. O modelo usa uma chave de fato que nomeia o serviço e o
pedido, e vê a conversa de cada e-mail. A espera vale por até seis horas. Uma conversa que não existe mais termina em
silêncio.

Ao fechar uma janela com 2 a 16 avisos, uma chamada a `gpt-6-luna` com
`reasoning.effort=none` junta os avisos do mesmo tipo. Ela recebe só os
textos já validados, numerados, e devolve as frases com um rótulo por item,
como `abempet/docker`. O servidor recusa a resposta inteira se um item faltar
ou se repetir, se uma frase tiver link, os caracteres `<`, `>`, `[`, `]` ou mais de 400 caracteres,
ou se trouxer um número que não está nos avisos daquela frase. Os links vêm
sempre da referência guardada pelo servidor. Uma frase que não traz o rótulo de um
item a recusa; um rótulo que não aparece no próprio aviso vira **Abrir no
Gmail**. Um aviso que fica sozinho mantém o texto original. A chamada acontece antes da gravação,
fora do bloqueio do banco, e o texto só é usado se os avisos entregues forem
exatamente os mesmos. Com um aviso só, com mais de 16 ou em qualquer falha,
cada aviso mantém seu parágrafo e seu link.

No caso que motivou a mudança, quatro convites viram uma frase: “Você foi
convidado para colaborar nos repositórios abempet/docker, abempet/site,
abempet/api e abempet/app.” Abaixo dela ficam os quatro links, cada um com o
nome do repositório.

A voz lê as frases que cabem em 400 caracteres, na ordem do resumo, e o push
usa o título **Gmail** com o mesmo texto. O que não couber fica na conversa.
Links e rótulos ficam fora da fala, também nos avisos imediatos.

O que não foi verificado: o comportamento dos prompts foi testado apenas com
respostas simuladas. Não houve execução contra o modelo real nem contra uma
caixa de e-mail real. Falta observar em uso se o modelo responde bem às três
perguntas, se reutiliza a chave do fato no e-mail seguinte e se junta os
avisos como pedido.

Referências e o que sustentam:

- Frase curta e sem redundância. [Alexa: Be Brief](https://developer.amazon.com/en-US/alexa/alexa-haus/design-principles/be-brief) pede respostas que caibam em um ou dois fôlegos e sem informação redundante. [Google: Learn about conversation](https://developers.google.com/assistant/conversation-design/learn-about-conversation) afirma que falar demais é tão pouco cooperativo quanto falar de menos.
- Citar só o que diferencia os itens. [Google: List](https://developers.google.com/assistant/conversation-design/list) pede títulos curtos, sem repetir palavras entre os itens, e desaconselha listas de um item só.
- Um aviso por grupo de eventos iguais. [Android: grupo de notificações](https://developer.android.com/develop/ui/views/notifications/group) reúne os e-mails novos em um grupo cujo resumo traz parte do texto de cada um. [Apple: Notifications](https://developer.apple.com/design/human-interface-guidelines/notifications) pede para não enviar várias notificações sobre a mesma coisa.
- Silêncio para o que ele já vê ou não exige ação. A mesma página da Apple cita o Mail, que não notifica a mensagem nova quando o app está em primeiro plano. [Android: Notifications](https://developer.android.com/design/ui/mobile/guides/home-screen/notifications) desaconselha notificar operações que não pedem envolvimento do usuário.
- Urgência verdadeira decide o momento. [Apple: Managing notifications](https://developer.apple.com/design/human-interface-guidelines/managing-notifications) separa o que pode esperar um resumo do que exige atenção imediata.
- O essencial na fala e o detalhe na tela. [Google: Informational statements](https://developers.google.com/assistant/conversation-design/informational-statements) pede o essencial na fala, o detalhe na parte visual e nenhuma redundância entre as duas.
- O que já é curto não precisa de resumo. Os [resumos de notificações do Pixel](https://support.google.com/pixelphone/answer/16691280) não são gerados para mensagens breves.

As páginas da Alexa sobre listas e a do Google sobre afirmações informativas
sugerem dizer o tamanho de uma lista antes de lê-la. Aqui os nomes já mostram
quantos são e o proprietário pediu que não houvesse contagem.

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
lateral. Ela reúne texto e avisos dos Sentinels. Os divisores de dia e o horário
de cada mensagem seguem o fuso local do dispositivo. Se o acompanhamento geral do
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

Nos avisos imediatos, o push traz um título específico e uma frase curta sobre
o que mudou e o que importa agora. A Aegis usa `gpt-6-luna` com
`reasoning.effort=none` para redigir a prévia a partir do resumo já validado
pelo Sentinel. A prévia salva é reutilizada entre dispositivos e tentativas de
entrega. Em caso de falha, o push usa o resumo validado. No resumo do Gmail, o
título é **Gmail** e o corpo é o texto lido pela voz. O link da fonte acompanha
a mensagem no chat.

No exemplo do Projeto Horizonte, o título é **Prazo do Projeto Horizonte mudou**.
O corpo é **A entrega passou de 10 para 11 de dezembro, às 18h.**

Tocar na notificação abre a mensagem exata. No Fedora, o processo do Node
precisa estar em execução para receber os cliques do serviço de notificações,
inclusive quando a janela estiver fechada.

## Notícias de tecnologia
Peça “Ative o acompanhamento de notícias de tecnologia” pelo chat ou pela
voz. Um único Sentinel reúne os assuntos de interesse. Você pode pedir,
por exemplo, mais novidades de chips para IA e execução local, ou menos
notícias de investimento. Pedir para retomar sem indicar temas conserva
o perfil. A pausa guarda o perfil e o histórico.

**Fontes.** Feeds oficiais: OpenAI, Google DeepMind, AMD (RI), Microsoft
Research, NVIDIA e Hugging Face. Feeds editoriais: Ars Technica, The Register,
Tom's Hardware, The Verge, TechCrunch, MIT Technology Review, IEEE Spectrum,
CNBC, The Decoder, Quanta Magazine e The New Stack. Meta (`about.fb.com/news/feed/`,
RSS verificado em 2026-12-18) é o newsroom da empresa inteira, não só IA; entra com o mesmo
critério das demais. Anthropic, DeepSeek e Meta AI não têm feed de notícias a partir deste
host (2026-12-18): o único feed oficial da Anthropic é o de releases do SDK Python, que é
changelog e não foi adotado sem aceite do proprietário. VentureBeat respondeu com desafio
anti-bot (HTTP 429), também em 2026-12-18. Microsoft Source,
NVIDIA newsroom e 9to5Mac ficaram de fora porque grande parte dos links
aponta para outros domínios.

**Quem decide: o prompt.** O modelo decide se vale avisar, guiado pelo prompt
de seleção. O código não repete esse julgamento com regras próprias: confere só a
estrutura da resposta. Silêncio é o padrão e nunca há mais de dois avisos por dia.
Notícias selecionadas na mesma rodada chegam em uma única mensagem, com um parágrafo e as fontes de cada uma, na ordem da seleção; a fala lê só os resumos. Uma notícia isolada segue como antes.
**Afirmação de parte.** Quando a notícia é uma afirmação de uma empresa que o
anúncio não prova (prova matemática, descoberta, recorde, benchmark, apuração
anônima), o prompt manda dizer isso. Título e resumo apresentam o fato como
afirmação, com “diz”, “afirma” ou “alega”, e o resumo cita quem afirma.
Exemplo: a prova da conjectura de Schanuel é anunciada pela OpenAI, então o
aviso diz “A OpenAI afirma ter provado…”, nunca “A OpenAI provou…”. Essa é a
decisão do proprietário de 2026-12-16. Um lançamento oficial comum não é afirmação.
**O que o código garante.**
- A resposta é JSON com `stories`. Um bloco ```json é aceito e campos desconhecidos
  são ignorados. Resposta ilegível vira `model_output_invalid`, e o cursor fica
  para a próxima rodada perguntar de novo.
- `factKey` e `materialKey`: minúsculas ASCII com letras, números, hífen e sublinhado.
- Título de 3 a 55 caracteres. Resumo de até 400 caracteres em texto simples, sem
  links, markdown ou marcações.
- `sources`: de 1 a 4 números de matérias recebidas. Os links mostrados são os
  URLs dessas matérias, nunca URLs escritos pelo modelo.
- Duplicata: mesma `factKey` na rodada, estado já avisado ou link já avisado.
**Por que uma rodada ficou em silêncio.** Toda rodada registra um resultado:
`round_selected` com `stories_selected`, ou `round_silent` com um motivo, como
`daily_limit_reached`, `feeds_unavailable`, `no_fresh_articles`,
`unchanged_snapshot`, `nothing_proposed`, `all_rejected` (nenhuma proposta passou
na estrutura: `invalid_keys`, `invalid_title`, `invalid_summary` ou
`sources_unresolved`, registrados no log), `all_duplicates`, `model_output_invalid`, `evaluation_timeout`
(prazo da rodada) ou `evaluation_failed` (erro do modelo ou do feed). O resultado mais
recente aparece em `lastRound` na lista de Sentinels, e o histórico guarda as
mudanças de resultado. Uma repetição do mesmo resultado só atualiza a hora.
O log registra cada rodada, cada proposta rejeitada com seu motivo e a falha
de cada feed (nome e tipo de erro).

**Limites e custo.** A rodada roda a cada seis horas, com no máximo dois avisos
em 24 horas. Cada feed entrega até 16 entradas das últimas 48 horas. Cada
chamada ao seletor recebe até 70 artigos, com o trecho de até 860 caracteres.
Medido pelo revisor com 90 artigos: 34 a 39 mil tokens de entrada. Com 70, o pior
caso fica em cerca de 26 a 30 mil tokens de entrada, com prompt e histórico. Com quatro rodadas por dia, o custo é de até quatro chamadas
diárias.

**Referências e motivo.** [AGENTS.md, regras de prompts](../../AGENTS.md) pedem
prompt curto, testes com itens parecidos e testes com fatos já conhecidos. A
atribuição existe porque o proprietário pediu que um anúncio de empresa, ou uma
apuração com fontes anônimas, diga quem afirma (decisão de 2026-12-16). O
seletor indica as matérias por número, no mesmo espírito da [citação por bloco
de texto da API da Anthropic](https://platform.claude.com/docs/en/build-with-claude/citations#custom-content-documents).
A regra de republicação segue a [orientação do Google News](https://support.google.com/news/publisher-center/answer/9606800?hl=en).
O caso AMD e Taalas serve de referência de relevância, com o
[anúncio da AMD](https://ir.amd.com/news-events/press-releases/detail/1296/amd-acquires-taalas-to-advance-compute-solutions-for-rapidly-growing-ai-inference-market)
e a [cobertura do The Register](https://www.theregister.com/systems/2026/08/06/amd-acquires-ai-chip-startup-taalas-to-boost-inference-performance-by-etching-models-into-silicon/5284344).

Avisos excepcionais de clima também usarão a mesma conversa.

[Lembretes falados](lembretes-falados.md) também usam a conversa **Aegis** e
aceitam reconhecimento ou adiamento pela voz.

## Alertas meteorológicos do INMET

Fonte `weather_alert`, criada como um Sentinel comum com `sources: ["weather_alert"]`
e intervalo padrão de 180 minutos. Lê `https://apiprevmet3.inmet.gov.br/avisos/ativos` com
User-Agent de navegador e considera `hoje` e `futuro` (deduplicados por `id`), alertas
ativos ou que começam em até 24 h e cujo `fim` ainda não passou.

Regras do proprietário (implementadas em `WeatherAlertSource.cs`):
- Só o alerta vermelho (`id_severidade` 8) avisa. Laranja (7) gera decisão silenciosa
  `below_severity` quando o polígono cobre um centro de casa ou o último ponto salvo (sem
  pedir ponto novo); amarelo (6) não gera registro.
- Um aviso sai quando o proprietário está dentro do polígono do alerta (`Polygon` ou
  `MultiPolygon`, sem margem) e fora de todas as casas (`Place` do tipo `property`, com
  seus círculos ou os herdados do pai). Sem casas cadastradas, basta estar dentro do polígono.
- Fora do polígono: depois que o alerta começa, decisão `outside_area`, final para aquele
  alerta, sem aviso ao chegar. Antes do início nada é gravado; a rodada volta no horário de início.
- Alerta vermelho já decidido (`notified` ou `outside_area`) não pede localização. Sem alerta
  vermelho pendente, não há pedido de ponto nem rechecagem para ele.
- Dentro do polígono e de uma casa: rodada `inside_house`, não final; volta em 30 minutos
  e avisa se um ponto posterior estiver fora da casa e ainda dentro do polígono.
- A localização usa o último ponto se tiver até 900 s e precisão até 200 m. Senão pede
  um novo ponto por `PlaceService.RefreshAsync`, até 3 vezes na mesma rodada. Sem ponto
  útil, nenhuma decisão é gravada (`location_unavailable`) e a rodada volta em 15 minutos.
  Classificação incerta em uma casa também vale como localização desconhecida.
- Cada alerta recebe uma decisão por nível (`weather:{id}:red` ou `:orange`); repetições,
  mudanças de `updated_at` e a mesma informação nas seções `hoje` e `futuro` não avisam de novo.
- O texto é montado de forma determinística em pt-BR, sem chamada a modelo, e cita o INMET.
Rechecagem antecipada: sem localização confirmada volta em 15 minutos; dentro de uma casa
ou laranja tocando o local volta em 30 minutos. A antecipação só vale se for antes
do próximo intervalo normal.
Motivos de rodada silenciosa: `source_unavailable`, `location_unavailable`, `inside_house`,
`no_alert_to_notify`. Aparecem em `LastRound` da listagem. Decisões: `below_severity`, `outside_area`.
Limites conhecidos: o link do aviso aponta para a página pública de avisos do INMET,
`https://avisos.inmet.gov.br/` (conferida em 18/12/2026), e não para o alerta específico, porque o feed só oferece
o alerta individual em XML; os centros de cada círculo valem como casa; o teste do polígono é ponto
em polígono sobre latitude e longitude, sem projeção nem margem. Dentro de casa, a rodada repete a cada 30 minutos enquanto o alerta
vermelho durar. Dois Sentinels de clima para o mesmo alerta avisam uma vez: o segundo grava a decisão
silenciosa `duplicate_alert`. A checagem vale para todos os Sentinels de clima, porque a
instalação tem um único proprietário; alertas diferentes avisam cada um uma vez.

## Avisos de mudança no Google Agenda

Ativação: `sentinel_create` com `sources: ["google_calendar"]` e o objetivo do proprietário. O intervalo padrão é de 15 minutos e pode ser alterado no chat, como nos outros Sentinels.

O que avisa:
- Mudança feita numa agenda que não é do proprietário (compartilhada), inclusive num evento que ele mesmo organizou.
- Convite novo de outra pessoa, com início nas próximas 48 horas.
- Mudança feita por outra pessoa num evento que o proprietário organizou, em agenda própria com outros editores (ou quando a permissão não pode ser lida). Por limite da Google, o aviso não diz quem fez a mudança.
- Cancelamento de evento que estava nas próximas 48 horas, exceto eventos que o proprietário organizou em agenda própria sem outros editores.
- Mudança de início, fim ou dia inteiro, quando o horário antigo ou o novo cai nas próximas 48 horas. Isso inclui um evento que entrou na janela vindo de mais adiante.
- Mudança de local ou de título, nas mesmas condições.
- Convite novo ou mudança de horário, numa agenda própria, que sobrepõe outro compromisso do proprietário em agenda própria: o aviso cita um deles e diz se há outros no mesmo horário. Eventos de agendas compartilhadas não entram nem recebem a nota. Regras de contagem e limites em [agenda-conflitos.md](agenda-conflitos.md). Várias ocorrências de uma série, avisadas juntas, não recebem essa nota.
- Várias ocorrências de uma mesma série alteradas na mesma rodada viram um único aviso ("3 ocorrências").

O que não avisa:
- Mudanças feitas pela própria Aegis (auditoria de ações de calendário com sucesso, com o mesmo evento e até 5 minutos de diferença do horário gravado pelo Google; sem horário, o último dia. A agenda principal é gravada como `primary`, e a auditoria casa com ela).
- Eventos que o proprietário organizou, numa agenda que é só dele, quando nenhum outro usuário, grupo ou domínio tem permissão de editor ou proprietário. Ele fez a mudança, então não precisa de aviso. Num cancelamento, o organizador vem do estado guardado, porque a Google costuma omiti-lo em eventos excluídos.
- Mudanças só de descrição, respostas de participantes, lembretes, cores e demais campos fora da lista acima.
- Agendas de feriados. Só as agendas legíveis (dono, editor ou leitor) entram no acompanhamento.
- Mudanças fora das 48 horas, antes e depois da janela.

Permissão nova: leitura das permissões de cada agenda própria (`https://www.googleapis.com/auth/calendar.acls.readonly`, método `acl.list`). Sem essa permissão, a Aegis não sabe se outra pessoa edita a agenda e avisa mesmo assim, registrando o motivo `calendar_acl_unknown` uma vez. Para conceder, reconecte a conta Google pelo fluxo de conexão do chat (`calendar_create_connect_link`); passos em `artifacts/calendar-sentinel/owner-steps.md`. A resposta de permissões fica no cursor por 6 horas.

Como funciona:
- Primeira leitura de cada agenda: grava a base, sem aviso (`calendar_baseline`). A ativação em si não lê a agenda.
- Leitura inicial com `events.list`, `singleEvents=true`, `showDeleted=true`, `orderBy=startTime`, `timeMin` (um dia atrás) e `timeMax` (60 dias à frente). Esses limites só são enviados na leitura sem token, porque a Google recusa `timeMin`, `timeMax` e `orderBy` junto com `syncToken`.
- Rodadas seguintes: leitura incremental com `syncToken`, `singleEvents=true`, `showDeleted=true`. O token da última página vale para a próxima rodada.
- Leitura completa de novo a cada 24 horas, e sempre que não há token. Ela compara com a base gravada, então uma mudança perdida entre duas rodadas ainda aparece, e eventos que entraram nos 60 dias são incluídos.
- Limite de 20 páginas por leitura (5.000 eventos). Se a série for maior, a rodada guarda o que foi lido, os mais próximos primeiro, e tenta de novo na rodada seguinte (`calendar_window_truncated`). A fonte não falha a cada rodada.
- Resposta `410 Gone` ao usar o token: a agenda é lida de novo por completo e a nova base é gravada sem aviso (`calendar_resynced`). Se a agenda não existir mais (`calendar_not_found`), só essa agenda é deixada de lado; as outras seguem.
- Código decide o que mudou. O modelo só recebe o fato pronto (título, horário e o que mudou), sem descrição, participantes nem links. Sem mudança relevante, o modelo não é chamado (`calendar_no_change`).
- Cada versão de um evento tem um id estável (agenda, evento e `updated`). A mesma mudança não avisa duas vezes.
- O estado fica no cursor da fonte (`sentinel_source_states.Cursor`): token por agenda, data da última leitura completa, resposta de permissões e o recorte dos eventos de um dia atrás até 60 dias à frente, com `iCalUID`, transparência, recusa e tipo. Até 5.000 entradas. Não há migração nova.
- Cursor da versão anterior (versão 1, sem esses campos) não é lido: a primeira rodada refaz a base com leitura completa, sem aviso (`calendar_baseline`).

Escopo do OAuth: `calendar.events` (eventos), `calendar.calendarlist.readonly` (lista de agendas) e `calendar.acls.readonly` (permissões). O último é novo e entra no próximo pedido de conexão Google.

Motivos de rodada: `calendar_baseline`, `calendar_no_change`, `calendar_resynced`, `calendar_unavailable` (falha de leitura, sem mudar o cursor), `calendar_window_truncated` (série maior que a leitura permitida), `calendar_acl_unknown` (permissão de agenda não lida), `window_capacity` (recorte acima de 5.000 entradas). Quando há aviso candidato, a rodada é `calendar_changes`.

Referências: guia de sincronização do Google Calendar (https://developers.google.com/calendar/api/guides/sync), referência de `events.list` (https://developers.google.com/calendar/api/v3/reference/events/list), `acl.list` (https://developers.google.com/calendar/api/v3/reference/acl/list) e o recurso ACL (https://developers.google.com/calendar/api/v3/reference/acl). Decisão de sincronização por polling e não por webhook: o servidor da Aegis só é acessível pela VPN privada do proprietário, então o Google não consegue chamar a Aegis.

Limites conhecidos:
- Detecção por polling: o aviso pode atrasar até um intervalo.
- Google não informa quem alterou um evento. Por isso, em agenda própria com outros editores, um evento organizado pelo proprietário gera aviso mesmo que ele tenha feito a mudança.
- Agendas compartilhadas podem trazer mudanças de terceiros que o proprietário não tem interesse em ver.
- Não há teste com a conta Google real: as chamadas HTTP são validadas com fakes. O formato do 410, de `organizer.self`, de `updated`, de `recurringEventId` e das permissões (`acl.list`) precisa de validação em homologação com a VPN ativa.
- Se o recorte for perdido (por exemplo em reset do Sentinel), a primeira rodada refaz a base sem aviso.
- Com várias agendas grandes, o recorte total pode passar de 5.000 entradas; o excedente (os mais distantes) não entra no recorte e pode parecer convite novo quando entrar na janela.
- A lista de parâmetros proibidos com `syncToken` foi conferida na referência oficial (`timeMin`, `timeMax`, `orderBy`, `q`, `updatedMin`, `iCalUID` e as propriedades estendidas), e a chamada incremental não os envia. Validar na homologação mesmo assim.

## Avisos do GitHub

Fonte `github`, criada como um Sentinel comum com `sources: ["github"]` e intervalo padrão de 5 minutos (editável pelo chat, como os demais). Lê `GET /notifications` com `all=false` e `participating=false`, ou seja, notificações não lidas de participação e de não participação. Só faz leituras: nunca marca notificação como lida e não altera nada no GitHub.

- Avisa só o que importa para o proprietário agora. A decisão é do modelo, com base em título, tipo, motivo e repositório. Não há lista fixa de motivos.
- O modelo é chamado só para thread nova ou cujo `updated_at` avançou. Resposta `304` ou lista sem mudança não chama o modelo nem busca mais dados.
- Primeira rodada após a ativação só registra a linha de base e não avisa. Mudanças entre a ativação e a primeira rodada não avisam.
- Linha de base: o cursor guarda o maior `updated_at` visto. Threads não mais novas que ele (inclusive as não lidas de antes da ativação, que a API devolve de novo em cada `200`) nunca vão ao modelo.
- Observação: `id da thread:updated_at`. A mesma atualização nunca avisa duas vezes.
- Respeita `X-Poll-Interval`, `Retry-After` e `X-RateLimit-Reset`. Lê no máximo 3 páginas de 50 threads por rodada; as demais só voltam quando a lista muda.
- `403` vira `rate_limited` só com `Retry-After` ou `X-RateLimit-Remaining: 0`; sem esses cabeçalhos é `github_unauthorized` (token sem escopo ou inválido).
- Motivos de rodada silenciosa: `no_changes`, `github_not_configured`, `github_unauthorized`, `rate_limited`, `source_unavailable`, `too_many_notifications`.
- Link do aviso: a página `https://github.com/notifications`.

Configuração do proprietário:

1. Crie um token clássico em GitHub > Configurações > Developer settings > Personal access tokens > Tokens (classic) > Generate new token (classic).
2. Marque o escopo `notifications`. Marque `repo` só se quiser notificações de repositórios privados.
3. Defina uma validade.
4. Guarde o valor no `.env` do servidor como `AEGIS_GITHUB_TOKEN=` e publique com o `publish-dev`. A publicação leva a chave para a API quando ela ainda não tem uma; reiniciar o container não basta.

Sem o token, a ativação recusa a fonte e a Aegis informa o que criar. Não cole o token no chat nem em logs.

Não verificado nesta versão: o escopo mínimo exato para ler notificações e se `repo` é necessário para repositórios privados. Confirme com um teste manual antes de publicar. A documentação do GitHub recomenda tokens fine-grained; o token clássico foi mantido por pedido do proprietário.
Motivo do polling em vez de webhook: o servidor permanece fechado para a internet externa.

## Tarefas programadas

Uma tarefa é um Sentinel com a fonte `task`. Você pede no chat, por exemplo: "acompanha o andamento do Six Invitational 2027 e me avisa do que for importante". A Aegis cria a tarefa e confirma na conversa. Ela não cria tarefa por conta própria.

- Em horários combinados, a Aegis pesquisa na internet pública com a mesma busca do chat e lê as páginas com `read_public_page`. Não tem outra ferramenta: não envia mensagem, não altera dados e não entra em contas.
- A pesquisa é feita pelo modelo, que decide o que é importante para você. Não há lista fixa de assuntos. O aviso diz quem afirma cada coisa que não se prova sozinha (anúncio da própria organização, por exemplo).
- Silêncio é o padrão. Quando nada novo vale um aviso, a rodada termina sem avisar e registra o motivo: `nothing_new` (o modelo não trouxe fato algum), `facts_rejected` (trouxe fatos, mas todos foram recusados pela validação: chave inválida, texto inválido ou sem fonte https lida), `all_duplicates` (todos já foram avisados), `daily_limit_reached`, `model_output_invalid` e outros.
- Os fatos novos de uma rodada saem em um único aviso, com os textos juntos e as fontes de todos. Um login pedido sai à parte. Um limite diário conta esse aviso como um só.
- Fatos já avisados no mesmo estado não se repetem. Se o estado mudou, a Aegis avisa de novo.
- Cada aviso traz as fontes indicadas pelo modelo, cada uma com link https. A Aegis confere a forma do link, mas ainda não confere se a página foi mesmo lida nessa rodada.
- Se uma página útil exigir conta, a Aegis avisa uma vez por site e pergunta como você quer tratar. Não guarda senha nem tenta entrar.

Frequência e limite mudam só no chat, com `sentinel_update`:

- Intervalo: de 1 minuto a 31 dias (`intervalMinutes`, até 44640). Padrão de 1440 minutos, uma vez por dia. Pesquisa semanal é só uma tarefa com intervalo de 10080.
- Intervalo menor que 60 minutos é aceito, mas a Aegis avisa na conversa que isso gasta mais e gera mais avisos, e pergunta se você quer manter.
- Limite de avisos por dia: não existe por padrão, e todos os avisos são entregues. Para limitar, peça no chat (`maxNoticesPerDay`). Para remover, peça para tirar o limite (`clearNoticeLimit`).
- Quando há mais de 10 tarefas ativas, a Aegis avisa, mas não recusa a criação.

Referências e condições de uso:

- ChatGPT Tasks (página oficial de tarefas programadas): criação por pedido no chat, editar, pausar e excluir pelo painel; limite de tarefas ativas por plano; uma vez por dia no plano gratuito e até uma vez por hora nos pagos. Lido em 2026-12-17; confirme antes de citar.
- Gemini, "Schedules in Gemini Apps" (página oficial): criação por pedido, até 10 agendamentos ativos ao mesmo tempo; editar pelo chat; pausar e excluir pela página de agendamentos.
- Motivo da escolha: a Aegis já tinha o ciclo de Sentinels (fila, histórico, rodadas e avisos). Uma tarefa é só uma nova fonte nele, sem tela de configurações nova.

Não verificado nesta versão: a checagem de que cada fonte foi lida, o comportamento com páginas que bloqueiam leitura automatizada, a qualidade de avisos com dados reais e o custo medido por rodada (a estimativa é de 10 a 30 mil tokens de entrada, sem medição). Conflitos com a agenda ficam para uma etapa posterior.
