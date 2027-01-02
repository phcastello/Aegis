# Widget da tela inicial do Android (v0.11.0, entregas W1a, W1b e W2)

Um widget só, na tela inicial, que mostra **uma coisa por vez**: a que importa agora.
Ele troca sozinho, funciona sem internet com a última cópia e tem o microfone sempre
no mesmo canto. Nada aparece na tela de bloqueio. Vale para o Android 12 ou mais novo.

O visual é o do esboço que você aprovou ("Curti. Entraria no lugar do Spotify"):
fundo azul-marinho em degradê, escudo, rótulo colorido com bolinha, título grande,
botão **Feito**, **+10 min**, a pílula **+2** e o rodapé discreto com o que vem depois.

## O que as entregas trazem

| Já está | Fica para depois |
|---|---|
| Lembretes (urgente, comum, que não chegou, próximo nas 24 horas) | Vigiar o mercado sem que exista uma regra de lugar (veja "O que a lista de compras precisa") |
| Aviso importante não lido, com toque que abre a conversa | |
| As 72 frases dela, quando não há nada | |
| Microfone, os três tamanhos e a cópia sem internet | |
| A janelinha do **+N** | |
| **W1b:** a passagem (ônibus, trem ou voo) com saída, plataforma, poltrona e a hora de ir | |
| **W1b:** compromissos da agenda, uma hora antes | |
| **W2:** a lista de compras, com caixas para marcar quando você está num mercado, mesmo sem internet | |

A lista de compras entrou como uma fonte a mais (`WidgetShoppingSource`), sem mexer no resto.

## O que aparece, em ordem

O celular percorre as faixas de cima para baixo e mostra a primeira que tiver algo.

1. **Agora**: lembrete **urgente** que tocou. Fica aqui até você responder ou até 3 horas depois do primeiro toque. No mesmo lugar, depois dele, vem a **Hora de ir** da passagem: do horário de ir (a antecedência guardada no item, 2 horas num ônibus) até 30 minutos depois da partida.
2. **Compromisso**: da agenda, de 60 minutos antes até 10 minutos depois de começar.
3. **Compras**: a lista de compras, só enquanto o geofence diz que você está num mercado e ainda falta algum item. Vem depois do lembrete urgente, da hora de ir e do compromisso da próxima hora; passa na frente de tudo o que é mais calmo. Veja "A lista de compras no mercado".
4. **Dia da viagem**: a passagem de hoje (ônibus, trem ou voo), da meia-noite do dia da partida, no fuso do lugar de saída, até virar **Hora de ir**.
5. **Aviso**: o último aviso importante que você ainda não viu. Some quando você abre a conversa ou 6 horas depois.
6. **Lembrete**: lembrete comum que tocou, ou o urgente que passou das 3 horas. Fica até 12 horas depois do primeiro toque. Se não chegou ao aparelho, o rótulo é **Não chegou**.
7. **Hoje** ou **Amanhã**: o que vier primeiro nas próximas 24 horas (lembrete agendado, compromisso ou item de viagem com hora).
8. **A frase dela**: quando nada acima existe.

Desempate: o lembrete urgente vem antes da passagem (um toque resolve, e o ônibus continua lá);
entre passagens, a partida mais cedo; entre compromissos e o resto, a hora mais próxima; entre
urgentes, o que tocou primeiro; entre avisos e lembretes já tocados, o mais recente; no mesmo
instante, viagem, agenda, lembrete e aviso, nessa ordem; depois o identificador. A tela nunca fica alternando.

### Um assunto aparece uma vez só

- Os avisos que a viagem cria ("Hora de ir...", "amanhã às...", "saída do hotel") **não viram linha**:
  fazem parte da passagem. Se o aviso "Hora de ir" tocou e espera resposta, o **Feito** da passagem
  responde a ele. Depois do Feito a passagem continua na tela, sem botão. Os outros avisos da viagem não dão Feito.
- Compromisso que o Google criou a partir de um e-mail (`fromGmail`) some se houver um item de viagem guardado a menos de 30 minutos dele.
- Compromisso e lembrete com o mesmo texto (sem maiúscula, acento e pontuação) e o mesmo minuto: fica o compromisso. Se o lembrete já tocou, fica o lembrete.
- Evento de dia inteiro, recusado, marcado como livre, aniversário, feriado, cancelado, foco e fora do escritório **nunca aparecem**. O servidor já não os manda.

O "primeiro toque" é guardado no celular. Cada volta do lembrete muda a hora dele no
servidor, e isso não pode empurrar o lembrete de volta para a frente da fila.

Tarefa sem horário e tarefa que você só viu **nunca aparecem sozinhas**. Ficam na
janelinha do **+N**, no grupo "Sem horário", e não entram na conta do número.

### O "+2"

Conta as **outras** coisas que têm horário, no máximo "+9". Zero: não aparece. Tocar abre
uma janela pequena por cima da tela inicial, igual nos três tamanhos, com os grupos
**Agora**, **Próximas 24 horas** e **Sem horário**. Cada linha tem o mesmo **Feito** do
widget. Tocar fora fecha. O número do widget e as linhas de "Agora" mais "Próximas 24
horas" são sempre iguais, porque vêm da mesma conta.

### O que cada situação mostra

| Situação | Rótulo | Título | Detalhe | Botões |
|---|---|---|---|---|
| Urgente que tocou | AGORA (dourado) | o texto | "Insistindo desde 21:10" ou "tocou às 14:05" | Feito, +10 min |
| Lembrete comum | LEMBRETE | o texto | "tocou às 09:00" | Feito, +10 min |
| Lembrete que não chegou | NÃO CHEGOU | o texto | "era às 09:00" | Feito |
| Lista de compras, no mercado | COMPRAS · FALTAM 4 (verde) | "Faltam 4 itens" (na faixa; nos outros tamanhos, a lista de caixas) | "Leite, Café, ..." (só na faixa) | a caixa de cada item; sem Feito; o toque no resto abre a lista |
| Aviso | AVISO · 12:04 (lilás) | o título do aviso | o corpo | nenhum; rodapé "Toque para abrir a conversa" |
| Passagem, hora de ir | HORA DE IR (dourado) | "Ônibus às 14:30" | "Plataforma 7 · Poltrona 12 · Rodoviária do Tietê" | **Feito**, só se o aviso tocou e espera resposta; senão rodapé "Sair até as 12:30" |
| Passagem, mais cedo no dia | HOJE | "Ônibus às 14:30" | o mesmo | nenhum; rodapé com o segundo da fila |
| Compromisso | EM 40 MIN | "Dentista" | "15:00 · Rua das Flores, 120" | nenhum; rodapé com o segundo da fila; o toque abre o evento no calendário |
| Próxima coisa | HOJE ou AMANHÃ | o texto | "Hoje às 20:00" | nenhum; rodapé com o segundo da fila |
| Frase dela | AEGIS (cinza) | a frase | | nenhum |

- **Passagem:** o nome é "Ônibus" se o título, o lugar ou os detalhes falarem de ônibus ou rodoviária, "Trem" se falarem de trem, "Voo" pelo tipo e, senão, "Saída". Plataforma, portão, poltrona e assento são procurados no lugar e nos detalhes, **nessa ordem**. **O que não estiver guardado não aparece.** Sem nenhum dos quatro, o detalhe é o trajeto ("São Paulo → Campinas"). O lugar vem depois, e "confira" no fim quando o item tem algo a conferir. Código de reserva e dados do e-mail nunca chegam ao celular.
- A hora da passagem é a **do lugar**. Se o celular está em outro fuso, o título diz "Ônibus às 00:30 (hora do lugar)". O resto segue o celular.
- **"Em 40 min"** arredonda para baixo e muda de 5 em 5. Nos últimos 5 minutos diz "Já vai começar"; depois do início, "Começou". A hora exata está sempre no detalhe.
- Tocar na passagem abre o aplicativo (a tela Viagem ainda não tem atalho direto).
- Lembrete com itens: o detalhe é o que falta ("estender as roupas, dar uma geral").
- Aviso sem título próprio (o genérico "Aegis") usa a primeira frase do corpo.
- O rodapé "Depois: **20:00** Água da Kali" mostra o segundo da fila que tem horário. Se for amanhã: "Amanhã, **10:00**: comprar a passagem".
- Nada pisca, desliza, fala ou vibra.

### Feito e +10 min

- O botão leva o identificador, a revisão e a geração **do que foi desenhado**, e a tela em que foi desenhado. Se a tela já trocou, o toque é ignorado: o botão nunca fecha outra coisa.
- Um toque até 700 ms depois de o principal mudar também é ignorado, para não pegar quem estava lendo a tela que sumiu.
- **Feito** e **+10 min** usam a fila de respostas que já existe (a mesma da tela Lembretes). Sem rede, ficam na fila e vão depois. O item some na hora e fica escondido até terminar uma busca que começou depois do toque; enquanto a resposta espera na fila, uma busca não o traz de volta.
- A notificação do lembrete sai da bandeja, e a próxima coisa aparece na mesma hora.
- Esses toques não postam a notificação "ação pendente". O widget mostra "1 para enviar" no rodapé.
- **Vi** e **Feito** dados na notificação, ou em outro aparelho, tiram o item do widget.

## A lista de compras no mercado

É a mesma lista do chat e da tela Lembretes (veja [lista de compras](lista-de-compras.md)), lida no mesmo `GET /api/nodes/widget`.

**Quando aparece.** Todas as três coisas ao mesmo tempo: a lista tem item sem marcar; o geofence do celular diz que você está **dentro** de um lugar que é mercado; e a prova de que você está lá tem menos de 3 horas. Fora disso a lista não aparece na tela principal (no mercado, mas atrás de algo mais urgente, ela é uma das linhas do "+N"); longe do mercado, na janela do "+N" ela é uma linha de "Sem horário" ("Lista de compras", com o que falta), sem Feito, e tocar abre a lista. Quando você sai, o geofence grava a saída e o widget troca na hora, sem nenhuma busca.

**O que é um mercado.** Os tipos de lugar são genéricos (casa, ambiente, ao ar livre, outro), então o que decide são as palavras no **nome ou nos apelidos** do lugar: mercado, supermercado, hipermercado, minimercado, mercadinho, atacadão, atacarejo, sacolão, hortifruti e mercearia (sem maiúscula nem acento; palavra inteira, então "Mercadológico" não vale). Quem não tem uma dessas palavras no nome pode ganhar um apelido ("mercado do bairro").

**O desenho** é o do esboço: rótulo verde "COMPRAS · FALTAM 4", caixa vazia azul e o nome; o item marcado vira caixa cheia, riscado e cinza, e vai para o fim. No largo cabem 6 itens em duas colunas; no médio, 4 em uma coluna ("COMPRAS · 4"); na faixa, "Faltam 4 itens" e os nomes embaixo, sem caixas (na faixa não dá para acertar um item). Com mais itens do que cabem, aparecem os primeiros e o rótulo diz quantos faltam; o toque no resto do widget abre a lista no aplicativo. O "N para enviar" e a idade da cópia passam para o rótulo, porque a lista usa a altura toda.

**Marcar.** Tocar na caixa marca (ou desmarca) e o item muda na hora. O toque só vale na tela em que foi desenhado, como o **Feito**.

**Sem internet.** O toque é gravado primeiro, num arquivo privado fora do backup (`widget-shopping-queue-v1.json`), e só depois o widget é redesenhado. Sai sozinho quando há rede, do mais antigo para o mais novo, pela mesma rota da tela e do chat, `POST /api/nodes/reminders/shopping` com `{"action":"tick","items":["2 leites"]}`. Regras:

- Vai o **texto inteiro e exato** do item, como o servidor o mandou, nunca a posição e nunca um pedaço. "leite" não marca "2 leites". Se o texto mudou no servidor, o toque não acha nada e some.
- Um item tem no máximo uma entrada: marcar e desmarcar deixa o último que você quis. Repetir é seguro.
- Uma recusa do servidor (texto inválido, 4xx) descarta só aquele toque; rede ruim, servidor ocupado ou falta de rede mantêm o toque e tentam de novo (a espera cresce, começando em 30 segundos). Se o servidor recusar a credencial (401), a fila espera e fica até você abrir a Aegis; ela é tentada de novo ao abrir o aplicativo e ao desbloquear o celular.
- Sair da conta ou trocar a identidade apaga a fila. Nada mais apaga.
- A resposta da rota traz a lista já alterada; o widget a usa e descarta uma busca mais antiga que ainda esteja no ar.
- A fila do widget é separada da fila da tela (`shoppingQueue.ts`, na WebView), que continua como estava: as duas mandam por texto, então se repetem sem conflito.

**O que a lista de compras precisa.** O geofence do Android só vigia os lugares que alguma regra de lugar usa (por exemplo "quando eu chegar no mercado, me lembra de..."). Para o widget saber que você está num mercado, o mercado precisa estar numa regra de lugar ativa. Hoje nada cria essa regra sozinho por causa da lista. Sem regra, a lista não aparece no mercado (ela segue no aplicativo e no chat). Vigiar o mercado só por causa da lista é um passo a parte, que pede uma regra nova no servidor e a sua aprovação.

## Os três tamanhos

| | Chave no mapa (dp) | O que cabe |
|---|---|---|
| **Largo (5x2, ao adicionar)** | 290 x 130 | Rótulo e microfone em cima; título 22 sp, até 2 linhas; detalhe 14 sp; embaixo Feito, +10 min ou o rodapé, e o "+N" |
| **Médio (3x2)** | 170 x 130 | Igual, sem "+10 min" nem "Depois"; título 18 sp, até 3 linhas |
| **Faixa (5x1)** | 250 x 40 | Título 16 sp em uma linha, detalhe embaixo, "+N", Feito e microfone |

- Tamanhos reais do Android: o sistema escolhe o desenho que cabe, sem acordar o aplicativo. Tudo o que se toca tem 48 dp.
- Cantos iguais aos dos outros widgets (`system_app_widget_background_radius`). Uma aparência só, escura, de dia e de noite.
- Os textos para leitor de tela dos botões são "Feito: o texto", "Adiar 10 minutos: o texto", "Falar com a Aegis" e "Mais 2 coisas".
- Só tem widget no Android 12 ou mais novo (o mapa de tamanhos). O provedor fica desligado antes disso.
- Na galeria de widgets, a prévia mostra o exemplo da cerveja. No Android 16 o widget pede para ficar fora da tela de bloqueio (`not_keyguard`).

## Sem internet e dados velhos

O widget desenha a partir de uma **cópia** (`widget-v1.json`, em área privada fora do
backup, gravada de uma vez só). Outro aparelho, saída ou revogação apagam a cópia.

O que se vê é a cópia, mais o que chegou por notificação, menos o que você já respondeu:

- Lembrete que toca, retirada e aviso novo mudam a cópia **na hora**, antes de qualquer busca. Funcionam com a VPN caída.
- Uma busca que começou antes de uma dessas mudanças é descartada e refeita uma vez, senão a resposta velha apagaria o que acabou de tocar.

| Idade da cópia | O que você vê |
|---|---|
| até 2 horas | nada de diferente |
| de 2 a 24 horas | "atualizado às 14:10", pequeno, no lugar do "Depois" |
| mais de 24 horas | "sem conexão desde ontem, 14:10". Avisos somem; lembretes, compromissos e viagem continuam, porque a hora deles ainda serve |
| mais de 72 horas | só a viagem, com "sem conexão desde sexta"; sem viagem, "Sem conexão desde sexta. Toque para abrir." |
| cópia com mais de 2 horas e nada para mostrar | "Sem conexão. O que eu sei é das 14:10." **Nunca a frase dela**: pareceria que está tudo em dia |

Um lembrete agendado que passou da hora numa cópia velha mostra "era às 09:00", sem dizer que tocou.
Se o servidor recusar a credencial (401), a fila espera e aparece "Abra a Aegis para entrar".

## Quando atualiza

**Redesenha, sem rede:** chegou notificação; você tocou; mudou a hora ou o fuso; e o alarme da
próxima troca. É **um** alarme só (`setExact`, `RTC`, que não acorda o aparelho), marcado para
o próximo instante em que algo muda. O novo substitui o antigo. O instante é sempre no futuro.

**Busca** (`GET /api/nodes/widget`, com rede, um trabalho único com 2 segundos de espera; o novo substitui o antigo):
widget adicionado; chegou notificação; você saiu do aplicativo; a fila foi enviada; você
desbloqueou o celular e a cópia tem mais de 10 minutos (só com o mãos livres ligado, que é
quem recebe esse aviso); e a cada 60 minutos. Se falhar, tenta mais uma vez em 30 segundos.

**Sem widget na tela, não existe nada disso:** ao remover o último, o trabalho periódico, a
busca e o alarme são cancelados; todo gatilho confere antes se há widget.

O diagnóstico do aplicativo ganhou um contador sem textos, `widgetFetchesToday`. A meta é
menos de 80 buscas num dia normal.

## A rota

`GET /api/nodes/widget`, política `NodeManagement`, sem parâmetros:

```json
{"now":"...","reminders":[],"shopping":null,"trips":[],"events":[],"eventsAt":null,"notice":null}
```

- `reminders`: os abertos que não esperam um lugar, agendados até 36 horas à frente, no máximo 60. Tocados e que falharam primeiro, depois por horário; sem horário por último. Usa o mesmo formato da tela Lembretes. Os avisos que uma viagem criou trazem também `tripItemId` (o item) e `tripNotice` (`eve`, `go` ou `out`): é assim que o celular junta o aviso à passagem.
- `trips`: itens de viagem não cancelados, **com hora**, que começam de 1 hora atrás até 36 horas à frente, no máximo 30: `id`, `kind`, `title`, `place`, `details`, `startsLocal`, `startZone`, `startsAt`, `leadMinutes`, `check`. Sem código de reserva e sem nada do e-mail.
- `events`: compromissos da agenda no mesmo intervalo, já filtrados (só com hora, aceitos, ocupando a agenda, comuns), no máximo 30: `id`, `title`, `start`, `end`, `location`, `link`, `fromGmail`. A descrição do evento nunca sai. `null` quer dizer que o servidor ainda não tem uma cópia da agenda, ou o Google falhou, e o celular **mantém** os que tinha; lista vazia quer dizer que não há nenhum (inclusive agenda não conectada). `eventsAt` é a hora da cópia.
- `notice`: a mensagem proativa mais nova, de conversa não lida, das últimas 6 horas, com o mesmo título e corpo da notificação.
- `shopping`: `{"id":"...","items":[{"text":"2 leites","done":false}]}` com os itens como a lista os guarda (marcados no fim), até 60. `null` enquanto não existe lista. A lista **não** vem também em `reminders`. O texto de cada item é o que o celular manda de volta para marcar.

### A agenda nunca segura nem martela o Google

O widget não lê o Google. O servidor tem **uma cópia em memória** (`NodeWidgetCalendar`), lida no máximo
**uma vez a cada 15 minutos**, por uma leitura só, compartilhada por todos os pedidos e feita fora do pedido.
Um pedido espera no máximo 2 segundos por uma primeira cópia; se ela não vier, responde com `events: null`
e a cópia chega no pedido seguinte. Depois dos 15 minutos o pedido recebe a cópia que existe **na hora** e a
leitura nova acontece atrás dele. Se o Google falhar, a cópia velha continua valendo e uma nova tentativa só
acontece depois de 5 minutos. Agenda não conectada (ou sem autorização) não é falha: a resposta é lista vazia e a
próxima olhada é daqui a 15 minutos. Uma falha da agenda nunca derruba as outras partes da resposta.
- Nenhuma migração.

## O microfone

Um toque abre uma tela transparente (`NodeWidgetVoiceActivity`) que decide e se fecha. É uma
tela, e não um aviso em segundo plano, porque assim o Android considera a Aegis visível ao ligar o microfone.

1. **Mãos livres pronto**: abre o painel dela, escutando, sem a palavra de ativação (o mesmo caminho do gesto do assistente na tela de bloqueio).
2. **O aplicativo acabou de acordar** e o mãos livres é o assistente: espera até 1,5 segundo pelo serviço.
3. **Qualquer outro caso** (mãos livres desligado, outro aplicativo gravando): abre a Aegis e começa a gravar, como o botão de gravar mensagem de voz.

Dois toques em menos de 1 segundo valem um. Abrir o painel não custa nada; falar custa o mesmo de hoje.

## Como as frases funcionam

São 72: 36 de dia (das 5h às 17h) e 36 de noite, no relógio do celular. A linha é o número do
dia (com o dia virando às 5h) módulo 36, mais 1. Cada uma volta só depois de **36 dias**,
sem sorteio e sem guardar nada. As regras para mexer na lista estão no topo de `NodeWidgetLines.kt`:
até 34 caracteres, nada sobre você, nada que diga que a agenda está vazia ou que tudo está feito,
nada sobre ela estar olhando. Você não cortou nenhuma. Se quiser cortar, diga o número.

## Peças

| Arquivo | O que faz |
|---|---|
| `NodeWidgetState.kt` | A escolha, pura: recebe cópia, fila pendente, hora e fuso; devolve a tela, o "+N", as janelas e **o instante da próxima troca**. Cada fonte é um `WidgetSource` na lista `sources` (viagem, agenda, lembretes, avisos; as compras entram aqui) |
| `NodeWidgetShopping.kt` | A fonte das compras, a regra de "está num mercado" (`WidgetMarket`, pura, lê o manifesto e os estados do geofence), a fila de toques (regras puras, arquivo, envio por `WorkManager`) |
| `NodeWidgetTrips.kt` | As fontes da viagem e da agenda: as faixas da passagem, o detalhe (plataforma, poltrona), a contagem "Em 40 min" e os instantes de troca |
| `NodeWidgetCopy.kt` | A cópia, as regras que a mudam e o arquivo |
| `NodeWidgetLines.kt` | As 72 frases |
| `NodeWidget.kt` | Provedor, alarme, busca, toques e o desenho (`RemoteViews`) |
| `NodeWidgetActivities.kt` | A janelinha do "+N" e a tela do microfone |
| `res/layout/widget_*.xml` | Os três desenhos e a prévia |
| `androidTest/.../NodeWidgetFrameworkTest.kt` | Teste de emulador (só o GitHub roda): o widget de verdade num `AppWidgetHost`, com dados inventados, e as fotos |

Usa `RemoteViews` puro: o projeto não tem Compose, e três desenhos não pagam duas dependências
e um compilador a mais. Nenhuma dependência nova, nenhuma permissão nova, nenhuma chamada paga.

## Referências

Todas da documentação oficial do Android: [layouts de widget com mapa de tamanho](https://developer.android.com/develop/ui/views/appwidgets/layouts),
[ajuste fino e prévia](https://developer.android.com/develop/ui/views/appwidgets/enhance),
[atualização periódica](https://developer.android.com/develop/ui/views/appwidgets/advanced),
[alarmes](https://developer.android.com/develop/background-work/services/alarms) e
[início de serviço com microfone a partir de um toque](https://developer.android.com/develop/background-work/services/fgs/restrictions-bg-start).
O sistema não aceita atualização periódica abaixo de 30 minutos, por isso a busca é de hora em hora.

## O que só se prova no seu celular

O widget **ainda não foi visto renderizado** em aparelho nem em emulador: as regras
e os valores dos desenhos foram conferidos linha a linha contra o esboço, e a lógica roda em teste.

Existe agora um teste de emulador, `NodeWidgetFrameworkTest`, que só o GitHub roda (a tarefa
"Android framework", Android 12 ou mais novo; na API 26 ele não existe). Ele põe o widget de
verdade num `AppWidgetHost` e guarda uma foto em PNG, sobre fundo preto, de cada situação nos três
tamanhos, com dados inventados: ônibus chegando, lembrete urgente, aviso não lido, compras no mercado
(8 itens, um com nome longo), próxima coisa amanhã, a frase dela, cópia sem conexão e letra no
tamanho máximo (1,3). O fluxo sobe as fotos como artefato `Aegis-widget-shots-api35`, e **uma pessoa
precisa olhar**: o teste só garante que o desenho certo foi escolhido para cada tamanho e que nada
sai da caixa. Pelo sistema de verdade ele também confere adicionar, redimensionar, tocar em Feito
(a resposta entra na fila do aparelho e o widget passa para a próxima coisa) e remover (sem widget,
sem alarme e sem trabalho agendado). Isso não substitui o celular da Samsung.
Falta, no celular:

1. Os três tamanhos na grade da Samsung, sem corte, ao lado dos outros widgets (o 5x2 ocupa o lugar do Spotify). Os números de célula da Samsung diferem dos do Pixel.
2. O microfone abrir com um toque, inclusive logo depois de reiniciar e com música tocando; e o caso do aplicativo frio.
3. A troca na hora certa depois de horas com a tela apagada, e a Samsung deixar o widget atualizar com a economia de bateria normal. Se atrasar: Aegis em "Sem restrições".
4. Medir um dia: o contador de buscas e o consumo antes e depois.
5. A frase dela em peso normal (o esboço usa peso normal; aqui ela é pedida por um estilo de fonte, que só se vê no aparelho).
6. Se você gosta das frases.
7. A passagem no dia da volta, com VPN fraca e 4G ruim: hora, plataforma e poltrona **sem internet**, e o Feito do aviso "Hora de ir".
8. Um compromisso de verdade entrando uma hora antes, com a agenda conectada; e, com ela desconectada, nenhum compromisso e nenhum erro.
9. Num mercado de verdade, com uma regra de lugar ativa para ele: a lista aparecer em até alguns minutos depois de entrar (o geofence confirma a entrada, em geral em menos de 2 a 3 minutos) e sumir depois de sair.
10. Marcar itens com a rede desligada, fechar tudo, ligar a rede e ver os itens marcados na lista do chat ("o que falta comprar?").
11. Se as linhas da lista (altura de 1/3 do widget no largo) são fáceis de acertar com uma mão no tamanho real da sua grade. No mínimo de 130 dp elas têm uns 25 dp, menos do que os 48 dp do resto; em 2 linhas de célula da Samsung costumam ficar maiores.
