# Lembretes falados

## Presença em casa

Em **Configurações → Dispositivos**, selecione **Usar como meu celular** no
Android que costuma acompanhar você. Em **Áudio e voz → Redes Wi-Fi de casa**,
use **Adicionar Wi-Fi atual** para registrar cada rede doméstica. Em uma
rede mesh, repita em cada ponto de acesso. Você pode remover uma rede sem
alterar as demais. Use **Ajustar silêncio** na rede para escolher o início e
o fim no relógio local do Android, por exemplo **00:00–08:00**. A faixa
configurada vale para todos os pontos cadastrados com o mesmo SSID. O
padrão é **22:00–07:00**.
O Android exige localização
precisa para identificar esses pontos e permissão em segundo plano para
verificá-los com a tela bloqueada.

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
falar. A fala exige que o celular confirme o Wi-Fi de casa e que o
dispositivo de destino tenha recebido entrada local recente. Durante o dia,
a Aegis usa uma janela de 45 segundos e prefere o computador com interação
mais recente. O celular pode falar após um toque ou tecla na Aegis em
primeiro plano, se nenhum computador estiver apto. O futuro Node headless
terá de receber evidência de que você está acordado antes de falar.

Durante o horário de silêncio da rede, a janela de atividade é de 15
segundos. Só concorrem dispositivos capazes de tocar em uma saída
privada reconhecida e manter o áudio nela durante a reprodução. Entre os
aptos vence o que recebeu interação mais recente. Antes de entrar no
horário de silêncio, a Aegis já exige fone se a fala puder atravessar o
limite. Se o destino privado
indisponibilizar, o aviso visual continua no celular. A Aegis pode ficar atrás
de outro app no computador, desde que sua janela continue aberta.

No Windows, o áudio noturno usa o identificador fixo de uma saída que o
sistema reconhece como fone. No Fedora, este caminho está disponível para
fones Bluetooth que o PipeWire e o WirePlumber expõem como destino próprio.
A saída analógica compartilhada no Fedora e o Android usam o aviso visual à
noite. O Android pode trocar o destino de áudio durante a fala.
[Vinculação de áudio no Windows](https://learn.microsoft.com/en-us/windows/win32/coreaudio/getting-the-default-device-endpoint-for-stream-routing) ·
[Vinculação no WirePlumber](https://pipewire.pages.freedesktop.org/wireplumber/policies/linking.html) ·
[Roteamento no Android](https://developer.android.com/reference/android/media/AudioRouting#getPreferredDevice())

O aviso chega pelo canal de conexão já aberto e dispara a consulta de
atividade durante a janela do lembrete. No Windows, a Aegis lê o tempo
desde a última entrada da sessão local desbloqueada. No Fedora GNOME,
consulta a sessão, o bloqueio de tela e o tempo ocioso que o compositor
já mantém. O Mutter pode reiniciar o contador quando termina uma inibição
de ociosidade.
O servidor recebe apenas a idade informada pelo sistema. Um vídeo pode
continuar tocando com a pessoa longe do computador, então a reprodução
sozinha deixa o aviso no visual.
[Atividade local no Windows](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo) ·
[Atividade da sessão GNOME](https://mutter.gnome.org/meta/method.IdleMonitor.get_idletime.html) ·
[Reinício do contador no Mutter](https://github.com/GNOME/mutter/blob/48.0/src/backends/meta-idle-monitor.c#L202-L219)

Com o celular de referência apto a receber lembretes, a notificação visual
vai para ele. Se a presença estiver fora de casa ou desconhecida, essa é a
entrega. A reserva de fala é única e fica registrada na conversa **Aegis**
antes de tocar. Lembretes que vencem próximos uns dos outros e falhas na
reprodução continuam cobertos pela entrega visual.

Se o microfone já está autorizado e a Aegis está em primeiro plano, ela abre
uma janela curta para resposta depois que o áudio termina. “Ok” reconhece a ocorrência. “Adiar” usa dez
minutos e “me lembra daqui a quinze minutos” usa a duração informada. As ações
usam a revisão e a geração da ocorrência para preservar a série e evitar
alterações concorrentes. Outras falas ficam no campo de mensagem para revisão
e saem como resposta ao lembrete ouvido. Se a autorização do microfone não
puder ser confirmada, use o microfone normal da conversa.

A resposta imediata segue o anúncio que acabou de tocar, como em anúncios da
Siri. No Android a elegibilidade considera a política de interrupções, o
canal das notificações, o bloqueio e o volume. No Fedora, a verificação usa o
estado de notificações do GNOME e o volume do WirePlumber. No Windows, usa
o estado de notificações do Shell, a saída padrão e as sessões de Foco nas
versões compatíveis. O modo Não incomodar ativado fora de uma sessão de Foco
tem cobertura parcial. [Resposta a anúncios da Siri](https://support.apple.com/en-ie/102536) ·
[Filtros de interrupção do Android](https://developer.android.com/reference/android/app/NotificationManager#getCurrentInterruptionFilter()) ·
[Notificações do GNOME](https://help.gnome.org/gnome-help/shell-notifications.html.en) ·
[Estado de notificações do Windows](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shqueryusernotificationstate) ·
[Sessões de Foco do Windows](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/focus-session)
