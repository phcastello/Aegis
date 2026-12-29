# Imagens na conversa (v0.10.0)

Estado: partes 1 (imagens na conversa) e 3 (arquivos mantidos na edição) prontas, servidor e app. Parte 2 (ferramenta `attach_image`, imagens da web) pronta no servidor; o app não precisa de mudança, pois já mostra "Fonte: site" sob o `sourceUrl`. Contrato com o app no documento de contrato da faixa de planejamento.

## Referências consultadas

- MDN, `aspect-ratio`: "If both are given, and the element is a replaced element, such as `<img>`,
  then the given ratio is used until the content is loaded." Usamos isso para reservar a caixa
  antes de a imagem chegar, sem salto de layout.
- WHATWG HTML, `img`: `loading` (`eager`/`lazy`) e `decoding` (`sync`/`async`/`auto`) são dicas para
  o navegador. Usamos `async` e carregamos a prévia só perto da tela (`IntersectionObserver`, margem de 300 px), porque `new Image()` ignora `loading=lazy` para não bloquear a conversa com imagens longas.

Essas fontes são de documentação de plataforma, não de produtos. Não comparamos com como
mensageiros reais montam grades; essa comparação fica para antes da próxima mudança de layout.
- OWASP File Upload Cheat Sheet: decidir o tipo pelos bytes, não pela extensão. Aplicado: o `contentType` de cada anexo vem de `ChatAttachmentContent.Identify`, que lê a assinatura do arquivo.
- OWASP SSRF Prevention Cheat Sheet: bloquear endereços privados e revalidar redirecionamentos. Aplicado: o mesmo leitor protegido das páginas públicas checa cada salto e o DNS, e o download da imagem usa esse caminho.
- Ressalva: as referências OWASP e de plataforma foram usadas como orientação conhecida e não foram reabertas nesta sessão; a conferência com as fontes primárias fica pendente. Não comparamos com mensageiros reais.

## Decisões

- Uma imagem: caixa com a proporção real (limitada a 320 px de altura e à largura da bolha).
  Sem dimensões no contrato (`width`/`height` nulos), a caixa usa 4:3.
- Duas ou mais: grade compacta de miniaturas quadradas, até 4 casas, a última com `+N`.
- Prévia com `?preview=true`; tela cheia com `?inline=true` (o servidor só entende `true` e `false` nesses parâmetros; `1` dá erro 400); original só por download.
- Prévia que falha cai para o chip de arquivo. A imagem recém-enviada usa o arquivo local, com o tamanho real lido ao escolher o arquivo, e fica na tela até a cópia do servidor ter carregado; a caixa não muda.
- Visualizador: fundo escuro, ajuste à tela, zoom por botão, toque duplo e pinça, setas e
  deslize entre imagens, fechar por botão, Escape, toque fora da imagem e gesto Voltar do Android.
  O foco volta para a miniatura ao fechar.
- Tipo de imagem pelos bytes: `image/png`, `image/jpeg`, `image/webp`, `image/gif`. SVG, HTML e o resto nunca são servidos inline nem como prévia (`415` na prévia, `404` no inline).
- Prévia (`?preview=true`): `ffprobe` lê largura e altura antes de decodificar; recusa mais de 64 Mpx, entrada acima de 40 MiB e prévia acima de 8 MiB (fotos de celular de 50 Mpx entram). `ffmpeg` gera WebP com lado maior até 1024 px, sem metadados, orientação aplicada, só o primeiro quadro, 20 s (estourou, responde 404 e o app mostra o arquivo), uma de cada vez, `-max_alloc` de 256 MiB (um PNG tão grande que um quadro passe disso falha com segurança e vira arquivo), mesmo `prlimit` dos vídeos. Cache só no navegador (`private, max-age=31536000, immutable`).
- Tamanho no anexo: colunas `Width`, `Height` e `SourceUrl` (nulas) em `chat_attachments`, migração aditiva `AddChatAttachmentImageInfo`, registrada em `scripts/publish_dev.py`. Imagens novas têm o tamanho lido do cabeçalho no envio (`ImageSize`, sem decodificar, com a orientação EXIF já aplicada). Imagens antigas ficam nulas e ganham o tamanho na primeira prévia. O app reserva a proporção real; sem tamanho, 4:3.
- Origem: com `sourceUrl` (só http/https) o app mostra "Fonte: site" sob a imagem.
- Aparência: a bolha do usuário acompanha a largura da imagem e o texto quebra nela; texto e imagem do assistente têm espaço entre si; o visualizador não mostra "1 de 1" com uma só imagem.
- Edição com arquivos: o servidor envia ao modelo os arquivos da mensagem substituída depois dos novos; o app mantém a prévia já conhecida das imagens mantidas até o servidor responder.
- Ferramenta `attach_image` (parte 2): entrada `url` (endereço direto da imagem), `description` (texto alternativo, vira o nome do arquivo com um sufixo único) e `sourceUrl` opcional. O servidor baixa com o leitor protegido das páginas (sem endereço privado, redirecionamentos checados, 10 s, 8 MiB); decide o tipo pelos bytes (PNG, JPEG, WebP ou GIF; SVG e HTML recusados); recusa animação por `ffprobe` (`nb_read_frames` maior que 1); reencoda com `ffmpeg` para WebP sem metadados, lado maior até 2048 px; e guarda como anexo da resposta, pelo mesmo caminho dos arquivos de scripts, com `sourceUrl` (só http/https). Limite de 4 imagens por resposta. Falha vira motivo em texto simples ("Não foi possível anexar a imagem: ..."), e a resposta segue normal. A descrição de `attach_image` manda usar só quando o usuário pede para ver algo ou a imagem ajuda de fato.
- Imagens nas páginas: `read_public_page` devolve `images` (até 5: `og:image` e `<img>`, com `url` resolvida contra a URL final e `alt` limitado a 200 caracteres). O `alt` é dado de página, não instrução.
- Oferta: a ferramenta só entra quando a busca na web está ativa e a conversa não é por voz (modo mãos livres). Interpretação do pedido "não oferecer em mãos livres sem o que ver": resposta falada não tem onde mostrar imagem, então a ferramenta fica fora.
- Descarte: se a resposta não é gravada, a reserva das imagens é descartada junto com os demais arquivos pendentes do turno.

## Prova do ffmpeg (contêiner descartável, sem rede, arquivos inventados)

Imagem `aegis-dev-backend` (ffmpeg 5.1), mesmos comandos e limites do código (`prlimit --as=1610612736 --cpu=6 --fsize=8388608`; `ffprobe -select_streams v:0 -show_entries stream=width,height`; `ffmpeg -xerror -max_alloc 268435456 -map 0:v:0 -map_metadata -1 -frames:v 1 -vf scale=...1024 -c:v libwebp -q:v 80`).

| Arquivo | Resultado |
|---|---|
| JPEG 400x200 com EXIF (rotação 6 e GPS) | 200x400, sem Exif nem GPS na saída (a entrada tinha os dois) |
| PNG que declara 100000x100000 | `ffprobe` recusa o tamanho; sem prévia |
| PNG real 9000x9000 (81 Mpx) | recusado pelo limite de 64 Mpx antes de decodificar |
| JPEG 8160x6120 (50 Mpx), medido em contêiner sem rede com 512 MB | prévia em cerca de 2 s; pico de memória 90 MB (21 MB com `-lowres`, não usado) |
| PNG 8160x6120 (50 Mpx) com `-max_alloc` de 64 MiB | falha (quadro de 150 MB); com 256 MiB passa, pico 170 MB |
| JPEG 14142x14142 (200 Mpx) | acima do limite: vira arquivo, sem prévia |
| JPEG truncado | prévia parcial (aviso "overread"), sem erro; é o que o `-xerror` deixa passar |
| GIF animado 10 quadros | prévia de 1 quadro |
| Texto renomeado para .jpg | `ffprobe` recusa; sem prévia |
| SVG | nunca chega ao `ffmpeg`: o tipo não é raster (`415`) |

Os testes `AttachmentImagePreview` e `ChatAttachmentController` rodaram também com esse `ffmpeg` montado no contêiner de testes: 23 passaram, 0 pulados.

Parte 2, mesmo contêiner e arquivos inventados (PNG 1x1 e GIF de dois quadros): `ffprobe -count_frames` com `nb_read_frames` 1 para o PNG e acima de 1 para o GIF animado (recusado); `ffmpeg` gera WebP válido (`RIFF....WEBP`) sem metadados.

## Foto da câmera no app Android

Problema relatado: a câmera abria e tirava a foto, mas a foto não aparecia anexada.

O que o código mostra (provado):
- Antes, "Câmera" usava o seletor de arquivo do WebView (wry 0.57, `RustWebChromeClient.kt`). O retorno ficava num callback só em memória; se o Android recriasse a atividade com a câmera aberta, o retorno se perdia.

Hipóteses (sem aparelho para testar):
- Um Samsung S20 FE com pouca memória pode encerrar o processo com a câmera aberta.
- A página recarregada pode perder o evento se o retorno chegar antes dela.
- Alguns apps de câmera devolvem OK com arquivo vazio; hoje isso é descartado sem erro.

Mudança: a câmera usa o mesmo caminho nativo de "Fotos".
- `ActivityResultContracts.TakePicture` é registrado em `MainActivity` com chave fixa (`aegis-take-photo`), para o retorno cair no mesmo callback depois de recriar a atividade.
- O arquivo pendente é lembrado por um marcador em `cacheDir/camera-capture/pending.txt`, que sobrevive à recriação.
- O plugin nativo é um singleton do processo e guarda a primeira atividade, que pode já estar destruída. Por isso `takePhoto` abre a câmera pela atividade viva (`PluginManager.activity`), como o comando "Fotos" faz. Um teste confere isso no código.
- Segundo toque com a câmera aberta não abre outra câmera (`photoOpen` em `MainActivity`).
- O app não declara `CAMERA` (a permissão é removida do manifesto): com `ACTION_IMAGE_CAPTURE`, declarar sem conceder dá erro de segurança. Foto salva mas vazia mostra "Não foi possível anexar a foto".
- A foto entra por `SharedChatAttachments.acceptPhoto` e sai em `take()` igual a "Fotos": miniatura, máximo de 20 anexos e 512 MiB, orientação pelo `ImageDecoder`.
- O arquivo escrito decide, não o código de resultado: arquivo legível e não vazio é a foto, também com `RESULT_CANCELED` (visto em câmeras de fabricantes; hipótese para o Samsung, não provada). Sem arquivo ou vazio e sem confirmação é cancelamento, sem aviso. Se a câmera devolveu um uri nos dados, ele preenche o arquivo vazio (miniatura devolvida não é usada: seria uma foto degradada).
- Se ele confirmou (`RESULT_OK`) e a foto não pôde ser anexada, a mensagem traz um código do passo: M marcador ausente, A arquivo ausente, V vazio, R ilegível, T grande demais, L falha ao ler a foto, X erro inesperado. O código vai só na mensagem; não há linha em "Diagnóstico".
- A chamada `takePhoto` termina quando a câmera volta (como "Fotos"); a página então pede os arquivos. O evento e o marcador continuam valendo se o processo ou a página forem recriados, e a página também pede ao voltar a ficar visível.
- Soltar o anexo apaga o arquivo. Restos de processo anterior são apagados uma vez por processo, menos o pendente.
- Rascunho e outros anexos não são tocados.

Fontes:
- Android Developers, "Take photos with a camera app" (developer.android.com/media/camera/camera-intents): captura por Intent com arquivo de saída. Conferida nesta sessão.
- AndroidX, Activity Result API (`registerForActivityResult`, chave fixa, `TakePicture`): registro antes da criação e chave estável. Não foi possível ler a página oficial nesta sessão; conferir antes de publicar.
- Capacitor Camera e Chromium SelectFileDialog: não consultados.

Limites:
- Se o processo morrer antes de o Android devolver o resultado, o marcador fica e é descartado na próxima captura. shortcut: foto de processo morto sem resultado não é recuperada, reavaliar se o aparelho mostrar perda.
- Nada disso foi rodado num Samsung S20 FE. Testes: `CameraCaptureTest` (JVM) e `chat-attach-menu-browser.mjs` (botão "Câmera" com handler nativo) e `chat-camera-browser.mjs` (ChatView real: miniatura no compositor, rascunho mantido, página recarregada antes da foto chegar).

## Limites conhecidos

- JPEG com mais de 512 KiB de metadados antes do tamanho fica sem largura e altura no envio e ganha na primeira prévia.
- Imagem enviada com tipo declarado que não é `image/*` ganha o tamanho só na primeira prévia.
- Pinça tratada por ponteiros, não testada em aparelho físico.
- Parte 2 não foi exercida com um provedor de modelo real nem com o app: os testes usam leitores e armazenamento falsos.
- Persistência do `sourceUrl` no anexo (`ScriptArtifacts.AttachAsync`) não tem teste de banco nesta entrega; a cobertura é por leitura do código.
- Os testes de `ffmpeg` da parte 2 (animado, reencode) são `FfmpegFact` e pulam no contêiner de testes, que não tem `ffmpeg`; foram conferidos só pelos comandos na imagem `aegis-dev-backend`.
- O limite de 4 conta só as imagens do `attach_image`, não as de scripts.
- O lugar da imagem é reservado antes do download e devolvido se falhar, então chamadas paralelas no mesmo turno respeitam o limite de 4 (teste com download parado).

## Testes

Servidor: `AttachImageToolTests` (endereço privado, redirecionamento privado, DNS privado, tamanho, servidor lento, não imagem, SVG, animado, quinta imagem, falha depois da imagem, endereços relativos, instrução no texto alternativo), `AttachmentImagePreviewTests` (tamanho por cabeçalho, orientação, truncado), `ChatAttachmentControllerTests` (prévia 200/404/415, inline só raster, 400 e 409 em texto e em stream, tamanho no envio e na primeira prévia), `ChatMessageEditTests` (edição com imagem e com mensagem falada). App: `chat-images-browser.mjs` (`npm run test:chat-images`) e `chat-edit-browser.mjs`; capturas com `AEGIS_SCREENSHOT_DIR`.

## Limite de tamanho e recusa do modelo

- O modelo recusa imagem com mais de 8000 pixels em um dos lados (documentação de visão da Anthropic). O app não anexa essa imagem: mostra o nome, o tamanho e o limite, e mantém o texto e os outros anexos. O servidor aplica a mesma regra antes de salvar a mensagem (`attachment_image_too_large`).
- Imagem acima do limite que já está numa conversa fica fora do pedido, com uma nota para o modelo. Assim ela não bloqueia as próximas mensagens, e editar ou reenviar funciona sem ela.
- Recusa definitiva do provedor aparece com o motivo. "Tenta de novo" fica só para falha temporária. O tipo e o motivo vão para `llm_request_audits`.
