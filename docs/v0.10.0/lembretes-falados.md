# Lembretes falados

## Presença em casa

Em **Configurações → Dispositivos**, selecione **Usar como meu celular** no
Android que costuma acompanhar você. O aparelho já selecionado aparece como
**Meu celular para localização e Wi-Fi de casa**. Em **Áudio e voz → Redes Wi-Fi de casa**,
use **Adicionar Wi-Fi atual** para registrar cada rede doméstica. Em uma
rede mesh, repita em cada ponto de acesso. Você pode remover uma rede sem
alterar as demais. Use **Ajustar silêncio** na rede para escolher o início e
o fim no relógio local do Android, por exemplo **00:00–08:00**. A faixa
configurada vale para todos os pontos cadastrados com o mesmo SSID. O
padrão é **22:00–07:00**.
O Android exige localização
precisa para identificar esses pontos e permissão em segundo plano para
verificá-los com a tela bloqueada.

O cadastro e a confirmação funcionam quando o Android identifica a conexão
Wi-Fi ativa, inclusive com WireGuard no celular ou VPN site-to-site. O sinal
de que você está em casa vem do ponto de acesso Wi-Fi cadastrado. A Aegis lê
essa informação sob demanda e usa a rota de rede normal do aparelho.
[Transportes de rede no Android](https://developer.android.com/develop/connectivity/network-ops/reading-network-state#network-capabilities-and-link-properties)

Quando o celular recebe o lembrete, compara a rede atual com os pontos
cadastrados e aplica o horário daquela rede. O servidor recebe o resultado
associado à ocorrência, o horário de silêncio e os sinais de uso do celular. O celular guarda os horários,
os nomes e as identificações derivadas dos pontos cadastrados.
A evidência expira em segundos
e o celular conectado é usado como indício de presença. Se ficar em casa
sem você, o sinal pode dar uma indicação incorreta.
[Informações do Wi-Fi no Android](https://developer.android.com/reference/android/net/wifi/WifiInfo) ·
[Conexão e presença no Home Assistant](https://www.home-assistant.io/integrations/person/)

## Escolha do dispositivo

Habilite **Anunciar lembretes neste dispositivo** nos aparelhos que podem
falar. Ao confirmar o Wi-Fi de casa, o celular informa se a tela está
acesa, interativa e desbloqueada. Se você está na própria Aegis e interagiu
nos últimos 45 segundos, o Android também informa há quanto tempo. Em
outros aplicativos, o sinal disponível é a sessão desbloqueada com a
tela ligada, que também pode ocorrer se você deixar o celular sobre a mesa.
A consulta acontece quando chega um lembrete.
[Interação na Activity do Android](https://developer.android.com/reference/android/app/Activity#onUserInteraction()) ·
[Bloqueio de sessão no Android](https://developer.android.com/reference/android/app/KeyguardManager#isDeviceLocked()) ·
[Estados da tela no Android](https://developer.android.com/reference/android/view/Display#STATE_ON)

A Aegis aguarda pelo menos cinco segundos após a primeira confirmação de
casa para reunir os sinais dos aparelhos. Quando as duas interações têm
horários conhecidos, vale a mais recente. Eventos em aparelhos distintos
com até um segundo de diferença são ambíguos e deixam o aviso visual.
Quando o celular está em uso em outro app, um clique antigo no computador
ou um vídeo deixado tocando permite que o celular fale. Uma entrada no
computador até cinco segundos antes da observação da tela, ou mais recente,
indica uso atual. Com o celular bloqueado, um único computador reproduzindo
vídeo também pode indicar onde você está. Dois computadores apenas
reproduzindo mídia deixam a localização incerta.

Depois de identificar o aparelho, a Aegis verifica a saída de áudio.
No computador ela sempre precisa de um fone reconhecido ou confirmado.
No celular ela pode usar o alto-falante em casa, fora do horário de
silêncio. Se o aparelho identificado não puder falar, você recebe a
notificação visual. A seleção vale para aquela ocorrência.

No Android, a preferência **Anunciar lembretes neste dispositivo** vale
também em segundo plano. Ao abrir o aplicativo após a atualização, a Aegis
aproveita a escolha já salva. Para falar durante o uso de outro aplicativo,
ela inicia um serviço temporário de reprodução e pede foco de áudio.
Se o sistema impedir a reprodução ou se o celular estiver em Não Perturbe,
o lembrete continua disponível na notificação.
[Foco de áudio no Android](https://developer.android.com/media/optimize/audio-focus)

O computador considera entradas nos últimos 45 segundos de dia e 15
segundos durante o silêncio da rede. A mídia ativa também pode indicar uso.
O celular preserva o silêncio quando a fala pode atravessar o horário de
início da faixa.

No Windows e no Fedora, o Node recebe, verifica e reproduz o lembrete
enquanto o processo estiver rodando, inclusive com a janela minimizada ou
fechada pelo X. No Windows, a Aegis fica na bandeja. No Fedora, o X oculta a
janela quando **Lembretes falados** está ativado. Use o lançador para reabrir
a janela ou **Configurações → Sobre → Encerrar a Aegis** para encerrar o
processo.

No Windows, o lembrete usa o identificador fixo da saída privada. A
Aegis aceita fones reconhecidos pelo sistema e conexões P2 confirmadas pelo
teste abaixo. No Fedora, este caminho está disponível para
fones Bluetooth que o PipeWire e o WirePlumber expõem como destino próprio.
A saída analógica compartilhada no Fedora permite apenas o aviso visual.
O Android pode trocar a saída durante a fala e usa apenas a notificação
no horário de silêncio.
[Vinculação de áudio no Windows](https://learn.microsoft.com/en-us/windows/win32/coreaudio/getting-the-default-device-endpoint-for-stream-routing) ·
[Vinculação no WirePlumber](https://pipewire.pages.freedesktop.org/wireplumber/policies/linking.html) ·
[Roteamento no Android](https://developer.android.com/reference/android/media/AudioRouting#getPreferredDevice())

No Windows, em **Áudio e voz**, você pode testar um fone P2 que o driver
identifica como alto-falante. Use esse teste em uma porta dedicada ao fone.
Durante o som de teste, tire o plugue diretamente da porta do computador e
confira que o som para. Reconecte o mesmo fone e confirme o resultado. Em
um cabo com extensor ou splitter, o Windows detecta o plugue da porta do
computador. Se trocar o equipamento na outra ponta, revogue a confirmação
antes de fazer a troca. A opção depende
do driver informar uma única porta física de 3,5 mm para a saída selecionada,
detectar o plugue e notificar a desconexão durante o teste.

A confirmação vale para a conexão atual. Ela expira se o plugue sair
ou se a Aegis perder a continuidade da sessão, por exemplo após suspensão
ou reinício. O áudio usa o identificador da saída testada. A Aegis
revalida o destino no disparo e interrompe a reprodução se perder a rota.
Se o driver não confirmar a desconexão ou a mesma saída puder alimentar
caixas, o computador conserva a entrega visual.
[Detecção do plugue no Windows](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksjack-description2) ·
[Notificações da saída de áudio](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-immnotificationclient-ondevicestatechanged)

O aviso chega pelo canal de conexão já aberto e dispara a consulta de
atividade durante a janela do lembrete. Se a entrada já é recente, a
Aegis pode usar esse sinal e dispensar a consulta de mídia. Quando ela
precisa consultar mídia, lê o estado de reprodução oferecido pelo
Windows ou pelo MPRIS no Fedora GNOME. Streaming e arquivos locais podem
contar quando o navegador ou player informa que está reproduzindo nos
controles de mídia do sistema. O estado informa que a mídia está tocando,
inclusive se ela continuar em reprodução enquanto você se afastar.
O servidor recebe o resultado temporário, sem título, URL ou histórico.
As tentativas da mesma eleição reaproveitam o resultado e o aparelho
escolhido revalida antes de falar.
[Atividade local no Windows](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo) ·
[Atividade da sessão GNOME](https://mutter.gnome.org/meta/method.IdleMonitor.get_idletime.html) ·
[Estado de reprodução no Windows](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionplaybackinfo.playbackstatus?view=winrt-26100) ·
[Estado de reprodução via MPRIS](https://specifications.freedesktop.org/mpris/latest/Player_Interface.html#Property:PlaybackStatus) ·
[Controles de mídia do Firefox](https://support.mozilla.org/en-US/kb/control-audio-or-video-playback-your-keyboard)

Com o celular de referência apto a receber lembretes, a notificação visual
vai para ele. Se a presença estiver fora de casa ou desconhecida, essa é a
entrega. A reserva de fala é única e fica registrada na conversa **Aegis**
antes de tocar. Lembretes que vencem próximos uns dos outros e falhas na
reprodução continuam cobertos pela entrega visual. Para diagnosticar a
escolha depois, a reserva registra se ela se deveu a uma entrada recente
no computador ou na Aegis do celular, à sessão interativa do celular ou à
reprodução de mídia no computador.

Ao falar, a Aegis situa o lembrete antes de entregar o recado. A abertura
deve soar como parte da conversa e pode aproveitar a própria tarefa.
Para uma prova, por exemplo, “Passando pra te lembrar de revisar sistemas
distribuídos pra recuperação” já traz o motivo da fala e a ação. A escolha
das palavras pode variar entre lembretes. Se você ditar o recado, ela
preserva as palavras que você pediu. Se você pedir para ouvir apenas o
trecho ditado, a fala começa nele. [Princípios de conversa e variação do Google](https://developers.google.com/assistant/conversation-design/learn-about-conversation)

Nos lembretes criados pela conversa, a Aegis prepara a abertura junto com
o texto da tarefa. Para um lembrete antigo ou criado pela API sem essa
informação, ela tenta compor a abertura ao receber o primeiro pedido de voz.
Se essa tentativa falhar ou passar de três segundos, o recado original
segue para a síntese. Ao ouvir a mesma mensagem outra vez, a redação já
escolhida é reutilizada.

Antes de enviar texto ao F5, o backend escreve como ler identificadores
curtos e siglas conhecidas de tecnologia em português brasileiro. Por exemplo,
`HC1` vira “aga cê um”, com a sigla sintetizada junto com o restante da frase.
Em `HC-02`, a leitura é “agá cê zero dois”. Palavras como
*hardware*, *software* e *Steam* têm grafias de pronúncia próprias para a voz.
O histórico, os links e o código conservam o texto original. A mesma regra
atende conversas, notícias e lembretes em um único pedido de síntese.
[Pronúncia de hardware](https://dictionary.cambridge.org/pronunciation/english/hardware) · [Pronúncia de software](https://dictionary.cambridge.org/pronunciation/english/software) · [Pronúncia de Steam](https://dictionary.cambridge.org/pronunciation/english/steam)

Nos lembretes e nas conversas, o backend escreve os preços por extenso no
texto enviado ao F5 para que a voz leia tanto a moeda quanto a fração em
português. Assim, `R$ 19,90` soa como “dezenove reais e noventa centavos”
e `US$ 1.50` como “um dólar e cinquenta centavos”. A grafia original aparece
na conversa. [Nomes e símbolos de moedas em português no Unicode CLDR](https://github.com/unicode-org/cldr-json/blob/main/cldr-json/cldr-numbers-full/main/pt/currencies.json) · [Normalização de texto para síntese de voz no W3C](https://www.w3.org/TR/speech-synthesis/#S1.2)

Em preços de API, `US$ 0.005` vira “cinco milésimos de dólar”. Em aquisições,
`US$ 2 milhões` vira “dois milhões de dólares”. Por convenção, `$` junto a um
valor indica dólar americano e `¥` indica iene. Os qualificadores distinguem
`CA$`, `AU$` e `CN¥`. Se um único separador antes de três algarismos admite
duas leituras, prevalece a convenção da moeda, como em `R$ 1.250` e `US$ 1,250`.

Se o microfone já está autorizado e a Aegis está em primeiro plano, ela abre
uma janela curta para resposta depois que o áudio termina. “Ok” reconhece a ocorrência. “Adiar” usa dez
minutos e “me lembra daqui a quinze minutos” usa a duração informada. As ações
usam a revisão e a geração da ocorrência para preservar a série e evitar
alterações concorrentes. Outras falas ficam no campo de mensagem para revisão
e saem como resposta ao lembrete ouvido. Se a autorização do microfone não
puder ser confirmada, use o microfone normal da conversa.

No computador, se você ouvir o aviso com a janela oculta ou em outro
aplicativo, o microfone fica fechado. Ao abrir a conversa **Aegis** em até
45 segundos, você pode responder ao aviso na própria conversa, por texto
ou pelo microfone normal. Chamar a Aegis normalmente abre uma nova conversa.
No Windows, o anúncio reserva o áudio e suspende a escuta do wakeword
durante a reprodução. A escuta da resposta só começa depois do aviso.
O cancelamento de eco nas conversas por voz usa o áudio da própria Aegis
como referência. [Cancelamento de eco no Windows](../v0.8.0/windows-barge-in-signal.md)

A resposta imediata segue o anúncio que acabou de tocar, como em anúncios da
Siri. No Android a elegibilidade considera a política de interrupções, o
canal das notificações, o bloqueio e o volume. No Fedora, a verificação usa o
estado de notificações do GNOME e o volume do WirePlumber. No Windows, usa
o estado de notificações do Shell, a saída padrão e as sessões de Foco nas
versões compatíveis. Se o Shell indicar tela cheia ou ocupado, a fala exige
mídia em reprodução nos controles do Windows. Foco ativo e o estado explícito
de apresentação continuam impedindo a fala. O modo Não incomodar ativado
fora de uma sessão de Foco tem cobertura parcial.
[Resposta a anúncios da Siri](https://support.apple.com/en-ie/102536) ·
[Filtros de interrupção do Android](https://developer.android.com/reference/android/app/NotificationManager#getCurrentInterruptionFilter()) ·
[Notificações do GNOME](https://help.gnome.org/gnome-help/shell-notifications.html.en) ·
[Estado de notificações do Windows](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shqueryusernotificationstate) ·
[Sessões de Foco do Windows](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/focus-session)
