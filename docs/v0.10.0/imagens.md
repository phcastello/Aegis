# Imagens na conversa (v0.10.0, lado servidor)

Estado: parte 1 (servidor) e parte 3 (arquivos de edição) implementadas. Parte 2 (`attach_image`) não implementada nesta entrega. O contrato com o aplicativo está no documento de contrato da faixa de planejamento da versão.

## Referências consultadas

- OWASP File Upload Cheat Sheet: decidir o tipo pelos bytes, não pela extensão. Aplicado: o `contentType` de cada anexo vem de `ChatAttachmentContent.Identify`, que lê a assinatura do arquivo.
- OWASP SSRF Prevention Cheat Sheet: bloquear endereços privados e revalidar redirecionamentos. Não aplicado nesta entrega, pois depende da parte 2.
- Ressalva: estas referências foram usadas como orientação conhecida. Não foram reabertas nesta sessão; a conferência com as fontes primárias fica pendente.

## Decisões

- Tipo de imagem: `image/png`, `image/jpeg`, `image/webp` e `image/gif`. SVG, HTML e qualquer outro tipo nunca são servidos inline nem como prévia.
- Prévia (`?preview=1`): `ffprobe` lê largura e altura antes de decodificar. Recusa mais de 40 Mpx, entrada acima de 25 MiB e prévias acima de 8 MiB. `ffmpeg` gera WebP com lado maior até 1024 px, sem metadados (`-map_metadata -1`), orientação aplicada e só o primeiro quadro. Limite de tempo de 20 s, no máximo 2 conversões simultâneas, e o mesmo `prlimit` usado nos vídeos.
- Original em tamanho real (`?inline=1`): só para tipos raster, com `nosniff` e cache privado.
- Cache: o cache é do navegador (`private, max-age=31536000, immutable`), porque um anexo nunca muda. Não há cache no servidor nesta entrega.
- Sem migração: `isImage` deriva de `contentType`. Largura e altura não são gravadas.
- Edição com arquivos: `ChatService` busca os arquivos da mensagem substituída e os envia ao modelo depois dos arquivos novos, como em mensagem normal. A gravação continua a mover os arquivos no commit da edição.

## Limitações conhecidas

- Os testes de prévia com `ffmpeg` (`ValidPngGivesWebpPreview`, `HugeDeclaredDimensionsAreRefusedBeforeDecoding`) são pulados no contêiner de testes, que não tem `ffmpeg`. Não há prova de execução real da prévia neste ambiente.
- Imagem truncada e animada: a prévia usa o primeiro quadro e `-xerror`; o comportamento com arquivo truncado não foi medido.
- Sem testes de ataque da parte 2 (redirecionamento para endereço privado, servidor lento, página que não é imagem), porque a parte 2 não existe.
