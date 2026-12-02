# Lembretes falados

## Presença em casa

Em **Configurações → Dispositivos**, selecione **Usar como meu celular** no
Android que costuma acompanhar você. Em **Áudio e voz → Wi-Fi de casa**,
cadastre o ponto atual enquanto estiver em casa. Em uma rede mesh, cadastre
cada ponto enquanto estiver conectado a ele. O Android exige localização
precisa para identificar esses pontos e permissão em segundo plano para
verificá-los com a tela bloqueada.

Quando o celular recebe o lembrete, compara a rede atual com os pontos
cadastrados. O servidor recebe apenas o resultado associado à ocorrência.
O celular guarda apenas as identificações derivadas dos pontos cadastrados.
A evidência expira em segundos
e o celular conectado é usado como indício de presença. Se ficar em casa
sem você, o sinal pode dar uma indicação incorreta.
[Informações do Wi-Fi no Android](https://developer.android.com/reference/android/net/wifi/WifiInfo) ·
[Conexão e presença no Home Assistant](https://www.home-assistant.io/integrations/person/)

## Escolha do dispositivo

Habilite **Anunciar lembretes neste dispositivo** em cada aparelho que pode
falar. Com presença doméstica confirmada, a Aegis prefere o computador
elegível usado mais recentemente e usa a prioridade configurada para
desempatar. O computador precisa estar desbloqueado e ter recebido entrada
local recente. A janela da Aegis pode ficar atrás de outro aplicativo e deve
continuar aberta. A bandeja e a janela minimizada ficam no fluxo visual.
Quando nenhum computador está apto, o celular de referência pode falar se
estiver com a Aegis em primeiro plano. O futuro Node headless doméstico fica
previsto para assumir quando nenhum computador estiver em uso.
[Atividade local no Windows](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo) ·
[Atividade da sessão GNOME](https://github.com/GNOME/mutter/blob/main/data/dbus-interfaces/org.gnome.Mutter.IdleMonitor.xml)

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
