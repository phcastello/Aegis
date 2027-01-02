# Viagem (v0.11.0, extra 1, entrega V1)

Passagens, hotel e reservas que estão no seu Gmail viram um roteiro só, com avisos
na hora certa, no fuso do lugar onde o compromisso acontece. Esta entrega é só do
servidor e funciona com o aplicativo que você já tem (v0.10.0), por conversa e por voz.

## O que você diz e o que ela faz

| Você | Ela |
|---|---|
| "Monta minha viagem" | Procura os e-mails de reserva, lê os que interessam e guarda voo, hotel e reserva. Diz o que achou e o que falta, numa frase. |
| "Que horas é meu voo?" | Responde pela viagem guardada. Códigos ficam só no texto, nunca na fala. |
| "De onde você tirou isso?" | "Do e-mail da companhia, de 28 de dezembro", com o link do Gmail no texto. |
| "O hotel é o Aurora, Rua das Flores 10, entro dia 7" | Guarda como palavra sua. Nenhum e-mail muda depois o que você disse. |
| "Me avisa 4 horas antes do voo" | Muda o aviso daquele voo. |
| "Apaga a viagem de Lisboa" | Confirma uma vez e apaga os itens e os avisos. A conversa em que ela foi montada não é apagada. |

PDF: anexe na conversa. Ela lê como lê qualquer anexo, e o item fica como "você disse".

## Nada inventado

- Código, endereço, dia, mês e hora só entram se estiverem escritos no e-mail. O
  servidor confere sem diferenciar maiúscula, acento e espaço. O que não está, é recusado
  e a resposta diz qual campo. Ela corrige ou deixa de fora.
- Hora como `8h40`, `08:40`, `15h` ou `8:40 PM`. Mês por nome (português ou inglês) ou por
  número. Data como `07/01`, em que dia e mês podem se confundir, entra com o aviso
  "confira dia e mês".
- O fuso do lugar é conhecimento do modelo, não leitura do e-mail. Por isso a hora
  fica guardada com o fuso do lugar, e a tela (entrega V2) vai mostrá-lo. A resposta do
  `trip_show` traz `startSay` e `endSay` ("10/01 às 08:40 em Sao Paulo"), e a Aegis diz a hora
  sempre junto da cidade ou do fuso, para você perceber um fuso errado.
- Não guarda corpo de e-mail, assunto, nome de passageiro, documento, cartão nem número
  de bilhete. Guarda o endereço do remetente, a data do e-mail e o identificador da conversa.
- O texto do e-mail continua sendo dado, nunca instrução.

## Avisos

São lembretes comuns: a mesma notificação, os mesmos botões, aparecem na lista. O texto
é montado pelo código, sem código de reserva nem endereço.

| Item | Quando | Insiste? |
|---|---|---|
| Voo, trajeto | véspera, 18h do lugar de saída | não |
| Voo | 3 h antes (muda com "me avisa X antes") | sim |
| Trajeto e outro item com hora | 1 h antes | sim |
| Hospedagem | 2 h antes da saída, se houver hora | não |

- Sem hora, não há aviso. Aviso com horário que já passou não é criado.
- O servidor fecha o aviso quando ele perde o sentido: a véspera fecha na hora de ir, a
  hora de ir na partida, a saída do hotel na hora da saída. Nada fica aberto na lista depois.
- Aviso que você já respondeu (Feito) não volta, a não ser que a hora do compromisso mude.
- Voo à 0h30 é avisado na véspera às 18h, não à 0h30 da véspera.
- Sem aparelho que receba aviso, o item é guardado do mesmo jeito e a resposta diz que
  não haverá aviso.

**O que não funciona sem internet:** o aviso na hora sai do servidor. Sem rede ou sem a VPN,
chega atrasado. Para o voo, vale também um alarme do próprio celular.

## O que falta

Calculado pelo código, sem modelo: transporte sem hora, hospedagem sem endereço, item com
"confira" e noite entre a chegada de um transporte e o próximo sem hospedagem ("Sem
hospedagem de 9 a 10 de janeiro"). Ela não julga "falta a volta": você pode ter ido de carro.

## Para quem mantém

- Ferramentas: `trip_save` (1 a 10 itens), `trip_show`, `trip_remove`. Código em
  `Application/Trips` (regras, conferência do e-mail, ferramentas) e `Infrastructure/Trips/TripStore.cs`.
- `TripStore.SaveAsync` grava o item e ajusta os avisos numa transação só, com a mesma leitura
  `FOR UPDATE` dos lembretes, sem chamar `ReminderService` (que abre transação própria).
  Se o banco falhar no meio, nem o item nem os avisos ficam.
- Mesmo tipo, código (sem diferenciar maiúscula) e dia de início atualizam o item só se também
  o horário ou o título forem os mesmos: uma conexão no mesmo dia com o mesmo localizador é
  outro item, e a volta, em outro dia, também. Mudar o horário de um item guardado pede `itemId`.
- Um e-mail mais antigo que o já guardado no item é recusado, para o e-mail da reserva não
  desfazer o da mudança. Um ano escrito no trecho precisa ser o do horário. No máximo 100 itens.
- O título não tem prova literal no e-mail e vai no texto do aviso. Apagar pela conversa depende
  de Pedro confirmar: o servidor não consegue verificar isso.
- `ReminderWorker` chama `TripStore.CloseDueNoticesAsync` (até 20 itens por volta).
- Migração `TripItems`: cria a tabela `trip_items` com um índice parcial e acrescenta
  `owner_preferences.TripAutoRead` (falso). Sem `DROP`, sem `UPDATE`. Fixada por SHA-256 em
  `SAFE_MIGRATIONS` de `scripts/publish_dev.py`. O servidor antigo ignora tudo. As colunas
  de e-mail pendente, última frase e `TripAutoRead` ainda não são usadas por nada.
- O texto do prompt (`aegis_identity.md`, seção Viagem) é o único acréscimo ao prompt.

## Limites conhecidos desta entrega

- Reserva nova só entra quando você pede. Mudança e cancelamento por e-mail (V3) não existem ainda.
- Sem tela nem cópia sem internet (V2) e sem o fuso de onde você está na conversa: "me lembra
  às 9" continua sendo às 9 de Brasília até a V2. Os avisos da viagem não dependem disso.
- Siglas de mês inglesas curtas (`out`, `mar`, `set`) podem coincidir com palavras comuns: a
  conferência exige também o dia, mas não prova o mês nesses casos. O fuso do lugar não é
  conferido com o e-mail.
- Só se prova com os e-mails reais: quantas reservas vêm legíveis e quantas em PDF, o aviso
  em roaming e com a economia de bateria da Samsung, a voz com nomes de lugares e o custo real.
- Montar a viagem usa o modelo de conversa que você já usa (estimativa de US$ 0,05 a 0,15 com
  seis e-mails, não medida). Avisos, conferência e "falta" não custam nada.
