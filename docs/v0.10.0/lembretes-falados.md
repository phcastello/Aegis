# Lembretes falados

Em **Configurações → Áudio e voz**, habilite **Anunciar lembretes neste
dispositivo**. A Aegis usa um dispositivo pareado que recebe lembretes, com o
app em primeiro plano e a saída de áudio audível. Ela
espera o encerramento de outras interações de voz e preserva rascunhos.

O primeiro dispositivo elegível que recebe a ocorrência anuncia e registra a
mensagem na conversa **Aegis**. O servidor registra essa escolha antes da
reprodução. Outras ocorrências muito próximas e falhas de reprodução ficam
cobertas pela entrega visual já existente. Os lembretes continuam chegando
pelas notificações nativas quando todos os dispositivos estão silenciosos,
bloqueados ou com o app em segundo plano.

Se o microfone já está autorizado, a Aegis abre uma janela curta para resposta
depois que o áudio termina. “Ok” reconhece a ocorrência. “Adiar” usa dez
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
