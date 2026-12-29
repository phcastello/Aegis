# Aegis v0.8.0 — primeiro incremento hands-free Android

O [polish hands-free](hands-free-polish.md) acrescenta sincronização com o chat
aberto, continuidade renovável de dez segundos e painel visual inferior. Ele
preserva a coleta de ativações publicada na `unstable.10`; as evidências e a
distribuição desse refinamento estão no documento específico.

Implementação na branch `feat/v0.8.0-hands-free`, derivada de `913e629`
(`feat/v0.8.0-wakeword-poc`), que contém a main `8607dc0`. A worktree original
e suas alterações locais foram preservadas. Esta entrega prepara interação real
e diagnóstico no Node existente; a homologação no telefone ainda é necessária.

Distribuição atual publicada: **0.8.0-unstable.12**, código Android
**8000012**, fonte `eec07bb3b4b8d85d2588f0352e2e777cdafb0a1b`. Disponível em
**Configurações → Atualizações** ou pelo
[APK oficial ARM64](https://github.com/phcastello/Aegis/releases/download/node-v0.8.0-unstable.12/Aegis-Android-arm64.apk).
O [pipeline conversacional](conversational-pipeline.md) registra reasoning low,
STT streaming, memória sob demanda, unidades finais de fala, player Android
compartilhado, implantação e medições completas. A meta de quatro segundos e
as limitações de qualidade e homologação física estão explicitadas ali.
As [correções e evidências da preview](preview-corrections.md) registram a consulta
real em debug/minificado, a publicação e os limites físicos. A
[primeira distribuição](validation-and-publication.md) permanece documentada como
histórico; o bloqueio de configuração da `unstable.2` foi corrigido.

## Instalação e ativação

1. Instalar a distribuição de desenvolvimento assinada por cima do Node
   existente. Preservar instalação, dados, pareamento e certificado; não
   desinstalar nem limpar dados. A versão efetiva e o código são os reservados
   pelo publicador, registrados no feed e em Configurações → Sobre.
2. Transferir privadamente `aegis.int8.tflite` para o telefone. O arquivo preparado
   no servidor está em
   `~/.local/share/aegis/private/hands-free-model-20261031/`, com manifesto privado.
   Não publicar esse arquivo nem os WAVs. O script
   [export-private-model.py](../../scripts/hands-free/export-private-model.py)
   confere o cache canônico e prepara uma cópia privada; não treina nem troca pesos.
3. Abrir **Configurações → Áudio e voz → Hands-free**. Com a escuta desligada,
   **Importar modelo privado** pelo seletor de arquivos do Android, se ainda
   ausente. Modelo já importado e válido é preservado na atualização.
4. **Permitir microfone**, selecionar Aegis na interface oficial de assistente do
   Android e ligar **Escutar “Aegis”**. Manter as notificações/indicadores normais
   do sistema. O papel de assistente não concede DSP nem privilégios de sistema.
5. Conferir o estado. **Diagnóstico** usa a mesma captura/detector, emitindo sinal
   e contadores sem STT/chat. Desmarcá-lo para testar interação real.

Dizer “Aegis, o que tem de importante hoje?” sem pausa obrigatória após o nome.
Testar inicialmente com o Node aberto, com outro aplicativo e com a tela bloqueada.
Não é necessário abrir o chat ou desbloquear para processar e ouvir o turno.
Uma sessão hands-free inicia sua própria conversa e mantém esse destino nas
continuações, mesmo que a interface navegue. Não incorpora rascunhos digitados.

Para interromper, usar **Cancelar interação**, o botão da sessão nativa ou
**Desligar** na notificação. Encerrar um turno volta à wake word; desabilitar a
configuração libera a escuta. Para recuperar indisponibilidade, conferir modelo,
microfone, papel de assistente, pareamento e conexão; reabrir o Node e retomar a
configuração. Modelo ausente/corrompido requer importação válida. O Android pode
exigir nova concessão nas configurações do sistema após revogação permanente.

## Responsabilidades e fluxo

| Camada | Implementação e contrato |
| --- | --- |
| Captura/sessão | `NodeHandsFree.kt`: controlador nativo independente do WebView, com um proprietário de AudioRecord. |
| Detector | `cpp/`: frontend adaptado do Home Assistant, TFLite Micro e JNI; modelo carregado da área privada. |
| Buffer/VAD | `NodeHandsFreeAudio.kt`: ring limitado, WAV PCM e endpointing local. |
| STT/backend | `NodeHandsFreeBackend.kt`: endpoints existentes, identidade/conversa fixadas, limites e cancelamento. |
| Reprodução | `NodeHandsFreePlayback.kt`: voz existente em PCM mono 24 kHz, AudioTrack e conclusão pelo playback head. |
| Sistema/apresentação | `NodeVoiceInteractionService.kt` e `NodeVoiceInteractionSession.kt`: assistente oficial, painel discreto e notificação. |
| Instrumentação | `NodeHandsFreeMetrics.kt`: agregados locais, sem conteúdo, exportados pelo seletor de documentos. |
| Configuração/áudio manual | Controle fechado Rust/JNI, `HandsFreeSettings.vue` e lease de áudio no cliente compartilhado. |

A espera captura PCM16 mono 16 kHz localmente em leituras bloqueantes de 3.200
amostras (200 ms). Features de 10 ms e stride de três frames são processados
internamente; não há timers Kotlin de 10 ms. Não há STT/LLM contínuo, envio
ambiental, áudio em disco, atualização do WebView por frame ou polling da UI
para sustentar a escuta. Taxa não suportada resulta em indisponibilidade; não
foi introduzido resampling sem validação.

O ring guarda até 40.000 amostras (2,5 s). Na ativação, captura e detector não
fecham/reabrem o microfone: o bloco inteiro já recebido, incluindo áudio após o
evento, entra no comando. O sinal próprio local de 40 ms (duas notas com envelope)
é disparado em player separado, sem bloquear nem silenciar a captura. A apresentação é independente dessa passagem; não usa overlay genérico
nem consulta screenshots/conteúdo do aplicativo em primeiro plano.

O painel ajusta a janela de `VoiceInteractionSession` explicitamente para
altura `WRAP_CONTENT` e gravidade inferior em `onShow()`, depois da criação
pelo framework. Não escurece a tela nem solicita mantê-la ligada. A gravidade
isolada deixava a janela padrão de tela inteira; a
[investigação AOSP](android-hands-free-research.md#geometria-do-painel-nativo)
registra a ordem de callbacks e a decisão. Tamanho e navegação no telefone
continuam pendentes de homologação física.

O endpointing usa libfvad/WebRTC local fixado, em frames de 20 ms, somente na
captura do pedido e na continuação. O início exige 80 ms de evidência; o piso de
ruído continua sendo atualizado sem depender de uma fala previamente assumida.
A ativação não força `hasSpeech`: o pre-roll é analisado integralmente. Áudio
variável curto e incerto é conservado para STT, evitando eliminar pedidos curtos
já presentes quando chega a detecção. Silêncio comprovado é descartado localmente.
Uma invocação verdadeira já contém fala e pode precisar do STT para ser distinguida
de um pedido. Endpoint: 800 ms sem fala, timeout de 3 s sem início após ativação,
limite de 20 s após ativação mais pre-roll. Ver [evidência e limites](preview-corrections-vad.md).

### Fala longa (Android)

Um pedido não é mais cortado aos 20 s. Perto de 15 s, num pequeno intervalo entre palavras, o texto
dito até ali é julgado em silêncio pelo mesmo juiz do pedido normal ("foi dito para ela?"): primeiras palavras
ou conversa em andamento (mesma regra de 5 minutos e mesmo filtro de mensagens esquecidas do chat). A gravação
e a escuta não param durante a checagem, e o texto dela nunca é guardado nem registrado.
- Para ela: o limite cresce mais um intervalo de checagem (20 s) e, num novo pequeno intervalo entre palavras, o texto
  até ali é julgado de novo, no máximo 6 checagens e até o limite absoluto de 2 minutos; a captura termina na pausa
  normal dele. Fala longa de verdade, com palavras novas a cada checagem, segue inteira até 2 minutos. Nos últimos
  15 s o painel mostra a linha discreta "Está acabando o tempo desta fala"; no limite o pedido é enviado, nunca jogado fora.
- Não é para ela (TV, ligação): a captura fecha e é descartada na hora, sem mensagem, resposta ou registro (a coleta opcional de clipes, se ligada, segue como antes).
- Sem veredito (juiz fora do ar, rede lenta ou ainda sem texto): segue até 30 s e pergunta mais uma vez; sem
  veredito de novo, o pedido termina ali como hoje.
- Transmissão: o servidor aceita `{"type":"checkpoint"}` na sessão do pedido (as partes são fechadas em um corte
  curto, a cada checagem, 20 s depois da anterior, e os textos são juntados na ordem) e anuncia `longSpeech` no `ready`;
  `POST /api/voice/direction` devolve só o veredito. Cliente antigo continua igual; cliente novo com servidor
  antigo (sem `longSpeech`) para aos 20 s. A transcrição sem tempo real aceita até
  `AEGIS_STT_MAX_RECORDING_SECONDS` (125 s no código; o Compose e o `.env.example` ainda trazem 90, então uma instalação nova precisa pôr 125). Não repetimos uma sobreposição de palavras no corte: ele é feito
  num pequeno intervalo de energia, ou no máximo 2 s depois do ponto previsto.
- A checagem usa a conversa em andamento do despertar (regra de 5 minutos), não só a do turno. Falando por cima
  da voz dela, a espera pela captura e a transcrição final crescem com o tamanho do áudio (até 2 minutos).
- Sem a transmissão (ruído de fundo constante no despertar, ou transmissão que cai antes da primeira checagem), o
  pedido termina no limite de 20 s e o resto vai como outra mensagem. Se o servidor de produção fixar
  `AEGIS_STT_MAX_RECORDING_SECONDS` abaixo de 125, áudio mais longo é recusado: conferir antes de publicar.
- Janela de resposta ("quer uma pesquisa mais aprofundada?" e a resposta dele): usa o mesmo caminho e a mesma regra de
  fim de fala do primeiro chamado (`handsFreeCommandCapture`), com o piso de ruído medido no áudio de antes da fala
  (a resposta nunca define o próprio piso). O piso do primeiro pedido só vale quando não há áudio suficiente antes da
  resposta para medir (resposta muito logo no começo da escuta); se mediu e achou um ambiente quieto ou variável, a
  resposta fica sem piso, como o primeiro chamado, e não herda o piso antigo. Antes, a resposta ficava sem piso e um
  ruído que o detector toma por fala mantinha a captura aberta; um "não" curto era julgado como "para ela" e o limite
  crescia de 20 s para 2 minutos. A ativação pelo assistente também mede o piso agora.
- Rede de segurança da fala longa (pedido normal, resposta, ativação e falas por cima da voz dela, pelo mesmo código):
  - Duas olhadas antes da primeira checagem, perto de 5 s e de 10 s, só contam palavras (sem juiz, sem texto guardado).
    Se na segunda não surgiu palavra nova desde a primeira, ou se não houve palavra em nenhuma das duas, o pedido termina
    ali e o que foi dito é enviado: um "não" curto com ruído parado ou variável termina em cerca de 10 s, não em 35 s.
    Fala longa de verdade traz palavras novas a cada olhada e segue até 2 minutos.
  - Falta de dado não encerra nada: a olhada só vale se chegou um parcial (ou uma parte fechada) do provedor depois da olhada
    anterior (na primeira, pelo menos um). Senão o servidor responde `words: null` e a captura segue até a checagem de 15 s.
    O pedido só termina com duas olhadas válidas. Falando por cima da voz dela, transcrição que falha também é "não se sabe":
    não encerra, e a checagem seguinte cobre o mesmo trecho; a segunda olhada só é pedida depois da resposta da primeira.
  - Medido em 2026-12-29 no serviço real (`scribe_v2_realtime`, commit manual), com **voz sintética**, não com a dele. Palavras
    em 3/5/7,5/10/12,5/15 s: fala longa 10/16/20/30/38/49 e 11/21/26/41/43/53; com chuva gravada 9/13/24/34/41/50; com
    aspirador gravado 7/13/22/27/38/47. Uma palavra com ruído ou chuva: sempre 1. Pergunta curta com aspirador: sempre 4.
    Só ruído: um parcial aos 2,1 s com 1 palavra inventada, depois nenhum, e texto final vazio (portanto só termina na checagem
    de 15 s). Os parciais vêm cerca de uma vez por segundo, o primeiro aos 2,1 s, com intervalo máximo de 2,1 s.
  - A contagem não fecha parte nenhuma do áudio. O servidor responde `{"type":"look"}` com o número de palavras já ouvidas
    (partes fechadas mais a que ainda está sendo falada); o texto parcial do provedor continua sem ser enviado, guardado
    ou registrado (ver `docs/v0.10.0/hands-free-palavras.md`). O servidor anuncia `looks` no `ready`. Falando por cima
    da voz dela não há transmissão: cada olhada transcreve só o pedaço novo do áudio (5 s), nunca o áudio todo de novo.
  - Da primeira checagem positiva em diante, só o que foi dito DEPOIS do último texto aceito como dele é julgado, com o
    texto aceito como contexto (`before` em `POST /api/voice/direction`; o servidor responde `context: true`). Se esse
    trecho claramente não é para ela (TV, conversa ao redor), o pedido termina e só o texto aceito antes é enviado: o
    trecho posterior não entra no pedido, nem no texto nem no áudio de reserva, e não é registrado. Ele já passou pela
    transcrição e pelo juiz. A coleta opcional de ativações, se ligada, grava durante a captura e apaga esse trecho ao
    fechá-la; uma exportação feita no meio da captura, ou o app encerrado antes de fechá-la, ainda pode contê-lo. O juiz recebe a ordem
    de ignorar só com indício claro, e uma história ou citação dele mesmo conta como dele. Juiz sem resposta, ou servidor
    antigo (sem `context`): não corta, segue como antes. Sem palavra nova depois do texto aceito, termina e envia tudo.
  - Servidor antigo (sem `looks`): sem olhadas, primeira checagem aos 15 s e demais regras como antes. App antigo com
    servidor novo: nada muda, nunca pede olhada nem manda `before`.
  - Por que contar em vez de fechar mais um ponto de corte: cada checkpoint fecha uma parte no provedor e o servidor aceita
    no máximo 6 (`MaximumCheckpoints`). Duas olhadas por corte tirariam 2 dos 6 e a fala longa pararia perto de 95 s, e
    um corte fora de um intervalo entre palavras pode partir uma palavra. A contagem a partir do parcial não fecha parte
    nenhuma (nenhuma palavra partida, os 6 cortes intactos) e basta um número. Limite: o parcial do provedor pode inventar
    palavras para ruído (por isso ruído que vira palavra nova a cada olhada ainda cai na checagem de 15 s e nas seguintes).
- Windows e Fedora (Rust) continuam com 20 s e sem essas regras (olhadas, texto aceito e corte): não foram alterados.

O TTS existente chega como PCM s16le mono a 24 kHz e é entregue incrementalmente
ao AudioTrack, com backpressure, buffer limitado e recomposição de amostras entre
chunks ímpares. O download não acumula a resposta inteira. EOF HTTP não conclui o
turno: o player espera as amostras realmente reproduzidas, e falha/cancelamento
aborta o fluxo. Ver [streaming e testes](preview-corrections-streaming.md).

STT vazio ou somente a invocação não cria conversa nem chama o modelo. O
[contrato conversacional](hands-free-backend.md) acrescenta origem `hands_free`
e decisão estruturada no mesmo turno. As ferramentas mantêm suas confirmações.
Erros, cancelamentos e resultados atrasados não redirecionam a sessão.

Durante o processamento remoto, o Android também observa fala qualificada pelo
microfone local, sem reativar o detector de wake word. No começo da reprodução,
encerra essa escuta e retoma o caminho de barge-in com a referência e a posição
do AudioTrack para reduzir o eco da própria Aegis. Veja a
[interrupção durante processamento](android-processing-barge-in.md), incluindo
o protocolo de transferência e as limitações de homologação.

O monitor estima o nível de fundo do microfone no início da reprodução.
O barge-in automático exige fala acima desse fundo e evidência acústica independente
na comparação com o PCM já reproduzido. A confirmação acontece enquanto
a resposta toca, sem alterar o volume ou interromper o AudioTrack por uma
suspeita. Em trechos ambíguos, a resposta segue normalmente e o app
aguarda evidência suficiente, inclusive nas pausas naturais da voz.
Uma fala curta ou baixa pode terminar antes da confirmação. O relatório
sem áudio registra o resultado, o fundo, o pico da detecção e o volume de
mídia nas confirmações.

Durante a resposta e a preparação do modelo, o painel expõe a disponibilidade
de interrupção ao leitor de tela. A apresentação visível usa o título Aegis,
a animação centralizada e, quando houver, a transcrição ou o erro real.
Tocar fora do card, a ação acessível de dispensar ou Voltar com foco no painel
cancelam a interação atual; ocultações de lifecycle por si só não cancelam.
Quando a fala é confirmada, retorna ao
visualizador de escuta. A pessoa pode concluir o pedido em andamento na
mesma conversa, sem beep ou nova invocação.

Ao confirmar fala por cima, o AudioTrack descarta o áudio pendente e o
cliente solicita o cancelamento daquele turno. Se a captura aprovada
terminar vazia, o painel concede uma nova janela curta de escuta na
mesma conversa. Quando a captura concorrente está indisponível, a
resposta continua sendo reproduzida.

Após o fim real do AudioTrack, `continue` abre até dois segundos para **início**
de fala; uma fala iniciada a tempo segue até o endpoint/limite normal. `close`,
decisão ausente/inválida, falha de reprodução ou ausência de fala volta à wake
word. A decisão não desliga hands-free.

O chat pede exclusividade antes de gravação ou reprodução manual e a libera
após parar tracks/reprodução. Callbacks de uma operação antiga não liberam uma
lease nova. O Windows e a PWA preservam seus caminhos de áudio existentes.

## Sistema, recursos e limites

O Android mantém o VoiceInteractionService escolhido pelo proprietário. A
captura usa FGS do tipo microphone, permissões normais e a exceção documentada
para o aplicativo que fornece o assistente. O estado diferencia configuração
habilitada de recebimento confirmado de áudio. Nenhuma API oculta, root,
AccessibilityService, overlay genérico ou alteração global de otimização foi usada.

Modelo e estruturas são reutilizados no stream; reset recompõe também variáveis
streaming, conforme a PoC. Filas, buffers, duração de comando, downloads e TTS
têm limites. A espera não solicita wake lock próprio. Operações de sessão usam
wake lock parcial com timeout de segurança e liberação em todos os caminhos;
sua duração agregada é exportada. O comportamento real de suspensão/captura
precisa ser medido no telefone; não se presume DSP ou consumo de outro assistente.

Permissão/papel ausente, microfone silenciado, chamada, rota indisponível e falhas
de captura são representados como indisponibilidade. Há recuperação limitada e
sinais passivos do sistema; a escuta não disputa prioridade por usar fonte
VOICE_COMMUNICATION. Regras de compartilhamento e silenciamento variam entre
versões/fabricantes, exigindo a matriz física abaixo.

O Android pode entregar `onReady()` novamente à mesma instância do
[serviço de assistente](https://developer.android.com/reference/android/service/voice/VoiceInteractionService#onShutdown()) após `onShutdown()`.
A escuta precisa voltar a registrar os sinais do sistema e anexar o runtime
quando o papel continua ativo. Callbacks enfileirados de uma conexão anterior
são descartados. `onDestroy()` é terminal para aquela instância,
inclusive se chegar um callback tardio. Se o sistema continuar indicando o
papel selecionado sem conectar o serviço, as configurações do hands-free
oferecem acesso à seleção de aplicativos padrão para selecionar a Aegis novamente.

## Modelo e paridade

O artefato congelado tem 39.552 bytes, SHA-256
`f9be8104b6a82dc91ed38febd1601e07eca0ef51f2ebbec4899e06f6e3aea514`.
Importação e carga validam integridade e contrato do runtime antes da ativação.
Não há pesos no Git/APK público, treinamento, novos thresholds ou outro provedor
de STT/TTS. Fontes e dependências reutilizadas têm atribuição/licenças preservadas.

Ver [investigação Android/Home Assistant](android-hands-free-research.md),
[paridade e mecanismo ARM64](detector-parity.md) e
[resultados estruturados](detector-parity-results.json). A execução Linux,
compilação ARM64 e execução no telefone são evidências distintas. Diferenças
numéricas entre kernels são registradas mesmo quando os eventos concordam.

## Métricas e bateria

Em **Áudio e voz → Hands-free → Exportar métricas**, escolher um destino privado
para JSON. O formato `schema: 2` inclui catálogo de versão/build/modelo/configuração,
fronteiras observadas e agregados por identidade em cada data local. Os totais
anteriores são preservados e sua atribuição histórica fica explicitamente
desconhecida. A versão geral representa apenas a observação atual. Eventos e
catálogos são limitados; o overflow fica identificado sem inventar versões.
Não inclui comandos, transcrições, áudio, screenshots ou dados de outros apps.

Durações usam relógio monotônico, timestamps carregam fuso e mudanças de relógio
são sinalizadas. Após morte do processo, a lacuna desde o checkpoint é desconhecida;
ela não é somada à captura confirmada. Há retenção local limitada, agregação em
memória e persistência espaçada/eventos de estado. O JSON permite comparar escuta
solicitada, captura/detecção confirmadas, indisponibilidade, pausas, ativações,
resultados de comandos e latências agregadas.

O [baseline permanente](battery/baseline-2026-10-25_30/README.md) conserva os
seis dias originais e estimativas separadas. Seguir o
[protocolo de três dias](battery/three-day-protocol.md), excluindo 31/10 e qualquer
dia parcial de ativação. Não manter ADB/profiling durante o uso nem resetar
batterystats. Consumo baixo com serviço indisponível não representa eficiência.

## Homologação física ainda necessária

- Atualização assinada sobre a instalação do proprietário: identidade, pareamento,
  credenciais, preferências e conversas preservados.
- Replay ARM64 e chamada real sem pausa, silêncio/falsa ativação, voz baixa e ruído.
- Tela bloqueada/desligada, outro aplicativo, processo morto, reboot e retomada.
- Negar/conceder/revogar microfone, chave global, mudar assistente e alternar ativação.
- Ligação telefônica, outro gravador, headset/Bluetooth e mudança de rota sem
  forçar a perda do microfone concorrente.
- Beep não truncando pedido, VAD, timeout/limite, STT/backend/TTS indisponíveis,
  cancelamentos e painel sem desbloqueio.
- Reprodução nativa, conclusão real, continuação antes/depois do limite e nenhuma
  ativação pela própria voz; três dias completos de disponibilidade e bateria.
- Barge-in no alto-falante: deixar uma resposta longa tocar sozinha e depois
  interromper outra resposta com um pedido curto sem invocação. Conferir que o
  áudio antigo para, o começo da fala é transcrito e a resposta seguinte entra
  na mesma conversa. Repetir em volumes diferentes e com headset/Bluetooth.

Não foi declarado funcionamento no aparelho do proprietário. Ver
[verificações, commits e publicação](validation-and-publication.md) para a
evidência de software e o estado efetivo da distribuição de desenvolvimento.
