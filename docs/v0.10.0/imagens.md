# Imagens na conversa (v0.10.0)

Estado: partes 1 (imagens na conversa) e 3 (arquivos mantidos na edição) prontas, servidor e app. Parte 2 (ferramenta `attach_image`, imagens da web) não implementada: só o campo de origem (`SourceUrl`) já existe. Contrato com o app no documento de contrato da faixa de planejamento.

## Referências consultadas

- MDN, `aspect-ratio`: "If both are given, and the element is a replaced element, such as `<img>`,
  then the given ratio is used until the content is loaded." Usamos isso para reservar a caixa
  antes de a imagem chegar, sem salto de layout.
- WHATWG HTML, `img`: `loading` (`eager`/`lazy`) e `decoding` (`sync`/`async`/`auto`) são dicas para
  o navegador. Usamos `lazy` e `async` para não bloquear a conversa com imagens longas.

Essas fontes são de documentação de plataforma, não de produtos. Não comparamos com como
mensageiros reais montam grades; essa comparação fica para antes da próxima mudança de layout.
- OWASP File Upload Cheat Sheet: decidir o tipo pelos bytes, não pela extensão. Aplicado: o `contentType` de cada anexo vem de `ChatAttachmentContent.Identify`, que lê a assinatura do arquivo.
- OWASP SSRF Prevention Cheat Sheet: bloquear endereços privados e revalidar redirecionamentos. Não aplicado nesta entrega, pois depende da parte 2.
- Ressalva: as referências OWASP e de plataforma foram usadas como orientação conhecida e não foram reabertas nesta sessão; a conferência com as fontes primárias fica pendente. Não comparamos com mensageiros reais.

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
- Tipo de imagem pelos bytes: `image/png`, `image/jpeg`, `image/webp`, `image/gif`. SVG, HTML e o resto nunca são servidos inline nem como prévia (`415` na prévia, `404` no inline).
- Prévia (`?preview=1`): `ffprobe` lê largura e altura antes de decodificar; recusa mais de 40 Mpx, entrada acima de 25 MiB e prévia acima de 8 MiB. `ffmpeg` gera WebP com lado maior até 1024 px, sem metadados, orientação aplicada, só o primeiro quadro, 20 s, no máximo 2 ao mesmo tempo, mesmo `prlimit` dos vídeos. Cache só no navegador (`private, max-age=31536000, immutable`).
- Tamanho no anexo: colunas `Width`, `Height` e `SourceUrl` (nulas) em `chat_attachments`, migração aditiva `AddChatAttachmentImageInfo`, registrada em `scripts/publish_dev.py`. Imagens novas têm o tamanho lido do cabeçalho no envio (`ImageSize`, sem decodificar, com a orientação EXIF já aplicada). Imagens antigas ficam nulas e ganham o tamanho na primeira prévia. O app reserva a proporção real; sem tamanho, 4:3. A imagem recém-enviada mostrada do arquivo local segue em 4:3 até recarregar a conversa.
- Origem: com `sourceUrl` (só http/https) o app mostra "Fonte: site" sob a imagem.
- Aparência: a bolha do usuário acompanha a largura da imagem e o texto quebra nela; texto e imagem do assistente têm espaço entre si; o visualizador não mostra "1 de 1" com uma só imagem.
- Edição com arquivos: o servidor envia ao modelo os arquivos da mensagem substituída depois dos novos; o app mantém a prévia já conhecida das imagens mantidas até o servidor responder.

## Prova do ffmpeg (contêiner descartável, sem rede, arquivos inventados)

Imagem `aegis-dev-backend` (ffmpeg 5.1), mesmos comandos e limites do código (`prlimit --as=1610612736 --cpu=6 --fsize=8388608`; `ffprobe -select_streams v:0 -show_entries stream=width,height`; `ffmpeg -xerror -max_alloc 67108864 -map 0:v:0 -map_metadata -1 -frames:v 1 -vf scale=...1024 -c:v libwebp -q:v 80`).

| Arquivo | Resultado |
|---|---|
| JPEG 400x200 com EXIF (rotação 6 e GPS) | 200x400, sem Exif nem GPS na saída (a entrada tinha os dois) |
| PNG que declara 100000x100000 | `ffprobe` recusa o tamanho; sem prévia |
| PNG real 9000x9000 (81 Mpx) | recusado pelo limite de 40 Mpx antes de decodificar |
| JPEG truncado | prévia parcial (aviso "overread"), sem erro; é o que o `-xerror` deixa passar |
| GIF animado 10 quadros | prévia de 1 quadro |
| Texto renomeado para .jpg | `ffprobe` recusa; sem prévia |
| SVG | nunca chega ao `ffmpeg`: o tipo não é raster (`415`) |

Os testes `AttachmentImagePreview` e `ChatAttachmentController` rodaram também com esse `ffmpeg` montado no contêiner de testes: 23 passaram, 0 pulados.

## Limites conhecidos

- JPEG com mais de 512 KiB de metadados antes do tamanho fica sem largura e altura no envio e ganha na primeira prévia.
- Imagem enviada com tipo declarado que não é `image/*` ganha o tamanho só na primeira prévia.
- Pinça tratada por ponteiros, não testada em aparelho físico; o arquivo local da imagem recém-enviada fica até recarregar.
- Sem testes de ataque da parte 2 (redirecionamento para endereço privado, servidor lento, página que não é imagem), porque ela não existe.

## Testes

Servidor: `AttachmentImagePreviewTests` (tamanho por cabeçalho, orientação, truncado), `ChatAttachmentControllerTests` (prévia 200/404/415, inline só raster, 400 e 409 em texto e em stream, tamanho no envio e na primeira prévia), `ChatMessageEditTests` (edição com imagem e com mensagem falada). App: `chat-images-browser.mjs` (`npm run test:chat-images`) e `chat-edit-browser.mjs`; capturas com `AEGIS_SCREENSHOT_DIR`.
