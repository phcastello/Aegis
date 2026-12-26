# Imagens na conversa (v0.10.0)

Estado: parte do app implementada (parte 1, lado do cliente). Parte 2 (ferramenta `attach_image`)
e o link de origem sob a imagem dependem do servidor e ainda não estão no app. A parte 3 (edição
com arquivos) não foi alterada aqui.

## Referências consultadas

- MDN, `aspect-ratio`: "If both are given, and the element is a replaced element, such as `<img>`,
  then the given ratio is used until the content is loaded." Usamos isso para reservar a caixa
  antes de a imagem chegar, sem salto de layout.
- WHATWG HTML, `img`: `loading` (`eager`/`lazy`) e `decoding` (`sync`/`async`/`auto`) são dicas para
  o navegador. Usamos `lazy` e `async` para não bloquear a conversa com imagens longas.

Essas fontes são de documentação de plataforma, não de produtos. Não comparamos com como
mensageiros reais montam grades; essa comparação fica para antes da próxima mudança de layout.

## Decisões

- Uma imagem: caixa com a proporção real (limitada a 320 px de altura e à largura da bolha).
  Sem dimensões no contrato (`width`/`height` nulos), a caixa usa 4:3.
- Duas ou mais: grade compacta de miniaturas quadradas, até 4 casas, a última com `+N`.
- Prévia com `?preview=1`; tela cheia com `?inline=1`; original só por download.
- Prévia que falha cai para o chip de arquivo. A imagem recém-enviada usa o arquivo local e, ao
  chegar a cópia do servidor, a caixa não muda (mesma proporção 4:3 nos dois casos).
- Visualizador: fundo escuro, ajuste à tela, zoom por botão, toque duplo e pinça, setas e
  deslize entre imagens, fechar por botão, Escape, toque fora da imagem e gesto Voltar do Android.
  O foco volta para a miniatura ao fechar.

## Limites conhecidos

- O blob local da imagem recém-enviada fica até recarregar a página (atalho documentado no código).
- Pinça é tratada por ponteiros; não foi testada em aparelho físico.
- Não há ainda link de origem sob a imagem gerada pelo modelo (parte 2).

## Testes

`packages/aegis-client/tests/chat-images-browser.mjs` (`npm run test:chat-images`): layouts por
proporção, grade, `+N`, fallback para chip, imagem recém-enviada sem salto, visualizador e
fechamento. Capturas com `AEGIS_SCREENSHOT_DIR`.

Edição com arquivos e 409: a bolha editada mostra na hora os arquivos mantidos (o servidor os move para a
mensagem nova) e um 409 de mensagem já salva recarrega a conversa; ambos em `chat-edit-browser.mjs`.
A lista pede só `?preview=1`, conferido em `chat-images-browser.mjs`.
