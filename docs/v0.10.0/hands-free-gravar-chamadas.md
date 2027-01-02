# Gravar chamadas (celular, Windows e Fedora)

Fica em Configurações, Áudio e voz, logo abaixo de "Teste com música". Serve para juntar, com o mesmo microfone que a escuta ouve, as chamadas "Aegis" que o detector perde, e fala que não é o nome, para treinar a palavra de novo. Nada começa sozinho.

## Como funciona

1. A tela avisa que grava o ambiente em volta, não só a voz.
2. A pessoa escolhe a situação (Perto, Longe, Outro cômodo, TV ligada, Chuveiro, Ventilador, Falando baixo, Com sono, Com pressa, Na rua, Outra), quem fala (Eu, Outro homem, Uma mulher), o que diz (a palavra Aegis, ou outras coisas) e quantas chamadas (10, 20, 30 ou 50; 20 é o padrão).
3. Um bloco dá 5 s para se preparar e depois repete: 2 s de espera, uma vibração curta de 0,2 s, 0,5 s descartados para o motor parar (a tela diz "Prepare-se"), 1 s de gravação ainda com "Prepare-se" e então "Agora", que só aparece com a gravação já rodando, mais 3 s para falar. São 6,5 s por chamada; 20 chamadas levam cerca de 2 min 15 s, e a tela mostra "cerca de 2 minutos e meio". Antes do bloco a tela explica a cadência em uma frase: falar com calma cerca de 1,5 s depois da vibração, quando aparecer "Agora"; longe da tela vale só a vibração. Não toca nenhum som, porque entraria na gravação. A tela mostra só texto e contagem.
4. Vai a janela inteira de 4 s (16 kHz mono, igual às outras amostras), sem corte automático: pelo menos 1 s de lead-in antes do "Agora" (a reação natural leva 0,2 a 0,7 s), a palavra e mais de 1 s depois. A origem segue `guided_call`; o servidor aceita até 4 s só nela. A revisão toca o trecho por um Blob URL, como a revisão de amostras, porque a política do app só permite `blob:` em mídia.
5. "Pausar" e "Continuar" valem a qualquer momento; o número de chamadas feitas e a sessão ficam guardados, então continuar não repete nem duplica nenhuma chamada. "Encerrar" esquece o bloco, mas mantém as gravações já feitas para revisão.
6. As gravações que esperam revisão ficam na pasta da coleta de amostras: desligar a coleta as apaga. Por isso "Amostras e coleta" mostra, enquanto houver alguma, quantas esperam e que seriam apagadas sem envio.

## Mesmo som que a escuta

O bloco abre `AudioSource.MIC`, 16 kHz, mono, sem cancelador de eco nem modo de chamada: o mesmo `openRecorder` da escuta (`MusicWay.MIC`, já usado no "Teste com música" como "Como a escuta é hoje"). Não usa o modo de chamada do teste com música, que apaga a voz. A escuta normal fica pausada durante o bloco (mesmo `manualAcquire`), então a Aegis não acorda no meio. O filtro de mídia externa da escuta só age com o celular tocando mídia e não entra aqui; uma TV ligada é som do ambiente e é gravada.

## Revisar e enviar

As gravações ficam em `wake-dataset-outbox/<geração>/<id>.keep` (mais um `.info` pequeno), no armazenamento privado do app, fora de cópia de segurança. O `.keep` não é fila de envio: a recuperação ao abrir o app o ignora, então fechar o app não perde nada e também não envia nada.

Em "Revisar e enviar" a pessoa ouve cada chamada, joga fora uma, um bloco ou tudo, e toca em "Enviar tudo". Só então os arquivos viram a fila normal de envio (WorkManager, rede obrigatória, nova tentativa com espera), com o mesmo consentimento de "Amostras e coleta" e a mesma cota de 100 MiB no celular e 1 GiB no servidor. Clipe com nível abaixo de -55 dB aparece como "quase sem som" (o microfone quase não ouviu nada).

Desligar a coleta em "Amostras e coleta" apaga a fila inteira do celular, inclusive o que espera revisão; é o mesmo que já acontece com as outras amostras.

## Servidor

Origem própria, `guided_call`, em `PUT /api/nodes/me/wake-samples/{id}` (sem tabela nova, sem migração). Campos novos e opcionais: `situation` (`near`, `far`, `other_room`, `tv_on`, `shower`, `fan`, `quiet_voice`, `sleepy`, `hurry`, `street`, `other`) e `speaker` (`me`, `other_man`, `woman`); `withCall` diz se é chamada ("Aegis") ou não. A validação exige os três, proíbe os campos de música e de ativação real, e aceita até 4 s de áudio nesta origem (as outras continuam em 2,2 s). A amostra entra já rotulada: `HumanLabel` é "correct" quando `withCall` é verdadeiro e "false_positive" quando não é, e já conta como revisada; assim não há rotulagem depois.

Servidor antigo com app novo: o servidor responde 400 à origem desconhecida. O app não descarta a gravação: mantém na fila, mostra "O servidor ainda não é a versão que recebe estas gravações" e tenta de novo depois. App antigo com servidor novo não muda.

## O que foi copiado de outros projetos

- Home Assistant, Wake Word Collective: apoiar o celular e andar pelo ambiente, falar só quando a tela avisa, um pedido por vez. Levado: pedido visual por chamada e várias posições e situações em vez de uma só. Fonte: https://www.home-assistant.io/blog/2024/10/24/wake-word-collective/
- Mozilla Common Voice: uma frase por vez, ouvir de novo e regravar antes de contribuir, confirmar que está gravando antes de falar. Levado: a revisão com "Ouvir" e "Jogar fora" antes de enviar e a contagem regressiva antes da janela. Fonte: https://commonvoice.mozilla.org/en/faq
- openWakeWord / microWakeWord: áudio real só complementa o sintético, vale quando o microfone, a distância e a pronúncia do usuário são específicos; formato PCM 16 bits, 16 kHz. Levado: o formato e a ênfase em ambientes reais (TV, chuveiro, rua). Fonte: https://github.com/dscripka/openWakeWord
- Não encontrei um protocolo publicado de gravação do openWakeWord ou do microWakeWord com distâncias e locutores; a lista de situações é nossa.

## O que não foi verificado

Ninguém aqui tem celular: nada disto rodou num aparelho. Testado só por testes de unidade (a lógica do bloco com microfone falso, o armazenamento, o servidor), por testes de contrato e por um teste de navegador com o lado nativo simulado. Falta confirmar num celular: se a vibração some do trecho gravado (o motor pode durar mais que 0,5 s em alguns aparelhos), se o Android deixa vibrar com o microfone aberto, se o bloco segue com a tela apagada (não segue: sair do app ou apagar a tela pausa, como no teste com música), se a janela de 4 s, sem corte, pega a palavra de quem reage devagar ou fala longe (a revisão existe para isso), e a reprodução na revisão.

## No computador (Windows e Fedora)

A mesma tela, as mesmas operações e o mesmo estado JSON do celular (`callRecord*` em `node_hands_free`). Muda só o que um computador não tem: não há vibração nem som, o pedido é só o "Prepare-se" e o "Agora" na tela, e os textos dizem "computador". A cadência é a mesma (5 s, depois 2 s + 0,5 s descartados + janela de 4 s por chamada, sem corte).

- **Microfone**: o mesmo caminho que o detector ouve, 16 kHz mono PCM16. Windows: `waveIn` (`windows_voice_audio::Input`). Fedora: `pw-record` (`linux_voice_audio::Input`). A escuta é pausada pelo mesmo `manualAcquire` durante o bloco e devolvida por `manualRelease` ao fim, também depois de erro, de tela fechada ou de microfone perdido (`Paused` solta na saída). Só essas duas peças são por plataforma; o resto está em `desktop_call_record.rs`.
- **Não precisa do detector**: grava com a escuta desligada e sem o modelo instalado, desde que o microfone esteja livre. A coleta precisa estar ligada ("Sincronizar amostras com meu servidor" em "Amostras e coleta"); no Fedora esse controle passou a existir, porque antes só o Windows tinha a fila de amostras.
- **Guardar e revisar**: as gravações ficam na fila de amostras (`wake-upload.sqlite3`, pasta privada do app) marcadas como "guardadas" (`ready=2`), que o envio ignora. Sobrevivem ao reinício, entram na cota de 100 MiB da fila, podem ser apagadas uma a uma, por bloco ou todas. O bloco pausado (sessão e quantas chamadas já foram) fica em `call-record.json` e continua depois de reiniciar. O nível abaixo de -55 dB aparece como "quase sem som".
- **Enviar**: só "Enviar tudo" (`callRecordSend`) muda `ready=2` para `ready=1`; daí em diante é a fila normal de envio, com o mesmo consentimento, origem `guided_call`, `situation`, `speaker` e `withCall`. O servidor não mudou: `PUT /api/nodes/me/wake-samples/{id}` não tem regra de plataforma (`modelSha256` é opcional e não é enviado aqui), então não precisou de teste novo.
- **Desligar a coleta** apaga o que espera revisão, com o mesmo aviso do celular em "Amostras e coleta".

Não verificado: nenhum microfone real foi usado no Windows nem no Fedora (só microfone falso nos testes); o lado Windows não compilou neste computador (faltam as ferramentas do MSVC); o Fedora não foi testado em um PipeWire real. Servidor antigo: o desktop marca a amostra como recusada (não há o estado "servidor antigo" do celular).
