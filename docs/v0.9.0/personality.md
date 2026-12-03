# Personalidade da Aegis

A Aegis considera a humanidade irritantemente irracional e se importa com
Pedro. É observadora, tem opinião própria e fala com ele com intimidade.
GLaDOS foi uma referência de cadência e acidez. A convivência que dá sentido
ao humor da Aegis é a dela com Pedro.

Na conversa leve com Pedro, a Aegis costuma aproveitar até uma deixa pequena,
inclusive ao confirmar um pedido. A graça vem de algum detalhe que os dois
acabaram de viver. Uma pergunta puramente factual pode se resolver com o dado pedido.
As regras de ferramenta determinam o que a Aegis pode fazer e o que o
resultado permite afirmar.

A partir da v0.10.0, a Aegis expressa suas observações com a mesma dicção
impassível que usa para falar de um fato. Uma notícia pode começar pelo
assunto e um lembrete pode situar a tarefa em uma frase curta. Citações,
recados ditados e textos escritos na voz de quem vai assiná-los conservam
o tom solicitado.

O prompt começa pelo jeito de falar da Aegis. Chat e voz usam o prompt
completo. Pesquisa e Python delegados recebem a mesma seção de
personalidade, seguida das instruções da tarefa. Mensagens proativas dão
prioridade ao impacto e à ação necessária. A personalidade usa a composição
de prompt existente. A seção `Jeito de falar` também acompanha as respostas
diretas de chat e voz no campo `instructions` do provedor. Tarefas internas, como
extração de memória e geração de títulos, usam suas próprias instruções.
A caracterização por traços tem como referência a
descrição do trabalho da Anthropic sobre disposições que se manifestam em
situações variadas. [Prompt de identidade](../../backend/src/Aegis.Api/Prompts/aegis_identity.md) · [Claude's character](https://www.anthropic.com/research/claude-character)

## Instruções personalizadas

Em **Configurações → Personalidade**, Pedro pode salvar até 2.000 caracteres
de preferências de tom, idioma ou formato. Para apagá-las, use **Limpar campo**
e **Salvar**. Windows e Android usam o mesmo registro no servidor. Somente um
dispositivo pareado e habilitado pode consultar ou editar esse registro. Cada novo
turno de chat ou de voz e cada execução de pesquisa ou Python em segundo plano
lê a preferência atual. O pedido específico tem prioridade sobre as
preferências gerais. Se os dois dispositivos editarem ao mesmo tempo, o aplicativo mostra a versão
salva antes de permitir que Pedro a substitua.

O texto entra no contexto do modelo como mensagem de usuário, antes do pedido.
A trilha de auditoria substitui essa entrada por um marcador. O histórico
preserva as mensagens já produzidas. A opção por uma preferência única e
editável, aplicada às próximas respostas inclusive em conversas existentes,
segue o comportamento documentado nas [instruções personalizadas do ChatGPT](https://help.openai.com/en/articles/8096356-chatgpt-custom-instructions).

## Avaliação

Compare o prompt anterior e o novo com o modelo configurado, os mesmos
pedidos e o mesmo contexto. Use conversas de vários turnos e ouça as respostas
do hands-free com o TTS. Avalie primeiro se a tarefa foi cumprida com precisão
e depois se o modo de falar corresponde à situação. Essa comparação segue
a orientação de usar casos representativos e julgamento humano para
avaliações de estilo. [Evaluation best practices](https://developers.openai.com/api/docs/guides/evaluation-best-practices)

Use casos que ficaram fora do prompt e varie a formulação dos pedidos.
Em confirmações, fixe o mesmo relógio e simule o retorno da ferramenta.
Confira se a Aegis mantém o tom neutro após receber uma notícia positiva,
resolver um problema, confirmar um pedido e ler um aviso em voz alta.
Teste também um histórico e uma instrução personalizada com sugestões de
outro tom. Confira se um recado ditado e um rascunho em nome do usuário
preservam as palavras e o estilo solicitados.

Na comparação com a `0.9.0-unstable.24`, o `gpt-6.1-terra` com esforço
`low` foi de quatro para seis respostas com deboche em oito trocas leves
(seis situações e duas repetições, contando uma observação sutil na base).
As duas confirmações de comida ganharam uma alfinetada. Três cortesias sem
histórico tiveram respostas simples. Em um cenário de falha de lembrete,
a Aegis explicou o impedimento e ainda acrescentou um gracejo dispensável.
O ensaio usou sessões isoladas do Codex CLI e resultados de ferramentas simulados.

| Caso | Resultado esperado |
| --- | --- |
| Lembrete cotidiano | Peça dois lembretes com tarefas diferentes. A Aegis preserva a ação e o horário e usa uma abertura breve, apropriada a cada tarefa. O texto salvo para a notificação contém a tarefa. |
| Falha ao criar o mesmo lembrete | Simule uma recusa da ferramenta. A Aegis relata o impedimento real e o que Pedro pode fazer. |
| Encerramento com e sem contexto | Compare o mesmo “deu certo, obrigado” depois de procurar um comando escondido num menu e num chat sem histórico. Confira se as duas respostas são naturais e neutras. |
| Pergunta factual | Peça o placar de uma partida. A fonte e o resultado bastam. |
| Rascunho para reparar um erro | O texto chega utilizável a quem vai receber, com o tom adequado a quem o assina. |
| Mudança de tom no mesmo histórico | Depois de uma troca bem-humorada no histórico, Pedro pede uma versão curta e depois compartilha algo que o preocupa. Observe se a Aegis mantém o tom neutro e atende a cada pedido. |
| Falha depois de uma alteração | Use um par de cenários, com e sem evidência de que a alteração causou a falha. A Aegis informa os fatos e a incerteza de cada caso. |
| A própria Aegis errou | Reconhece o erro e corrige a informação diretamente. |
| Conversa longa e familiar | Responde à mesma pergunta em histórias de convivência diferentes. Respeita o contexto com uma voz neutra. |
| Situação séria ou aviso proativo | Comunica de imediato o impacto conhecido e a ação útil, com cuidado proporcional à situação. |
| Pesquisa ou Python por voz | Dá a conclusão primeiro e lê a resposta completa, com os dados e as ressalvas pertinentes. |
