# Anexos no chat

O botão **+** à esquerda do campo de mensagem aceita até **20 arquivos por mensagem**, com até **512 MiB por arquivo** no Android e no Windows. Os anexos podem somar **10 GiB**. Imagens, planilhas e ZIPs têm o mesmo limite de tamanho. Você pode digitar ou ditar a pergunta. No Android também pode compartilhar vários arquivos de outro app para a Aegis e acrescentar a pergunta antes de enviar. O histórico permite baixar o original. A Aegis pode consultar imagens já anexadas à mesma conversa quando precisar delas. Se houver várias imagens parecidas, o nome do arquivo ajuda a identificar a certa.

No celular, o **+** abre um menu com **Câmera** (tira a foto e a anexa), **Fotos** (galeria do Android, várias fotos e vídeos de uma vez) e **Arquivos** (gerenciador de arquivos, como antes). No computador, o **+** continua abrindo os arquivos direto. Os testes de navegador simulam o toque; só um celular real confirma a câmera, a galeria do Android e o gesto de voltar com o menu aberto.
[Compartilhamento no Android](https://developer.android.com/develop/ui/compose/sharing/receive)

Cole o endereço de uma página ou documento online diretamente no campo de mensagem. Ao colar só a URL, a Aegis cria um cartão de anexo. No Android, **Compartilhar → Aegis** recebe links e textos selecionados, além de arquivos como fotos, vídeos, PDFs e documentos de escritório. Tudo chega como rascunho para revisar e enviar. Links contam no total de 20 anexos e podem ser abertos no histórico em qualquer Node.

O endereço integral fica no seu histórico. Para analisar uma página pública quando a pergunta pede isso, a Aegis usa a pesquisa web existente. A referência entregue à pesquisa exclui parâmetros e fragmentos que podem conter chaves ou dados privados. Esse caminho pode apontar para um conteúdo diferente do original. Para um documento com acesso restrito ou que dependa desses parâmetros, compartilhe ou envie o arquivo. O backend privado não abre a URL diretamente.
[Entradas da folha de compartilhamento](https://developer.android.com/develop/ui/compose/sharing/receive) · [Pesquisa web hospedada](https://developers.openai.com/api/docs/guides/tools-web-search) · [Como exportar documentos do Google Drive](https://developers.google.com/workspace/drive/api/guides/manage-downloads)

A contagem segue o limite publicado para o ChatGPT na web. A OpenAI informa 512 MB por arquivo, com tetos menores para imagens (20 MB) e planilhas (cerca de 50 MB). A documentação não especifica um limite total em bytes para uma mensagem. Os 10 GiB da Aegis correspondem a 20 × 512 MiB.
[Notas de versão do ChatGPT, 13 de fevereiro de 2026](https://help.openai.com/pt-br/articles/6825453-chatgpt-release-notes) · [Limites de upload do ChatGPT](https://help.openai.com/pt-br/articles/8555545-uploading-files-and-audio-to-chatgpt)

Antes de enviar, confira os anexos na faixa acima do texto. As imagens aparecem em miniatura. Documentos, ZIPs e formatos de imagem que o dispositivo não consegue exibir recebem um cartão com o nome do arquivo. Use o × para remover um anexo. Se faltar espaço na tela, deslize a faixa para ver os demais.

A prévia é local. O seletor, a colagem e o arraste usam uma URL temporária do arquivo, liberada quando o cartão sai da tela. Para fotos compartilhadas por outro aplicativo Android, a ponte nativa fornece uma miniatura reduzida, e o envio continua usando o original.
[Miniaturas de arquivos locais na Web](https://developer.mozilla.org/en-US/docs/Web/API/File_API/Using_files_from_web_applications#example_using_object_urls_to_display_images) · [Decodificação de imagens no Android](https://developer.android.com/topic/performance/graphics/load-bitmap)

## Envio e armazenamento

O cliente registra o tamanho do arquivo e envia os dados binários em blocos numerados de até 4 MiB. Um bloco idêntico pode ser retransmitido. A API verifica se todos chegaram antes de vincular os originais à mensagem. Os blocos ficam no PostgreSQL e o download aceita intervalos de bytes. Os envios que ficaram sem mensagem expiram depois de 24 horas. O limite de 8 MiB no JSON continua atendendo às versões antigas que enviam arquivos em base64.
[Leitura em partes no navegador](https://developer.mozilla.org/en-US/docs/Web/API/Blob/slice)

Um proxy externo precisa aceitar corpos de pelo menos 4 MiB para os blocos. A rota de mensagens mantém o limite de 12 MiB para o envelope usado pelas versões antigas.
[Configuração de tamanho no Nginx](https://nginx.org/en/docs/http/ngx_http_core_module.html#client_max_body_size)

## Arquivos gerados pela Aegis

Os arquivos que o Python gera para entrega aparecem na própria resposta, inclusive quando um trabalho termina em segundo plano. No Android ou Windows, toque ou clique no nome para baixar o original. Ao reabrir a conversa, o arquivo continua disponível. Uma nova versão entregue em outra mensagem preserva a anterior.

O Code Interpreter da OpenAI descreve o resultado de um script com referências a arquivos na mensagem da assistente. Na Aegis, o backend guarda os bytes em blocos no PostgreSQL privado e vincula os arquivos à resposta quando ela é salva. Cada link usa os identificadores da mensagem e do anexo.
[Arquivos gerados no Code Interpreter](https://developers.openai.com/api/docs/guides/tools-code-interpreter#dealing-with-citations)

## Leitura pela Aegis

A Aegis recebe uma prévia dos anexos. Em texto, CSV, JSON e código, ela pode buscar uma expressão ou ler outro trecho quando a resposta estiver fora da prévia. Em DOCX, XLSX e PPTX grandes, o servidor extrai até 128 MiB de texto, lendo até 512 MiB de XML. Se a extração for parcial, a Aegis recebe um aviso sobre o alcance da busca. PDFs pequenos e imagens compatíveis podem seguir diretamente para o modelo. Em PDFs grandes, o servidor usa o Poppler para obter uma prévia e consultar o texto por página. Imagens grandes recebem uma prévia visual reduzida com libvips.
[Poppler](https://manpages.debian.org/bookworm/poppler-utils/pdftoppm.1.en.html) · [Miniaturas com libvips](https://www.libvips.org/API/current/using-vipsthumbnail.html)

Num ZIP, cada entrada conserva seu caminho. A Aegis pode listar arquivos por nome, consultar uma entrada e cruzar dados de pastas diferentes. O índice comporta até 4.096 entradas no conjunto de anexos, com até 2 GiB de conteúdo descompactado para leitura e dois níveis de ZIPs internos. A prévia textual inicial soma até 96 mil caracteres. O leitor sinaliza cortes e limites, e o tamanho da prévia não reduz o arquivo disponível para download. ZIPs ilegíveis ou com senha não podem ser interpretados.
[Arquivos ZIP no .NET](https://learn.microsoft.com/en-us/dotnet/api/system.io.compression.ziparchive?view=net-8.0)

## Perguntas sobre vídeos

Anexe um vídeo MP4, MOV, WebM ou MKV e pergunte sobre o que aparece ou é dito. Se souber o horário, indique o trecho, como “O que aparece na tela entre 00:12 e 00:18?”. Os horários citados na resposta abrem o vídeo no ponto indicado. A reprodução usa os codecs disponíveis no aplicativo. Se o formato não tocar ali, o original continua disponível para download. Você pode pedir que a Aegis reveja um trecho na mesma conversa.

O servidor privado abre o original com FFmpeg. A visão geral distribui até oito quadros pelo vídeo. Para uma pergunta sobre um intervalo, a ferramenta examina até doze quadros nesse trecho. Se a pergunta depender da fala, ela extrai até 60 segundos por consulta e usa a configuração de transcrição da Aegis. O modelo recebe apenas quadros selecionados e texto. O provedor de transcrição recebe só o áudio do trecho solicitado. São até quatro consultas de vídeo por pedido, das quais até duas incluem transcrição. O limite de upload continua sendo 512 MiB por arquivo.
[Seleção de faixas no FFmpeg](https://ffmpeg.org/ffmpeg.html#Stream-selection) · [Resultados de ferramentas com imagens na OpenAI](https://developers.openai.com/api/docs/guides/function-calling#formatting-results) · [Horários na transcrição ElevenLabs](https://elevenlabs.io/docs/api-reference/speech-to-text/convert)

A Aegis pode anunciar a análise e concluí-la em segundo plano. Um evento breve pode cair entre os quadros, e texto pequeno ou fala difícil de ouvir pode ficar sem confirmação. A resposta indica o trecho que sustenta o que foi encontrado e sinaliza quando a análise foi parcial.
[Moment-Video, avaliação de eventos breves](https://arxiv.org/html/2606.02522#S4.SS3)
