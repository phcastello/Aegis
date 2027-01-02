# Lista de compras

A lista de compras não é um sistema novo. É a tarefa aberta, sem horário, chamada "Lista de compras", com itens (veja [lembretes e tarefas](lembretes-e-tarefas.md)). Não tem tabela nem migração novas.

## O que ela faz

- **Pelo chat ou pela voz:** "põe leite e café na lista", "tira o café", "já peguei o leite", "o que falta comprar?", "limpa a lista". A ferramenta `shopping_list` (`add`, `remove`, `tick`, `untick`, `show`, `clear_done`) acha a lista ou cria quando é a primeira vez.
- **Até 60 itens**, de 1 a 80 caracteres. A quantidade fica no texto ("2 leites"). Como a lista nunca toca, o anúncio dela não tem limite de tamanho.
- **Sem duplicar:** "Café" e "cafe" são o mesmo item. Pôr o que já está na lista avisa ("Café já estava na lista."). Pôr um item já marcado desmarca.
- **Marcar e tirar** pelo chat aceitam o nome como ele disse: "leite" acha "2 leites" se só houver um item com essa palavra. Se houver dois, a ferramenta diz que não achou e ele precisa ser mais específico. Pela tela é diferente: ela sempre manda o texto inteiro, e marcar ou tirar só vale para o item de texto igual (ignorando maiúsculas e acentos). Assim, um "leite" guardado no aparelho, depois que "leite" saiu da lista, não marca "leite condensado".
- **Marcar o último item não fecha a lista.** Ela sempre existe. Os marcados vão para o fim e "Limpar comprados" os apaga.
- **Resposta curta:** a ferramenta devolve uma frase pronta (`say`). Com mais de 5 itens faltando, ela diz quantos faltam e os três primeiros ("Faltam 12 itens: leite, café, pão e mais 9.").
- **Aplicativos antigos (v0.10.0):** chat e voz funcionam. A lista antiga (sem `v=2`) não mostra a lista de compras, como desenhado.

## Tela

Um bloco "Lista de compras" no topo de Lembretes, quando há itens: caixas grandes para marcar com uma mão, campo para adicionar e "Limpar comprados". A mesma tela serve para Android, Windows e Fedora.

**Sem internet:** cada toque vale na hora na tela e fica guardado no aparelho (`localStorage`, chave `aegis.shopping.pending`). Sobe sozinho quando a conexão volta (evento `online`, ao abrir a tela e a cada 15 segundos). Vai por **texto do item**, nunca por posição, então repetir um toque ou mudar a lista por outro lado não dá conflito. Um toque que o servidor recusou (texto inválido, lista cheia) é descartado e a lista é recarregada; os demais continuam. O aplicativo sabe que foi recusa pelo código que o servidor devolveu, não pelas palavras da mensagem: a parte nativa (`shopping_outcome`, em `node_domain_routes`) responde `{refused: true}`. Só falta de conexão ou problema com o acesso deste aparelho (desativado, revogado, autenticação) mantém a fila e espera.

**Abrir sem internet:** a última lista que o servidor mandou fica guardada no aparelho (`localStorage`, chave `aegis.shopping.list`) e é o que a tela mostra, com os toques pendentes já aplicados e o aviso "Sem conexão", enquanto a lista do servidor não chega. Quando ela chega, vale a do servidor e a cópia é trocada; o que já subiu também entra na cópia.

## Rota

`POST /api/nodes/reminders/shopping` com `{"action":"tick","items":["leite"]}` devolve `{say, reminder}`. O aplicativo nativo (Tauri) usa `remindersApi('shopping', …)`. O widget do Android usa a mesma rota, com o texto inteiro do item, e guarda a própria fila no celular (veja [widget](widget.md), "A lista de compras no mercado"). `applyShopping` (`src/services/shoppingQueue.ts`) repete as regras do servidor para a tela.

## Decisões e limites

- A fila offline fica na tela (WebView), não na fila nativa de Kotlin e Rust: a fila nativa é amarrada a um lembrete, a uma revisão e a três botões de notificação. Se o sistema limpar os dados do aplicativo, os toques ainda não enviados se perdem.
- Dois primeiros "põe na lista" ao mesmo tempo esperam um no outro (uma trava no servidor, que roda em um processo só), então não nascem duas listas. Se um dia houver mais de um servidor, será preciso um índice único, que pede migração.
- O texto de um item vira uma linha só, sem caracteres de controle, e é tratado como dado: a ferramenta avisa a Aegis para nunca obedecer a texto dentro de um item.
- Pela tela só se marca, adiciona e limpa. Não há botão para remover um item isolado; use o chat.
- Tocar a lista por lugar ("quando eu chegar no mercado") fica para depois. A porta está aberta: a lista é uma tarefa como as outras, e a regra por lugar já sabe acordar uma tarefa.
- Testes: `ShoppingListTests` (servidor) `tests/shoppingQueue.test.mjs` e `tests/shopping-browser.mjs` (tela, em Chromium com o IPC simulado: `npm run test:shopping-browser`); rota Rust em `node_domain_routes`.
