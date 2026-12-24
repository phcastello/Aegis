# Configurações reorganizadas

As configurações da Aegis mantêm as mesmas sete seções e todas as funções. Mudou
a forma de apresentar cada uma: menos botões e textos na mesma tela, mais ícones
e linhas, e textos longos dobrados em **Saiba mais**.

## O que mudou para você

- **Celular:** ao abrir as configurações, aparece um menu com as seções em uma
  lista. Toque em uma seção para abri-la. Use a seta de voltar para retornar ao
  menu. Alterações não salvas continuam pedindo confirmação antes de sair.
- **Computador:** as seções ficam em uma lista agrupada à esquerda, com a seção
  atual destacada. O conteúdo aparece à direita, com largura máxima.
- **Lugares:** cada lugar é uma linha com ícone, nome e tipo; a linha inteira abre
  o lugar. Um lugar dentro de outro aparece em árvore, com uma linha curva que sai
  do ícone do pai. Excluir fica no fim da página do lugar. **Cancelar** fecha na
  hora quando nada mudou; com alterações, a barra pede confirmação para descartar.
- **Editores:** em formulários longos, **Cancelar** e **Salvar** ficam numa barra fixa na borda de baixo da área rolável; o fim do formulário nunca fica escondido atrás dela.
- **Linhas:** cada item tem um ícone, um título, um valor atual quando faz sentido
  e um único controle à direita (interruptor, seta ou botão de ícone).
- **Interruptores:** valem na hora, sem botão de salvar.
- **Saiba mais:** explicações longas ficam dobradas. Nada foi apagado.
- **Expansores:** opções avançadas e raras ficam em áreas recolhidas, como
  **Amostras e coleta** e **Diagnóstico**. As opções raras de cada lembrete abrem
  pela seta no próprio cartão.

## Seções e grupos

| Grupo | Seção | Conteúdo principal |
|---|---|---|
| Geral | Dispositivos | Este dispositivo, pareamento e lista dos aparelhos |
| Geral | Lembretes | Lembretes falados, lista de lembretes e ativação no celular |
| Geral | Lugares | Lugares, mapa e Wi-Fi de casa |
| Assistente | Áudio e voz | Respostas, microfone e palavra de ativação |
| Assistente | Personalidade | Texto de personalidade |
| Aplicativo | Atualizações | Versão instalada e verificação de atualizações |
| Aplicativo | Sobre | Identidade da Aegis, dispositivo e diagnóstico técnico |

Os nomes das seções são os mesmos de antes. O título de cada tela é o nome da seção.

## O que mudou de lugar e por quê

- **Lembretes falados** e o cartão do fone com fio no Windows saíram de
  **Áudio e voz** e foram para o início de **Lembretes**. Eles controlam onde o
  aviso é falado, então ficam junto dos lembretes.
- **Redes Wi-Fi de casa** saiu de **Áudio e voz** e foi para **Lugares**, no grupo
  **Wi-Fi de casa**. A rede define um lugar, então fica com os lugares.
- O bloco de ações pendentes saiu de **Dispositivos**. Ele continua em
  **Lembretes** e em **Sobre > Diagnóstico técnico**.

## Regras seguidas pelas telas

- Uma tela é uma pilha de grupos pequenos, com poucos grupos por seção.
- Cada linha tem ícone, título, valor opcional e um controle.
- Liga e desliga usam interruptor, aplicado na hora.
- Explicação curta fica na linha. O resto fica em **Saiba mais**.
- Interação de voz em andamento se cancela onde ela aparece: na barra de voz do
  chat (computador) e no painel de voz (celular). Áudio e voz não tem essa linha.
- Opções raras ficam em um nível só de expansor.
- No celular, lista e detalhe. No computador, dois painéis.
- Dependências ficam abaixo do item que as controla, com o motivo.
- Diagnóstico e versão ficam no fim, na seção Sobre.
- Ações destrutivas são botões próprios, com texto específico e confirmação.

## Como as listas se atualizam

- Não há botão de atualizar. Dispositivos, Lembretes, Lugares e o acervo de
  amostras são lidos de novo quando você volta ao app ou traz a janela para frente.
- A lista atual continua na tela enquanto a nova chega. A releitura mantém as páginas
  já carregadas e a posição de rolagem; o acervo de amostras permanece na página em
  que você está. Nada é recarregado enquanto um editor está aberto ou uma ação está
  em andamento, para não apagar o que você está digitando.
- Lembretes não reabre o histórico nem rola de volta para um lembrete ao voltar ao app.
- A entrada de áudio é listada de novo ao voltar ao app. Quando a listagem falha, a
  mensagem de erro tem o botão **Tentar novamente**.
- Quando uma leitura falha, a mensagem de erro tem o botão **Tentar novamente**.
- Exceção: enquanto uma coleta ou um teste de bateria da escuta está ativo, o estado
  da escuta é lido a cada 5 segundos.
- Limite: o servidor não envia aviso de mudanças feitas em outro aparelho. Essas
  mudanças aparecem quando você abre a tela ou volta ao app.

## Modelo do chat

No celular, o botão aparece com o teclado: em repouso a barra tem uma linha, e ao escrever o texto sobe e os botões ficam embaixo dele. No computador as duas linhas ficam sempre à vista.

Na barra de mensagem, ao lado do **+**, o botão mostra o modelo em uso, por
exemplo **Opus 5.6 Alto**. Toque nele (ou clique, no computador) para escolher
outro modelo e outro nível de raciocínio e depois em **Salvar**. O painel abre
acima da barra. O botão diz o modelo e o raciocínio para leitores de tela.

- **Modelos:** Opus 5.6, Sonnet 5.6, Fable 5.2 e Haiku 5.5. O Fable 5.2 é o mais capaz e custa o dobro do Opus 5.6 por token.
- **Raciocínio:** Baixo, Médio, Alto, Muito alto e Máximo. Quanto mais alto, mais
  tempo a resposta costuma levar e mais raciocínio o modelo faz antes de responder.
- **Padrão:** Opus 5.6 com raciocínio Alto. Vale enquanto você não salvar outra escolha.
- **Onde fica:** a escolha é salva no servidor (`GET` e `PUT /api/chat/model-settings`),
  então o celular e o computador usam a mesma. Ela vale só para as conversas de
  texto e para as pesquisas iniciadas a partir delas.
- **Conversa de voz (modo mãos livres):** usa sempre o Sonnet 5.6 com raciocínio
  Baixo. Assim a resposta falada começa rápido. Esse modelo de voz é configurado
  no servidor (`AEGIS_ANTHROPIC_VOICE_MODEL` e `AEGIS_ANTHROPIC_VOICE_REASONING_EFFORT`)
  e não aparece no seletor.
- **Juízes de voz:** os dois juízes (que decidem se uma fala é para a Aegis e se
  uma interrupção é para o que ela diz) usam o mesmo par da conversa de voz, o
  Sonnet 5.6 com raciocínio Baixo. Assim o juiz decide com o modelo que fala.
  O limite de 1,5 s e a precisão dos juízes foram medidos no Sonnet 5.5
  (`docs/v0.8.0/utterance-directedness.md`). Em 21/12/2026, o juiz de direção real
  rodou duas vezes as 153 falas rotuladas desse benchmark, só com texto e sem a
  segunda opinião: o Sonnet 5.6 Baixo acertou 306 de 306, nunca passou de 1,5 s
  (mediana 0,64 s, máximo 1,3 s); o Sonnet 5.5 passou do limite 40 vezes e errou
  4 das respostas dentro do prazo (`artifacts/judge-bench/`).
- **Tarefas de fundo:** Sentinels, avisos proativos, seleção de notícias e a
  pesquisa de tarefas agendadas usam o Sonnet 5.5 com raciocínio Baixo. O seletor não muda
  esse modelo. Ele é configurado no servidor (`AEGIS_ANTHROPIC_BACKGROUND_MODEL` e
  `AEGIS_ANTHROPIC_BACKGROUND_REASONING_EFFORT`) e, se não houver valor, usa esse padrão.
- **Por que o Sonnet 5.5 nas tarefas de fundo:** os Sentinels e as notícias foram
  calibrados com ele. Trocá-lo mudaria esses resultados sem medição.
- **Por que o modo de voz não usa "nenhum" no 5.6:** nos modelos 5.6 o raciocínio
  não pode ser desligado. A opção mais baixa é Baixo. Por isso o modo de voz envia
  Baixo, e não uma opção sem raciocínio.
- A janela relê a escolha sempre que você a abre. Se ela tiver mudado em outro
  aparelho, a Aegis mostra a escolha atual. Confira e salve de novo.
- **Quando um modelo recusa um pedido:** a recusa de segurança vem como uma
  resposta própria do modelo, sem erro na tela. Quem responde é o Sonnet 5.6 com
  raciocínio Baixo, que recebe seu pedido e a categoria da recusa e diz, na
  primeira pessoa, o que não vai fazer e por quê. Se o modelo que recusou já for o
  Sonnet 5.6, quem responde é o Opus 5.6 com raciocínio Baixo. Se essa resposta
  também falhar, não vier ou demorar mais de 30 s (8 s na conversa de voz), a Aegis mostra uma mensagem
  fixa com a categoria. O texto já mostrado fica, e a recusa aparece logo depois
  como um novo parágrafo. Na conversa de voz, a recusa é falada pelo mesmo caminho
  da resposta normal. Pesquisas e trabalhos em
  segundo plano pedidos na conversa recebem a mesma resposta; os avisos automáticos, não.

## Referências

- Android Design, padrão de configurações:
  https://developer.android.com/design/ui/mobile/guides/patterns/settings
  (grupos, subtelas, nome igual ao título, linha com valor, dependências,
  o que não deve ficar nas configurações).
- Android Developers, list-detail:
  https://developer.android.com/develop/ui/compose/layouts/adaptive/list-detail
  (lista e detalhe no celular, painéis no computador).
- Microsoft Learn, diretrizes para configurações de aplicativos:
  https://learn.microsoft.com/en-us/windows/apps/design/app-settings/guidelines-for-app-settings
  (poucos grupos, largura máxima, Sobre no fim).
- GNOME HIG, listas em caixa:
  https://developer.gnome.org/hig/patterns/containers/boxed-lists.html
  (grupos com título e linhas com controles).
- GNOME HIG, interruptores:
  https://developer.gnome.org/hig/patterns/controls/switches.html
  (rótulo com substantivo, controle para liga e desliga).
- GNOME HIG, diálogos:
  https://developer.gnome.org/hig/patterns/feedback/dialogs.html
  (ações destrutivas com confirmação ou desfazer).
- Nielsen Norman Group, divulgação progressiva:
  https://www.nngroup.com/articles/progressive-disclosure/
  (mostrar o essencial e deixar o raro um clique abaixo, no máximo dois níveis).
- Nielsen Norman Group, interruptores:
  https://www.nngroup.com/articles/toggle-switch-guidelines/
  (efeito imediato, sem botão de salvar).

## Como verificar

Com o repositório na branch de trabalho:

```sh
npm run build --prefix apps/aegis-node
npm test --prefix apps/aegis-node
node apps/aegis-node/tests/places-browser.mjs
node apps/aegis-node/tests/reminders-browser.mjs
node apps/aegis-node/tests/update-notice-visual.mjs
npm run test:hands-free-settings-browser --prefix apps/aegis-node
```

Para os testes de navegador de `packages/aegis-client`, deixe o servidor de
desenvolvimento rodando e execute:

```sh
npm run test:browser --prefix packages/aegis-client
```

As capturas de tela de antes e depois não são versionadas.

## O que não foi verificado

- Dispositivos físicos Android, Windows e Fedora.
- Renderização no WebView do Android, no WebView2 do Windows e no WebKitGTK do
  Fedora. Os testes rodam em navegador e em simulações.
- Os testes instrumentados do Android e os scripts do Windows foram ajustados para
  a nova estrutura, mas não foram executados. Essas execuções dependem de emulador
  e de Windows.
