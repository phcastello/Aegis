# Lembretes falados

## Presença em casa

Em **Configurações → Dispositivos**, selecione **Usar como meu celular** no
Android que costuma acompanhar você. O aparelho já selecionado aparece como
**Meu celular para localização e Wi-Fi de casa**. Em **Lugares**, no grupo **Wi-Fi de casa**,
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
associado à ocorrência e se a fala exige fone. O celular guarda os horários,
os nomes e as identificações derivadas dos pontos cadastrados.
A evidência expira em segundos
e o celular conectado é usado como indício de presença. Se ficar em casa
sem você, o sinal pode dar uma indicação incorreta.
[Informações do Wi-Fi no Android](https://developer.android.com/reference/android/net/wifi/WifiInfo) ·
[Conexão e presença no Home Assistant](https://www.home-assistant.io/integrations/person/)

## Escolha do dispositivo

Habilite **Anunciar lembretes neste dispositivo** em cada aparelho que pode
falar. A fala exige que o celular confirme o Wi-Fi de casa. Em um
computador com sessão local desbloqueada, entrada recente ou mídia
tocando pode liberar o aviso. Isso inclui assistir a um vídeo sem mexer
no mouse. A entrada recente tem preferência quando vários computadores
estão aptos. Durante o dia, a janela da entrada é de 45 segundos e o
celular pode falar após um toque ou tecla na Aegis em primeiro plano se
nenhum computador estiver apto. O futuro Node headless terá de receber
um sinal compatível com sua forma de uso.

Durante o horário de silêncio da rede, a janela de entrada é de 15
segundos. A mídia ativa também conta e a saída deve ser um fone que
possa manter a fala em uma rota privada. Antes de entrar no
horário de silêncio, a Aegis já exige fone se a fala puder atravessar o
limite. Se o destino privado
indisponibilizar, o aviso visual continua no celular.

No Windows e no Fedora, o Node recebe, verifica e reproduz o lembrete
enquanto o processo estiver rodando, inclusive com a janela minimizada ou
fechada pelo X. No Windows, a Aegis fica na bandeja. No Fedora, o X oculta a
janela quando **Lembretes falados** está ativado. Use o lançador para reabrir
a janela ou **Configurações → Sobre → Encerrar a Aegis** para encerrar o
processo.

No Windows, o áudio noturno usa o identificador fixo da saída privada. A
Aegis aceita fones reconhecidos pelo sistema e conexões P2 confirmadas pelo
teste abaixo. No Fedora, este caminho está disponível para
fones Bluetooth que o PipeWire e o WirePlumber expõem como destino próprio.
A saída analógica compartilhada no Fedora e o Android usam o aviso visual à
noite. O Android pode trocar o destino de áudio durante a fala.
[Vinculação de áudio no Windows](https://learn.microsoft.com/en-us/windows/win32/coreaudio/getting-the-default-device-endpoint-for-stream-routing) ·
[Vinculação no WirePlumber](https://pipewire.pages.freedesktop.org/wireplumber/policies/linking.html) ·
[Roteamento no Android](https://developer.android.com/reference/android/media/AudioRouting#getPreferredDevice())

No Windows, em **Lembretes**, no bloco **Lembretes falados**, você pode testar um fone P2 que o driver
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
caixas, a entrega no horário de silêncio é visual.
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
reprodução continuam cobertos pela entrega visual.

Na fala, a Aegis vai direto ao texto do aviso. Quando cria um lembrete na
conversa, já formula uma frase breve, como “Pega o livro antes de sair”.
Se você ditar um texto específico, ela usa esse texto.

O backend ajusta a pronúncia de **Steam** para soar como “stím” no áudio.
A conversa e os lembretes guardam a grafia original. O alias entra no
pedido de síntese já existente, sem uma etapa adicional de geração.
[Pronúncia de Steam](https://dictionary.cambridge.org/pronunciation/english/steam)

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

## Quando um lembrete não fala

Em **Lembretes falados**, a linha de estado mostra por que o último lembrete
vencido não falou neste aparelho (por exemplo: o celular não confirmou que
você está em casa, a sessão está bloqueada, o modo não perturbe está ligado,
a saída está sem áudio ou o horário de silêncio pede um fone). O servidor
guarda só o último motivo de cada aparelho, em memória; ele some ao reiniciar.

**Testar agora** (computador e celular) faz as mesmas verificações do aparelho e fala
uma frase curta pelo caminho normal de reprodução, ou diz qual condição
falhou. A presença em casa só é conferida quando um lembrete vence.

Se a reprodução falhar depois da reserva do aviso, o motivo é registrado e a
reserva é liberada, então ela não segura a próxima tentativa por um minuto.
Nenhuma janela de atividade, regra de sessão bloqueada ou escolha do aparelho
mudou.

## O celular fala sem o app aberto

Com o celular em casa, fora do horário de silêncio e sem nenhum computador em
uso, o próprio celular fala o lembrete, com a tela apagada se o Android deixar,
e sem a Aegis aberta. A escolha continua no servidor: um computador em uso agora
vence, e o celular só entra depois que a eleição existente não acha computador.
Uma reserva, uma voz. Os limites dos computadores não mudaram.

O mesmo aviso do servidor (FCM de alta prioridade) já mostra a notificação,
dispara a observação do Wi-Fi de casa e, agora, inicia um serviço em primeiro
plano de mídia. O serviço espera a eleição (7 s depois do aviso), refaz as
verificações, pede a reserva, baixa a fala e toca, depois se encerra. A reserva
usa o pedido do celular com atividade zero, o que o põe depois de qualquer
computador em uso. O relatório de falha e a liberação da reserva são os mesmos.
Se a Aegis estiver aberta na tela, ela mesma faz a eleição, como antes.

Antes de qualquer som o celular confere: o interruptor **Lembretes falados**,
chamada ou toque em andamento, conversa por voz aberta, Não incomodar e o modo
do toque (silencioso e vibrar não falam). O áudio usa `USAGE_ALARM`, que ignora
o botão de silêncio, por isso essas verificações vêm antes. Cada motivo vira um
código registrado no servidor: `spoken_off`, `in_call`, `hands_free_open`,
`do_not_disturb`, `output_muted`, `background_blocked` (o Android recusou o
foco de áudio) e `playback_failed`. O horário de silêncio e a presença em casa
continuam vindo da observação do celular e da eleição (`private_audio_required`,
`phone_not_home`).

Caminhos, em ordem: (1) serviço em primeiro plano `mediaPlayback`, iniciado
pelo aviso de alta prioridade, com permissão de alarme exato declarada e áudio
`USAGE_ALARM`; (2) se o serviço não puder iniciar ou o foco for recusado, uma
notificação em tela cheia acende a tela, mostra só “Lembrete” (nunca o texto
privado) e fala de uma tela visível; (3) se isso também não for permitido, fica
a notificação visual de sempre e o motivo é registrado. A notificação em tela
cheia exige, no Android 14 ou mais novo, que o dono permita isso para a Aegis; o
aplicativo avisa com uma frase quando falta. Com o celular desbloqueado e em uso,
o Android mostra a notificação no alto em vez de abrir a tela, e a fala começa
ao tocar nela.

O interruptor e **Testar agora** do celular ficam no Android, em
`SharedPreferences`, para funcionarem sem a janela. **Testar agora** usa as
mesmas verificações e a mesma reprodução. A presença em casa só é conferida
quando um lembrete vence.

Permissões acrescentadas: `FOREGROUND_SERVICE_MEDIA_PLAYBACK`, `USE_EXACT_ALARM`
(`SCHEDULE_EXACT_ALARM` até o Android 12L) e `USE_FULL_SCREEN_INTENT`.
[Áudio em segundo plano no Android 17](https://developer.android.com/about/versions/17/changes/bg-audio) ·
[Início de serviço em primeiro plano em segundo plano](https://developer.android.com/develop/background-work/services/fgs/restrictions-bg-start)

O que só um celular real prova: o serviço iniciar a partir do FCM e falar com a
tela apagada no Android 17, o foco de áudio com `USAGE_ALARM` sem a exceção de
while-in-use, o comportamento da tela cheia com o aparelho bloqueado, o Não
incomodar e o modo silencioso reais, e se uma chamada ou conversa por voz abre
mesmo as verificações.
