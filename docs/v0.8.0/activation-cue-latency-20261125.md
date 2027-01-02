# Latência do aviso de ativação — Android

Este documento registra as mudanças de cadência e transporte das prévias até
a `.40`. A política posterior de eleição imediata e as medições físicas estão
em [latência do aviso: medição no S20 FE](activation-cue-latency-20261125-field.md).
O tempo de detecção e o prazo de validade da candidatura continuam protegidos;
o servidor atual não abre mais uma janela de comparação com outros nós.

## Diagnóstico

O aviso sonoro de 40 ms é local. A rede não precisa entregar o som e o STT é iniciado **depois** da solicitação do aviso. O `AudioRecord` permanece capturando durante toda a decisão: a fronteira da palavra reconhecida, o áudio que já pertence ao comando e a janela do verificador não são reiniciados. A espera observada antes do aviso inclui outras etapas:

1. A captura ociosa trabalha com blocos de 3.200 amostras a 16 kHz (200 ms). A chamada Android `AudioRecord.read(..., READ_BLOCKING)` aguarda as amostras solicitadas ([documentação Android](https://developer.android.com/reference/android/media/AudioRecord#read(short[],int,int,int))). A detecção primária pode estar pronta antes de o bloco ser entregue ao Kotlin.
2. O verificador recebe exatamente 2.560 amostras (160 ms) de lookahead depois da decisão primária. O bloco seguinte pode ultrapassar essa fronteira mesmo que ela já seja suficiente.
3. O worker executa a verificação local e aguarda a eleição autenticada (contexto em [hands-free Windows e multinó](windows-hands-free.md)). Mesmo quando a internet/servidor já devolveu o vencedor, o recorder só observava esse resultado no fim do próximo bloco de 200 ms.
4. O Android confirma novamente o vencedor, inicializa a captura de comando a partir do PCM retido, solicita foco da mídia e marca o estado de escuta. Só então solicita a reprodução local. O worker do aviso prepara um `AudioTrack` estático; `play()` inicia o caminho de reprodução, mas não mede o instante acústico no alto-falante ([documentação Android](https://developer.android.com/reference/android/media/AudioTrack#play())).

Essas operações são sequenciais na implementação anterior. A diferença de tempo de detecção entre Android e Windows registrada em bancada (mediana de 320 ms, p95 de 400 ms) motiva conservar a arbitragem entre nós quando outros participantes ainda podem aparecer. Não se reduz janela, limiar nem quantidade de etapas do modelo de wakeword nesta alteração Android.

## Ajuste local

Enquanto existe uma candidatura automática normal aguardando o lookahead ou a eleição, o bloco solicitado ao mesmo gravador cai de 200 para **40 ms** (640 amostras). Com referência de mídia externa ativa, usa-se **80 ms** (1.280 amostras), pois a sincronização existente é limitada a 45 ms por leitura. Ambos são múltiplos do frame de 20 ms do cancelador de mídia. Fora da candidatura, inclusive na escuta ociosa, gravação de comando, continuação, diagnóstico e estudo isolado de bateria, permanece o bloco de 200 ms. Não há timer adicional, busy polling, novo gravador nem alteração da janela de captura.

O PCM recebido é anexado integralmente ao comando pendente antes de observar o resultado. A janela verificada continua contendo os mesmos dados: 40.000 amostras anteriores (limitadas pelo início da gravação) e 2.560 posteriores. A eleição, verificação de identidade/deadline, descarte dos perdedores, cancelamento, foco e reprodução do aviso mantêm os contratos anteriores. A alteração não antecipa o aviso para um nó ainda não eleito e não exige foco nem output de áudio em standby.

Em um fluxo contínuo ideal, o teto nominal da quantização de leitura para observar o resultado cai de 200 para 40 ms (80 ms com referência externa). Cada uma das duas esperas de leitura — lookahead e resultado da eleição — pode economizar até aproximadamente 160 ms na comparação de seus tetos (120 ms com referência externa); não se deve somar isso como garantia por ativação. Uma varredura simulada das 20 fronteiras primárias de 160 amostras dentro de um bloco demonstrou economia máxima de 2.560 amostras, ou 160 ms, na chegada ao lookahead no modo de 40 ms, verificando a igualdade de toda a janela PCM em ambas as cadências. Não se alterou a cadência do trabalho ocioso; o custo adicional de wakeups do candidato ativo continua limitado à curta janela da decisão.

## Diagnóstico no aparelho

O export de métricas hands-free passa a separar, para ativações automáticas efetivamente aceitas:

- `wake_primary_read_observation_estimate`: fronteira estimada por amostra até a observação primária; inclui efeitos de buffering, agendamento e inferência, não uma medição acústica.
- `wake_lookahead_wait`: observação primária até a submissão da janela ao worker.
- `wake_local_verification_wait`: submissão até a conclusão local do verificador (inclui espera da fila).
- `wake_coordinator_wait`: conclusão local até o retorno da decisão autenticada.
- `wake_grant_observation_wait`: retorno da decisão até a observação pelo gravador.
- `wake_grant_observed_to_cue_request`: observação até a solicitação do aviso (captura, foco, apresentação e estado).
- `wake_decision_to_cue_request_estimate`: tempo total aproximado da fronteira primária até a solicitação do aviso.

O worker também mede `activation_cue_enqueue_to_play`, tempo de enfileiramento/preparação do `AudioTrack` até retornar de `play()`, inclusive em avisos manuais/diagnóstico. A métrica é publicada depois da liberação da conclusão do aviso, evitando interferir no gate da captura. Cada estágio mantém contagem, total, mínimo e máximo por identidade no export existente; não registra PCM, texto, credenciais nem nomes de nós. A métrica anterior `wake_verification_and_election_wait` foi preservada. Nem o relógio estimado da captura nem a chamada `AudioTrack.play()` provam o instante acústico ouvido pelo proprietário.

## Validação selecionada

- 47 testes JVM passaram, incluindo as suítes de áudio, janela do verificador, candidato assíncrono e eleição. Foram compilados os arquivos Kotlin de produção correspondentes e o `NodeHandsFreeCue.kt` contra o SDK local; no host, os limites Android de identidade/transportador foram simulados, mantendo transporte OkHttp real contra um coordenador de teste loopback.
- Os novos testes exercitam cadência de leitura, igualdade de janela e sufixo do comando para 20 offsets, PCM retido durante a verificação, observação da conclusão, relógios do worker, e contratos estáticos de integração/ordem do aviso; os testes de eleição cobrem perdedores, decisões inválidas, deadline e alteração de identidade.
- 22 testes de contrato estático selecionados passaram (`hands-free-contract.test.mjs` e `hands-free-wake-cadence-contract.test.mjs`).
- Medição física no S20 FE, inclusive reprodução de mídia e arbitragem com outro nó, ainda pendente. Não se afirma economia de bateria nem latência acústica medida; a compilação integral Android não foi executada nesta rodada.

## Audição do sinal na prévia .38: transporte Android

No primeiro relatório físico da .38, três ativações aceitas apresentaram média de 1.181 ms em `wake_coordinator_wait` (1.016–1.266 ms), 1.596 ms entre a fronteira primária estimada e a solicitação do aviso, e 38 ms entre enfileirar o aviso e chamar `AudioTrack.play()`. São amostras pequenas, suficientes para distinguir a espera de coordenação da preparação do som, não para afirmar p95 ou identificar DNS/TCP/TLS isoladamente.

No Android, a candidatura automática continua sendo enviada somente após a confirmação local. Ela passa a comunicar `X-Aegis-Detection-Age-Ms`, a idade estimada da amostra primária no relógio monotônico que já controla o prazo de 2.000 ms (`MAX_AGE_MS - remaining`). Não há mudança no JSON, upload de áudio, nova requisição ou chamada preventiva de rede. Servidores anteriores ignoram o cabeçalho. A eleição pode aproveitar parte do tempo já gasto localmente sem antecipar o sinal antes da decisão autenticada do vencedor.

O cabeçalho opcional `X-Aegis-Election-Wait-Ms` é registrado somente em uma concessão válida e quando o tempo informado é um inteiro não negativo, único, dentro do prazo e menor ou igual à duração medida da chamada HTTP. Nesse caso, `wake_server_election_wait` é o tempo medido no árbitro e `wake_coordinator_transport_overhead` é o restante da chamada (rede, autenticação, processamento fora do árbitro e leitura da resposta; não é RTT puro da rede). Cabeçalho ausente, inválido, duplicado ou implausível deixa ambas as métricas ausentes, sem afetar a concessão. O diagnóstico anterior `wake_coordinator_wait` permanece disponível.

O cliente reutiliza o pool OkHttp compartilhado de até uma conexão ociosa, mas mantém essa conexão até cinco minutos em vez de 30 segundos. É a duração ociosa padrão do [ConnectionPool em OkHttp 4.12.0](https://github.com/square/okhttp/blob/parent-4.12.0/okhttp/src/main/kotlin/okhttp3/ConnectionPool.kt), com limite de conexões menor que o padrão. Isso permite a reutilização HTTP/TLS entre chamadas próximas quando o servidor e a rede preservarem a conexão; não cria probes, pings ou uma conexão permanente. O [ExchangeFinder](https://github.com/square/okhttp/blob/parent-4.12.0/okhttp/src/main/kotlin/okhttp3/internal/connection/ExchangeFinder.kt) valida a saúde das conexões reaproveitadas, inclusive em POST. Uma conexão perdida ainda pode falhar; não alteramos o prazo de candidatura, a configuração sem retry automático nem a política de redirecionamentos. A economia real de uma negociação TLS e qualquer efeito energético precisam ser medidos no aparelho.

Verificação: 49 testes JVM de áudio, janela do verificador, candidatura pendente e eleição passaram, com OkHttp 4.12 em servidor loopback e fronteiras Android de identidade/holder de transporte simuladas; 23 testes de contrato selecionados passaram. Foram testados a idade monotônica no cabeçalho, JSON compatível, concessão com tempo informado, cabeçalho ausente/duplicado/inválido/implausível e a ausência de métricas em decisões inválidas. Ainda não houve nova medição física desta revisão.

## Preparação do sinal e do painel após a concessão

O Android solicita o painel e o sinal antes de serializar o checkpoint de
métricas. O painel lê o estado de captura em memória, enquanto a configuração
continua usando o snapshot completo com bateria, modelo e permissões.
A confirmação da palavra, a concessão do servidor, a preparação da captura e
a verificação do foco de mídia continuam antes da solicitação do sinal.

O JSON sem áudio inclui `wakeActivations`, com as últimas 24 tentativas
automáticas registradas no Android e a versão e build de cada tentativa.
O histórico passa pelos checkpoints locais já existentes e pelo export.
Cada tentativa registra o resultado e os tempos disponíveis. Tentativas
rejeitadas, suprimidas, expiradas ou interrompidas também entram no histórico.
Os valores de `offsetsMs` usam o relógio monotônico do Android, a partir da
amostra estimada da decisão primária. A leitura do bloco pode começar antes
desse ponto, gerando um valor negativo. Etapas que não ocorreram ou que o app
não observou ficam ausentes.

- `candidate_read_started`, `candidate_read_returned` e
  `primary_candidate_observed` distinguem a espera pela leitura que trouxe o
  candidato e a observação pelo app. A estimativa usa a posição no bloco
  alinhada ao retorno da leitura. Aegis reutiliza essa leitura, pois o
  timestamp de captura do Android exige uma referência estável de posição e
  relógio e pode faltar em algumas rotas.
  [Timestamp do AudioRecord](https://developer.android.com/reference/android/media/AudioRecord#getTimestamp(android.media.AudioTimestamp,int))
- `verification_preparation_started`, `verification_worker_started`,
  `verification_finished`, `verification_and_claim_finished` e
  `result_observed` separam a espera pelo áudio adicional, a preparação e
  execução do verificador, a ida ao servidor e a leitura do resultado pelo
  capturador. Quando o transporte informa detalhes, o registro inclui tempos
  do árbitro, autenticação e rede. Parte deles se sobrepõe.
- `activation_authorized`, os marcos de foco de mídia, de solicitação do
  painel e do enfileiramento do bip cobrem a preparação após a concessão.
  O primeiro desenho do painel é observado dentro da View, antes da composição
  da imagem pelo Android.
  [Renderização de Views no Android](https://developer.android.com/develop/ui/views/graphics/hardware-accel#model)
- `cue_worker_started`, `cue_play_returned` e `cue_first_head_observed`
  distinguem a fila, a preparação do player e o avanço observado na reprodução.
  A posição reutiliza a checagem de conclusão já existente e pode faltar se
  o marcador chegar primeiro. O resultado distingue conclusão, cancelamento,
  falha de preparação, falha de reprodução e tempo limite.
  [Posição de reprodução do AudioTrack](https://developer.android.com/reference/android/media/AudioTrack#getPlaybackHeadPosition())

Para coletar, use o hands-free normal, com o modo de detecção sem comandos
desativado. Diga “Aegis” algumas vezes, anote o horário das tentativas lentas
e se o bip ou painel apareceu primeiro. Em **Configurações → Áudio e voz →
Hands-free**, use **Exportar relatório de bateria (sem áudio)**. O relatório
pode ser exportado sem iniciar teste de bateria. Ele contém tempos e estados,
sem áudio, transcrição ou identificadores do servidor.

O marco primário é uma decisão do detector. O primeiro desenho e a posição
do player são observações de software. Para medir fisicamente do fim de
“Aegis” até o bip, use o mesmo microfone externo, um único ouvinte por vez
e condições de áudio equivalentes entre dispositivos.

## Medição comparável no Windows e no Fedora

Em **Configurações → Áudio e voz → Hands-free**, a ação **Exportar latência
do hands-free (sem áudio)** salva um JSON local no destino escolhido pelo
usuário. O desktop conserva as últimas 24 tentativas automáticas detectadas
enquanto o app estiver aberto. O relatório traz a plataforma, a versão, o
resultado da candidatura e os marcos em `wakeActivations`. Use o hands-free
no modo normal para coletar os tempos de todas as etapas.
O cancelamento do pedido depois do bip fica fora da medição da ativação.

Windows e Fedora leem blocos de 20 ms, com uma inferência do Open v2 a cada
80 ms. O Android usa um detector primário seguido de confirmação. No
desktop, o zero de `offsetsMs` é o instante aproximado usado para o prazo da
candidatura, obtido no bloco que confirmou a palavra e descontando os blocos
pendentes de leitura. Use `candidate_read_started`,
`candidate_read_returned`, `detector_started` e
`primary_candidate_observed` para examinar o trecho local. A posição
estimada e os modelos são diferentes entre as plataformas. O fim físico da
palavra exige uma referência externa comum.

Use `claim_finished - claim_started` no desktop e
`verification_and_claim_finished - verification_finished` no Android para
comparar o pedido ao coordenador. O desktop inclui os tempos do árbitro e
da autenticação quando o servidor retorna cabeçalhos válidos. O restante
da medição via HTTP cobre o caminho até os cabeçalhos de resposta, incluindo
espera de rede e de processamento no servidor.

`capture_state_published` marca a emissão do estado no desktop.
`cue_enqueued` marca a solicitação do sinal em todas as plataformas.
No Windows, `cue_pcm_submitted` registra a aceitação do áudio pelo driver e
`cue_first_head_observed` aparece se a consulta de posição já observar
avanço. No Fedora, `cue_pcm_submitted` marca a escrita no pipe do
`pw-play`, e `cue_finished` marca a conclusão observada do processo.
Esses marcos descrevem a saída de software. Use um microfone externo para
comparar o instante em que o bip ficou audível.
[Posição de reprodução no Windows](https://learn.microsoft.com/en-us/windows/win32/multimedia/retrieving-the-current-playback-position) ·
[`pw-play` no PipeWire](https://docs.pipewire.org/page_man_pw-cat_1.html)

Faça primeiro uma série de chamadas com cada aparelho ouvindo sozinho, na
mesma distância e usando o alto-falante do aparelho. Anote o horário das tentativas e
meça o fim de “Aegis” até o bip com o mesmo microfone externo. Faça outra série
com ambos ouvindo e exporte dos dois aparelhos antes de fechar o app no
desktop. As entradas `activation_requested` e `suppressed` mostram quem
recebeu a concessão e quem também se candidatou. Use o horário para
correlacionar as tentativas e os intervalos monotônicos locais para calcular
os tempos.
