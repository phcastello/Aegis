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
| 3 | Adiar do seu jeito e mudar vários | Depois |
| 4 | Vários itens em um lembrete | Depois |
| 5 | Repetição anual e vários horários | Depois |
| 6 | Lugar com tempo e adiar para um lugar | Depois |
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
- **Desfazer** (no histórico, em tarefas feitas) reabre a tarefa como vista e calada.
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
| Reconhecido | OK de antes da v0.11.0; fica fechado |

Sem internet, **Feito**, **Vi** e **Adiar 10 min** ficam guardados no aparelho e são
enviados quando a conexão volta ("Resposta salva neste dispositivo e aguardando
confirmação do servidor"). As outras ações pedem conexão: "Sem conexão. Tente de
novo quando a internet voltar."

### Por voz e chat

- "Já fiz" é Feito e fecha a tarefa. "Vi" só cala o aviso.
- "Anota que eu preciso pagar o boleto" guarda uma tarefa sem horário, sem exigir aparelho com notificação. Se ele disse "me lembra", a Aegis guarda e pergunta quando.
- "Cancela os da faxina" e "já fiz esses dois" mexem em vários de uma vez: a Aegis lista, depois responde a todos. Um erro não desfaz os outros, e ela diz qual falhou.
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

Voltar o servidor para a imagem anterior é seguro nesta entrega: só entram colunas novas.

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
- O aviso de abandono e o lugar com tempo ainda não existem.
- Entre uma volta e a entrega dela, a tarefa aparece como "Agendado" por alguns segundos.
