# Lembretes e tarefas (v0.11.0, etapa 1)

Uma tarefa é a coisa a fazer, com ou sem horário. O lembrete é o momento, ou o
lugar, em que a Aegis chama você para ela. Não há um segundo sistema: a tarefa e o
lembrete são a mesma linha, e tudo o que já existia continua funcionando.

Esta página descreve o desenho inteiro da etapa e marca o que cada entrega já
faz. O texto de decisão, com as razões técnicas, está no desenho da etapa.

## O que você pediu

1. Separar **Feito** de **Vi**. O que você só viu continua aberto.
2. Insistir só quando precisa. O urgente insiste até você responder, o resto volta no máximo uma vez.
3. Adiar do seu jeito: "quando eu chegar em casa", "hoje à noite", "amanhã", além de minutos.
4. Notar um hábito abandonado e perguntar uma vez se é para pausar.
5. Um lembrete com vários itens, marcados um a um.
6. Lugar com tempo: "15 minutos depois de eu chegar em casa". Se você sair antes, não toca na rua e a contagem recomeça quando voltar.
7. O que faltava: repetição anual, vários horários no mesmo dia e mudar vários de uma vez.

Fora do escopo: pontos, sequências, cores de prioridade, resumo diário do que está
aberto, despensa e refeições. A lista de compras é a etapa 2 e reaproveita os itens.

## Entregas

| Entrega | O que traz | Situação |
|---|---|---|
| 1 | Feito, Vi e tarefa sem horário | Pronta, neste registro |
| 2 | Insistência do urgente e volta única do comum | Pronta, neste registro |
| 3 | Adiar do seu jeito e mudar vários | Pronta, neste registro |
| 4 | Vários itens em um lembrete | Pronta, neste registro |
| 5 | Repetição anual e vários horários | Pronta, neste registro |
| 6 | Lugar com tempo e adiar para um lugar | Pronta, neste registro (falta o teste no celular) |
| 7 | Hábito abandonado | Depois |
| 8 | Responder na notificação do Fedora | Pronta, neste registro |

## Entrega 1: Feito, Vi e tarefa sem horário

### Como você vê

- **Feito** fecha a tarefa, mesmo antes da hora. Some dos outros aparelhos.
- **Vi** só cala o aviso. A tarefa continua aberta, com o selo "Vista".
- **Adiar 10 min** segue igual.
- A notificação do Android e do Windows tem agora três botões: **Feito**, **Vi** e **Adiar 10 min**. No Android ela continua fixa até você responder. Tocar no corpo abre a tela no lembrete.
- O aplicativo antigo (.52 e v0.10.0) mostra **OK** e **Adiar 10 min**. O **OK** dele vale como **Vi**.
- Uma tarefa **sem horário** nunca toca. Ela fica guardada na seção "Em aberto" até você dar Feito ou marcar um horário. Na tela, "Novo lembrete" aceita o horário vazio ("Deixe vazio para guardar sem horário").
- **Desfazer** (no histórico, em tarefas feitas) reabre a tarefa como vista e calada. Se o horário dela ainda não chegou, ela volta agendada no mesmo horário e toca nele (com uma versão nova do aviso); o mesmo vale para a ocorrência de uma série. Uma espera por lugar ou um retorno que existia antes do Feito não volta: o Feito já os desfez.
- **Lembretes antigos sem resposta.** Os que tocaram (ou não chegaram) antes de 2027-01-02 03:00 UTC, quando as tarefas começaram, e nunca foram respondidos não contam como "Em aberto": aparecem no Histórico como "Reconhecido" e fora da lista de abertos da conversa. Ainda dá para dar Feito neles. Lembretes ainda agendados, tarefas sem horário e séries não mudam.
- Depois que o lembrete tocou você pode **editar o texto** e **cancelar**. Os botões da notificação que já estava na barra continuam valendo depois da edição.

### A tela

Seções: **Em aberto** (tocou, vista, não chegou, sem horário), **Agendados**,
**Recorrentes** e **Por lugar**. O interruptor "Mostrar histórico e cancelados"
acrescenta o **Histórico**: feitas, sem resposta, canceladas e reconhecidas antigas.

| Selo | Quando aparece |
|---|---|
| Tocou | tocou e ainda não foi respondida |
| Vista | você deu Vi; a tarefa segue aberta |
| Sem horário | guardada sem data |
| Agendado | o horário ainda não chegou |
| Não chegou | o aviso não foi entregue |
| Feita | você deu Feito |
| Reconhecido | OK de antes da v0.11.0, ou lembrete antigo que tocou antes de 2027-01-02 03:00 UTC e ficou sem resposta; fica no histórico |

Sem internet, **Feito**, **Vi** e **Adiar 10 min** ficam guardados no aparelho e são
enviados quando a conexão volta ("Resposta salva neste dispositivo e aguardando
confirmação do servidor"). As outras ações pedem conexão: "Sem conexão. Tente de
novo quando a internet voltar."

### Por voz e chat

- "Já fiz" é Feito e fecha a tarefa. "Vi" só cala o aviso.
- "Anota que eu preciso pagar o boleto" guarda uma tarefa sem horário, sem exigir aparelho com notificação. Se ele disse "me lembra", a Aegis guarda e pergunta quando.
- "Cancela os da faxina" e "já fiz esses dois" mexem em vários de uma vez: a Aegis lista, depois responde a todos. Um erro não desfaz os outros, e ela diz qual falhou. A lista de compras não entra nisso: ela não aparece na lista de tarefas da conversa, e dar horário, Feito, adiar ou cancelar nela pelas ferramentas de lembrete é recusado com a indicação de usar `shopping_list`. "Cancela todos" deixa a lista como estava e diz isso no resultado.
- O aviso falado fica registrado na conversa, então "já fiz" funciona logo depois dele, sem listar antes.

### Regras que valem para todos os aparelhos

- **Ciclo.** Feito e Vi valem enquanto a resposta vier do toque atual ou de uma volta dele, mesmo que o texto tenha sido editado depois. Uma resposta de um toque anterior ao ciclo é recusada. Adiar uma tarefa que você já viu exige o estado exato que você estava vendo.
- **Sem horário e esperando lugar** usam uma data-sentinela (1º de janeiro de 9999) para o servidor antigo continuar lendo o banco. Essa data nunca toca e nunca aparece como horário.
- **Lista.** `GET /api/nodes/reminders` sem `v` devolve o que os aplicativos antigos conhecem, sem as tarefas sem horário. Com `v=2` devolve todas, na ordem: tocou, vista, não chegou, esperando e sem horário; depois as agendadas por hora; depois o histórico.

### Banco

Uma migração só, `ReminderTasks`, para as oito entregas. Só acrescenta colunas,
índices parciais e uma chave estrangeira que zera ao apagar a regra. Não apaga,
não muda tipo e não reescreve dados. As colunas das entregas 2 a 7 já existem, mas
só a entrega 1 as usa (`SeenAt`, `DoneAt` e o estado do ciclo).

### Aplicativos antigos

| O quê | Como fica |
|---|---|
| Notificação | Mesmo pacote: OK e Adiar 10 min |
| OK | Vale como Vi. Na tela antiga aparece "Reconhecido"; na nova, como "Vista" |
| Lista | Mesmo formato, sem as tarefas sem horário |
| Ocorrência expirada | Aparece como "Cancelado" |

Voltar o servidor para a imagem anterior é seguro até a entrega 4: só entram colunas novas. A partir da entrega 5 não é mais, veja abaixo.

## Entrega 2: insistência

O que você não responde volta, e só o que não pode esperar insiste.

- **Urgente** (cerveja no freezer, remédio, buscar alguém) volta até 12 vezes: a cada 5 minutos nas 6 primeiras e a cada 15 minutos nas 6 seguintes, duas horas ao todo. Volta também de madrugada. A fala noturna continua exigindo fone.
- **O resto** volta uma vez, 30 minutos depois. Se isso cair entre 22h e 7h, volta às 7h. O primeiro toque nunca espera o silêncio.
- **Qualquer resposta encerra**: Feito, Vi, adiar ou cancelar. Se não houver resposta, a tarefa fica aberta e calada, com o selo "Sem resposta".
- **Quem decide** é a Aegis, ao criar: só marca urgente se você pedir insistência ou se esquecer causar prejuízo em poucas horas. Na dúvida, não marca. Você muda por voz ("agora é urgente") ou no interruptor **Insistir até eu responder**, no lembrete e na série. A tela mostra o selo "Insiste".
- **Volta de verdade**: o servidor adia a tarefa para o mesmo instante, com um número de apresentação novo. A notificação antiga sai e entra a nova, e a fala segue as regras de sempre (casa, silêncio, fone). Se o celular estava desligado e a entrega falhou, a volta acontece do mesmo jeito.
- **Resposta sem internet**: um Feito dado no celular antes da volta chega depois com o número antigo. Ele vale, porque a volta faz parte do mesmo ciclo, e encerra a tarefa ao sincronizar. Só um adiamento abre ciclo novo e torna a resposta antiga um conflito.
- **Série**: quando o aviso de hoje toca pela primeira vez, o de ontem que ficou sem resposta sai da barra e vai para o histórico como "Sem resposta". Isso só acontece quando o de hoje **toca**, não quando é criado. Ocorrência adiada que ainda não tocou fica como está.

Aplicativos antigos (.52 e v0.10.0) não precisam mudar: a volta chega como uma notificação nova no lugar da anterior, com OK e Adiar 10 min.

## Entrega 3: adiar do seu jeito e mudar vários

- **Adiar na tela** abre um menu, com o dia e a hora de cada opção: **10 min**, **1 hora**, **Hoje à noite** (20h; some depois das 20h), **Amanhã** (9h) e **Escolher hora**. Vale para o que tocou e para o que você só viu. O botão da notificação continua sendo **Adiar 10 min**.
- **Selecionar** põe uma caixa em cada tarefa aberta e uma barra com **Feito**, **Adiar** e **Cancelar** (este pede uma confirmação). A tela repete o pedido para cada tarefa e diz o resultado: "3 mudaram. 1 não mudou." Uma falha não desfaz as outras.
- **Por voz**: "adia pra hoje à noite" vira `reminder_action` com `snooze` e `until`; "adia pra amanhã" também. O `snooze` leva exatamente um entre `minutes` (1 a 1440) e `until` (horário com fuso, no futuro, até 366 dias). "Hoje à noite" é 20h e "amanhã" é 9h; se as 20h já passaram, a Aegis pergunta. Até 20 tarefas por vez; a resposta diz quais mudaram e quais não.
- **Séries**: `reminder_series_change` recebe `seriesIds` (1 a 20) e usa a revisão atual, sem `expectedRevision`. `update` vale para uma série só.
- **Servidor**: `POST /api/nodes/reminders/{id}/actions` aceita `until` no adiar. Com `until`, `snoozeMinutes` é ignorado. A rota da notificação (com token) não aceita `until`. O adiar com `until` abre ciclo novo, como qualquer adiamento.
- **Sem internet**, só o adiar de 10 minutos fica guardado no aparelho. Adiar para um horário escolhido pede conexão: "Sem conexão. Tente de novo quando a internet voltar."
- **Ainda não existe** (entrega 6): "Quando eu chegar em…" no menu e `place` no adiar.

## Entrega 4: vários itens em um lembrete

- **Um lembrete, vários itens.** "Dá sachê pras gatas, estende as roupas e dá uma geral" vira uma tarefa, "Tarefas de casa", com 3 itens. Até 20 itens, de 1 a 80 caracteres.
- **Marcar um a um.** Na tela, cada item é uma caixa na linha da tarefa. Por voz, "já dei o sachê" marca o item 1 (`reminder_action` com `tick` e `items`). Desmarcar é `untick`. **Marcar o último item fecha a tarefa**, como o Feito. **Feito** na notificação ou na tela fecha a lista toda; **Desfazer** devolve as marcas como estavam.
- **O aviso cita só o que falta**: "Tarefas de casa: estender as roupas e dar uma geral". É o texto da notificação e da fala, em todos os aplicativos, antigos e novos, sem mudar o pacote da notificação. O texto inteiro tem de caber em 600 caracteres; por isso o servidor recusa, e nunca corta.
- **Editar.** Trocar a lista mantém a marca dos itens cujo texto não mudou. Lista vazia remove os itens. Mudar só o título mantém a lista. Editar depois de tocar não quebra os botões da notificação já postada.
- **Séries.** A série guarda só os textos; cada ocorrência nasce com tudo desmarcado. Marcar uma ocorrência não marca a série.
- **Tela**: o editor de lembrete e o de recorrência ganham "Itens" (um por linha). Sem internet, marcar um item pede conexão: a fila do aparelho guarda só Feito, Vi e Adiar 10 min.
- **Servidor**: `items` (lista de textos) em `POST` e `PATCH /api/nodes/reminders` e em `/api/nodes/reminder-series`. Campo ausente preserva a lista; `items: []` limpa. `tick` e `untick` só na rota da tela (`POST /api/nodes/reminders/{id}/actions`, com `items` = números a partir de 1), pedem a revisão exata, e a rota da notificação não os aceita. A visão do lembrete traz `items: [{number, text, done}]`; com o Feito, todos saem como feitos sem reescrever a lista.
- **Ferramentas**: `items` em `reminder_create`, `reminder_update`, `reminder_series_create` e `reminder_series_change`; `tick` e `untick` em `reminder_action` (um lembrete por vez).
- **Ainda não existe** (entrega 6): `items` na regra por lugar.

## Entrega 5: repetição anual e vários horários

- **Anual.** "Todo 12 de março" é uma série `yearly` com mês e dia. **29 de fevereiro** só toca em ano bissexto, do mesmo jeito que o dia 31 pula os meses curtos. Dá para repetir a cada 2 anos ou mais. Dia que não existe no mês (30 de fevereiro, 31 de abril) é recusado. Também é recusado 29 de fevereiro quando nenhum dos anos escolhidos é bissexto (por exemplo, a cada 2 anos a partir de 2027).
- **Vários horários no mesmo dia.** "Remédio às 8, 14 e 20" é uma série com o horário principal e até 5 horários a mais (`moreTimes`), todos diferentes. Cada horário toca uma vez por dia, em ordem. Vale para série diária, semanal, mensal e anual.
- **A quantidade conta toques**, não dias: com 3 horários, "4 ocorrências" são os 3 de um dia e o primeiro do dia seguinte. O mesmo vale para o número que identifica cada ocorrência.
- **Mudar a série no mesmo dia.** Com um horário só, vale a regra de sempre: trocar as 8h pelas 9h depois de tocar às 8h não toca de novo no mesmo dia. Com vários horários, cada horário é conferido sozinho, então os que ainda não tocaram continuam valendo.
- **Tela**: o editor de recorrência ganha "Anual" (mês e dia) e "Adicionar horário" (até 5) e o rótulo da série diz, por exemplo, "Anualmente, dia 12 de março às 09:00" ou "Diariamente às 08:00, 14:00 e 20:00".
- **Chat e voz**: `reminder_series_create` e `reminder_series_change` aceitam `frequency: "yearly"` com `month` e `monthDay`, e `moreTimes`.
- **Aplicativos antigos**: a série anual aparece como mensal (rótulo) e salvar a edição dela é recusado; ela toca certo. Editar na tela antiga uma série com vários horários **apaga os horários a mais**.
- **Voltar o servidor à imagem anterior não é mais seguro** se existir série anual ou com vários horários: a imagem antiga não entende a regra e o trabalhador de lembretes para. Antes de voltar, cancele essas séries pela imagem nova (veja `docs/operacao-privada.md`).

## Como foi verificado (entrega 5)

- Servidor: a próxima data em 12/03 todo ano, 29/02 (2028 e 2032), intervalo de 2 anos, data-base depois do dia no primeiro ano, `count` de séries anuais; 3 horários em ordem com o número contando toques, `count` de 4 parando no quarto, vários horários em série semanal; regras inválidas recusadas; ida e volta pelo JSON guardado. Em banco descartável: com as 8h já tocadas, acrescentar 14h e 20h à série cria a de 14h no mesmo dia (sem a mudança pularia para o dia seguinte).
- Tela: rótulos (anual, a cada 2 anos, vários horários) e a comparação de "alterações não salvas" do editor.
- **Não verificado**: o modelo pedir `yearly` e `moreTimes` sozinho (exige chamadas pagas); Android e Windows não mudaram. **Não testado em aparelho.**

## Como foi verificado (entrega 4)

- Servidor: 21 itens, 81 caracteres, item vazio e anúncio acima de 600 recusados, sem criar nada; anúncio com 1, 2 e 3 itens pendentes; notificação entregue com o anúncio; marcar o último fecha e Desfazer mantém as marcas; Feito não reescreve a lista; revisão velha dá conflito; números inválidos e `items` fora de `tick` recusados; edição mantém as marcas; série nasce desmarcada e editar os itens troca os das ocorrências futuras; ferramentas e rota (cliente antigo sem `items` mantém a lista).
- Tela: teste de navegador com as caixas (`tick` e `untick` com o número) e o editor (itens por linha, 21 itens recusados), mais teste do texto do editor.
- Rust: `tick` e `untick` não entram na fila sem internet.
- **Não verificado**: se o modelo separa bem as tarefas de um pedido em itens (exige chamadas pagas). Android e Windows não mudaram: a notificação só traz o texto novo. **Não testado em aparelho.**

## Como foi verificado (entrega 3)

- Servidor: `until` em linha que tocou e em linha vista; `until` ignora `snoozeMinutes` e só vale com `snooze`; limites (agora, 1 segundo, 366 dias, 366 dias e 1 segundo); exatamente um entre `minutes` e `until`; 20 selecionados com um inválido dão 19 mudanças e a falha dita; `seriesIds` com um id desconhecido; `update` em duas séries recusado; o zero não contorna a revisão da rota. A prova em PostgreSQL descartável do chat de séries foi ajustada ao contrato novo.
- Tela: teste de navegador na janela de configurações real, com o relógio em 19:59 e 20:01 (as opções do menu), o horário que vai ao servidor, o lote com uma falha, o lote de adiar e o cancelamento com confirmação. Capturas escuras em 360, 390 e 1280 px.
- Rust: o adiar com `until` não entra na fila sem internet.
- **Não verificado**: se o modelo escolhe `until` certo para "hoje à noite" e "amanhã" (exige chamadas pagas). `scripts/eval_completion_intent.py` ainda usa o contrato antigo de `reminder_series_change`; não foi rodado nem atualizado, porque roda com modelo pago.

## Como foi verificado (entrega 2)

- Servidor, com relógio falso: 12 voltas nos intervalos certos e parada; 1 volta do comum; 22:30 vira 7h; servidor parado durante a noite; cada resposta encerra; resposta antiga dentro do ciclo vale e depois de um adiamento não; entrega que falhou ainda volta; ligar e desligar o urgente depois do toque; expiração na série só quando a próxima toca.
- Ferramentas: `urgent` em criar, alterar lembrete e criar série, e a frase do prompt.
- Tela: teste de navegador com o interruptor, o selo "Insiste" e o selo "Sem resposta".
- **Não verificado**: se o modelo classifica bem "cerveja no freezer", "remédio", "regar as plantas" e "ligar pro João". Isso exige chamadas pagas ao modelo, que não foram feitas. Só o critério escrito no prompt e na ferramenta foi conferido.
- Android e Windows não mudaram nesta entrega: a notificação nova de cada volta já substitui a anterior pelo número de apresentação. **Não testado em aparelho.**

## Como foi verificado (entrega 1)

- Servidor: testes de estado, ciclo, ações, ferramentas de chat e lista, e uma prova em PostgreSQL descartável (a migração, a ordem da lista e a reivindicação do trabalhador).
- Tela: testes de seção e de fase, mais um teste de navegador com a tela real.
- Android: teste unitário dos três botões e da fila. Windows: o pacote de notificação foi alterado, **não testado em aparelho**.
- Os testes de instrumentação do Android (`notificationFrameworkTest`) foram atualizados para os três botões, mas só o GitHub os executa.

## Entrega 6: lugar com tempo e adiar para um lugar

### Como você vê

- **"15 minutos depois de eu chegar em casa"**, **"uma hora depois de eu sair da faculdade"**: a tarefa fica em "Esperando: chegar em Casa" e só toca quando a espera acaba **e o celular não mostra que você já foi embora**. Se você sair antes, não toca na rua, e a contagem recomeça quando você voltar.
- **"Quando eu chegar em casa depois das 18h"**: chegando às 17:30, toca às 18:00 se você ainda estiver lá. Chegando depois das 18h, toca na hora.
- **Urgente e itens por lugar**: uma regra de lugar aceita "insistir" e uma lista de itens, como o lembrete comum.
- **Adiar para um lugar**: no menu Adiar, "Quando eu chegar" lista seus lugares; por voz, `reminder_action` com `snooze` e `place`. Vale a **próxima** chegada. Se você já está no lugar, só depois de sair e voltar; a resposta diz isso. A regra criada para isso não aparece em "Por lugar": aparece na própria tarefa, como "Esperando: chegar em Casa". Feito, cancelar ou adiar a tarefa encerra a regra.
- **"Quando eu chegar" simples não muda**: continua avisado pelo próprio celular, inclusive sem internet.

### Como funciona

- Só vale o caminho novo quando a regra tem espera, horário mínimo, itens, insistência ou nasceu de um adiar. O celular só informa a chegada ou a saída; a tarefa espera no servidor e o trabalhador de lembretes decide.
- A hora do toque é o maior entre (momento da chegada + espera) e o horário mínimo. Chegar de novo antes do toque **recomeça a contagem**. Sem espera pendente e com a chegada de menos de 5 minutos, toca na hora.
- Quando a hora chega, o servidor olha a última posição do celular, de até 2 minutos. Se ela mostra que você **não está** no lugar (numa regra de chegada) ou que você **está** nele (numa regra de saída), não toca e espera a próxima chegada. Se confirma, ou se a posição é incerta, toca. Sem posição recente, pede uma ao celular e tenta de novo a cada minuto, até 30 vezes; depois espera a próxima chegada. A tarefa continua visível como "Esperando".
- A regra de uma vez só termina sozinha depois que a tarefa acaba (tocou, ficou Feita ou foi cancelada). Cancelar uma série enquanto uma ocorrência espera por um lugar também termina a regra e a libera no celular. Uma regra "toda vez" continua.
- Para o celular não parar de vigiar, o servidor manda essas regras como repetidas. Por isso o celular precisa da versão nova (`geofence.monitor` versão 2): com um celular antigo, criar a regra é recusado com "Atualize a Aegis no celular para usar espera, horário mínimo, itens ou insistência por lugar", e nada é criado.
- Limites: espera de 1 a 1440 minutos; horário mínimo só em regra de uma vez, no futuro.
- Voltar o servidor à imagem anterior não é seguro com regra desse tipo ativa: cancele-as antes.

### A regra dos 30 minutos no celular (decisão)

Hoje, quando o Android avisa uma chegada sem posição e a última posição tem mais de 30 minutos, o celular pede uma confirmação rápida (12 segundos). Sem posição nesse tempo, a chegada é descartada. **Deixei como está.** Motivo: amolecer a regra, guardando a chegada sem confirmação para o servidor conferir depois, faria o servidor tocar com base numa posição "incerta" (o passo acima toca quando a posição é incerta), o que pode tocar na rua. Fazer certo pede um evento marcado como "não confirmado" e o servidor exigindo posição **dentro** do lugar, nos dois lados (celular e servidor). Isso é uma mudança de protocolo maior que esta entrega. O teste do emulador "Native ENTER creates one durable occurrence" continua imprimindo a decisão registrada; não mexi nessa mensagem.

### Aplicativos antigos

- Tela antiga: a tarefa em espera não tem horário, e editar só o texto mantém a espera (testado no servidor). Escolher um horário novo troca a espera por esse horário. Não conferi por execução como a tela .52 mostra essa tarefa.
- Celular antigo: continua com as regras simples de sempre.

## Como foi verificado (entrega 6)

- Servidor (banco de memória e PostgreSQL): ficou o tempo e toca; saiu antes e não toca, e a contagem recomeça; horário mínimo; "saiu há 1 hora" avisado com atraso; saída com o celular de volta no lugar; sem posição (pede de novo, desiste em 30); urgente e itens tocam na hora; chegada antiga ainda arma; evento repetido e fora de ordem; Feito encerra a regra de uma vez e não a repetida; regra cancelada solta a tarefa; celular antigo recusa; o manifesto manda regra quieta como repetida; adiar para lugar (regra escondida, próxima chegada toca, fora do ciclo não cria regra, celular antigo não cria nada); duas conexões ao mesmo tempo fazem uma só tarefa.
- Kotlin: a regra quieta cria o evento sem postar nada e continua armada. Rust: adiar com lugar não vai para a fila sem internet. Tela: caixas de espera e horário, menu "Quando eu chegar" e rótulo "Esperando: chegar em Casa" (navegador).
- **Não testado em aparelho**: chegar e ficar; chegar, sair antes e voltar. O caminho real do Android (evento nativo, manifesto com versão 2, rearme ao sair) só foi verificado por leitura e por testes de lógica.
- **Não verificado**: o modelo pedir `delayMinutes`, `notBefore` e `place` sozinho (exige chamadas pagas).
## Entrega 7: hábito abandonado

Se a pergunta falhar, o toque que já aconteceu continua valendo e o servidor registra um aviso no log com o identificador da série (nunca o texto).

- **Quando pergunta.** Logo depois do primeiro toque de uma ocorrência de série, o servidor conta os toques da série desde o último respondido com **Feito** (ou com um OK de antes da v0.11.0). Só **Vi** não conta como resposta, e a ocorrência que foi trocada pela do dia seguinte ("Sem resposta") conta como sem Feito. O que você cancelou não conta. Se são **5 ou mais** e o mais antigo tocou há **5 dias ou mais**, ela pergunta, uma vez, no chat: `"Remédio" está há dias sem Feito. Pauso?`. A frase é fixa, sem modelo, e chega como aviso proativo.
- **Cinco toques em dois dias** (série de 3 por dia) não perguntam. Série pausada ou cancelada não pergunta.
- **Não repete.** O servidor grava o carimbo `HabitAskedAt` na série na mesma transação da mensagem, então a 6ª vez, outro reinício ou outro toque ficam em silêncio. Um **Feito** em qualquer ocorrência da série limpa o carimbo; só um novo abandono pergunta de novo.
- **"Sim"** usa as ferramentas que já existem (`reminder_series_list` e `reminder_series_change`) para pausar.
- **Tela**: enquanto o carimbo está gravado e a série está ativa, o cartão da série mostra a mesma frase com o botão **Pausar** ao lado. O campo `habitAskedAt` vem na lista de séries.
- **Sem migração.** A coluna `HabitAskedAt` nasceu na entrega 1.
- **Se a pergunta falhar**, o toque já entregue não é desfeito; a pergunta é tentada de novo no próximo primeiro toque.

### Como foi verificado (entrega 7)

- Servidor (`ReminderHabitTests`, 9 testes): 4 toques não perguntam; 5 em 5 dias perguntam uma vez e o 6º fica em silêncio; 5 toques em 2 dias não perguntam; Feito no meio zera a contagem; OK antigo conta como resposta e só Vi não; cancelado por você não conta; série pausada não pergunta; Feito limpa o carimbo e um novo abandono pergunta de novo; o primeiro toque pelo processador real pergunta e um segundo passo não repete. Desligados o limpar do carimbo e o "expirado conta", dois testes falham.
- Tela: `tests/reminder-tasks-browser.mjs` confere a frase e o botão Pausar só na série com carimbo.
- **Não verificado**: a pergunta chegando no celular e na voz em aparelho real.

## Entrega 8: responder na notificação do Fedora

### Como você vê

- A notificação do lembrete no Fedora ganha os mesmos três botões do celular e do Windows: **Feito**, **Vi** e **Adiar 10 min**. Clicar no corpo abre a Aegis no lembrete.
- A notificação fica até você responder, ou até a resposta chegar de outro aparelho. Não some mais em 5 minutos.
- Quando o lembrete volta, a notificação nova toma o lugar da anterior. Se você respondeu no celular, a do Fedora fecha.
- Se a resposta não chegar ao servidor (sem internet), aparece: "Não consegui enviar. Responda na tela Lembretes."

### O que depende do seu Fedora

- Os botões só existem se o servidor de notificações do ambiente gráfico informar que aceita ações. O GNOME e o KDE costumam informar. Sem isso o Fedora não se oferece para receber lembretes e tudo fica como era: só a tela e a fala.
- A conferência é feita quando a Aegis abre. Se ela abrir antes de o ambiente gráfico estar pronto, o Fedora não se oferece naquela sessão; basta fechar e abrir a Aegis.
- Sem internet, a resposta dada na notificação **não** espera na fila como no Android e no Windows: o Fedora não tem essa fila. Por isso o aviso acima.

### Como foi verificado (entrega 8)

- Testes em Rust: a regra de "só com ações", os três botões e o corpo, a chamada enviada (a mesma do Windows), a troca da notificação na volta, o fechamento na retirada e o bloqueio de cópia antiga ou já retirada. Cada teste falha se a regra correspondente for quebrada (conferido trocando a lógica).
- **Não testado em aparelho**: nenhum Fedora real, nenhum servidor de notificações real e nenhuma chamada real à biblioteca de notificações foi exercitada. Falta conferir, num Fedora com GNOME: os três botões respondem, a volta substitui, responder no celular fecha a do Fedora.

## Limites conhecidos

- Emulador e navegador não provam o funcionamento no celular nem no Windows. O botão **Feito** na notificação real precisa de um teste físico.
- O aviso de abandono ainda não existe.
- **Lugar com tempo: falta o teste no celular.** Chegar e ficar; chegar, sair antes e voltar. Emulador não prova isso.
- O lugar com tempo ainda não existe.
- Entre uma volta e a entrega dela, a tarefa aparece como "Agendado" por alguns segundos.
