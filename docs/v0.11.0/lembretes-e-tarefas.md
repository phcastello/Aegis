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
| 2 | Insistência do urgente e volta única do comum | Depois |
| 3 | Adiar do seu jeito e mudar vários | Depois |
| 4 | Vários itens em um lembrete | Depois |
| 5 | Repetição anual e vários horários | Depois |
| 6 | Lugar com tempo e adiar para um lugar | Depois |
| 7 | Hábito abandonado | Depois |
| 8 | Responder na notificação do Fedora | Depois |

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

## Como foi verificado (entrega 1)

- Servidor: testes de estado, ciclo, ações, ferramentas de chat e lista, e uma prova em PostgreSQL descartável (a migração, a ordem da lista e a reivindicação do trabalhador).
- Tela: testes de seção e de fase, mais um teste de navegador com a tela real.
- Android: teste unitário dos três botões e da fila. Windows: o pacote de notificação foi alterado, **não testado em aparelho**.
- Os testes de instrumentação do Android (`notificationFrameworkTest`) foram atualizados para os três botões, mas só o GitHub os executa.

## Limites conhecidos

- Emulador e navegador não provam o funcionamento no celular nem no Windows. O botão **Feito** na notificação real precisa de um teste físico.
- O aviso de abandono, a insistência e o lugar com tempo ainda não existem.
