# Teste de eco (celular, v0.11.0, etapa 4, passo 1)

Mede, no seu celular, se o microfone separa a sua voz da voz dela enquanto ela fala. É a primeira coisa a saber antes de construir a conversa por voz em que ela ouve enquanto fala (o desenho está na etapa 4). Fica em Configurações, Áudio e voz, logo abaixo de "Teste com música". Só no celular, e só com a coleta de amostras ligada. Nada começa sozinho e o mãos livres de hoje não muda.

## O que você faz

São três jeitos, um de cada vez, na ordem da tela. Cada um leva cerca de 2 minutos, e o teste inteiro cerca de 6, fora o tempo de trocar de fone e ligar a TV.

1. **Alto-falante, cancelador do celular.** Sem fone. É o caminho que a conversa por voz usa hoje (modo de chamada e o cancelador do fabricante).
2. **Alto-falante, cancelador da Aegis.** Sem fone, no mesmo lugar e com o mesmo volume. O microfone é o da escuta, sem cancelador, e o cancelador da Aegis é julgado depois, pelo script (veja abaixo).
3. **Fone.**

Em cada jeito, depois de 3 segundos de "Prepare-se":

- **60 s só ela.** Ela lê um texto fixo com a própria voz. Você fica em silêncio. Serve para ver quanto da voz dela volta no microfone e se algo acusa você sem que você tenha falado.
- **12 frases suas por cima dela.** Ela continua lendo. A cada 3 segundos aparece uma frase na tela (“aham”, “nossa, que legal”, “para”, “não, é terça”, “e amanhã?” e mais algumas); você diz a frase por cima da voz dela, como falaria de verdade. Meio segundo antes de aparecer, a tela já avisa qual vem.
- **20 s com a TV.** Depois das frases a tela para e pede: ligue a TV, com o volume que você usa, e toque em "Continuar". Ela lê de novo e você fica em silêncio.

"Pausar" vale a qualquer momento. Ao continuar, volta ao começo da parte em que parou (os jeitos e as partes já gravados ficam). Sair do aplicativo ou apagar a tela pausa, como nas outras telas de gravação. Se você estiver de fone num jeito de alto-falante, ou sem fone no jeito do fone, a tela avisa e não grava (só o Android 13 ou mais novo sabe dizer isso; antes, a tela não confere). Pausar, sair da tela ou apagar a tela enquanto a voz dela ainda está sendo buscada no servidor também encerra o teste na hora: o download é cancelado e a escuta volta ao normal, sem esperar o limite de 120 s por parte.

## Como passa

Por jeito: **pelo menos 11 das 12 frases percebidas e no máximo 1 alarme falso nos 60 s** só com ela. É amostra pequena: serve para escolher o caminho, não para prometer porcentagem. A TV só é contada, para informação.

| Resultado | O que se constrói |
|---|---|
| Algum jeito de alto-falante passa | Modo completo com e sem fone |
| Só o fone passa | Completo com fone. No alto-falante, ela ouve nas pausas e o toque cala; a tela avisa que ali não é full duplex |
| Nem o fone passa | Para tudo e volta com o motivo |

## Revisar e enviar

As gravações ficam no armazenamento privado do app (a mesma pasta da coleta, fora de cópia de segurança) e não sobem sozinhas. Em "Revisar e enviar" você ouve cada uma (só o que o microfone pegou), joga fora o que saiu ruim e toca em "Enviar tudo". Só então entram na fila normal de envio, com o mesmo consentimento de "Amostras e coleta" e as mesmas cotas (100 MiB no celular, 1 GiB no servidor). Desligar a coleta apaga o que espera. A tela de "Gravar chamadas" nunca mostra, envia ou apaga estas gravações, e esta nunca mexe nas dela.

## O que cada gravação guarda

Para a análise não depender de lembrança:

- **maneira** (`echoWay`: `speaker_builtin`, `speaker_own` ou `headphones`), **parte** (`echoPart`: `alone`, `phrase` ou `tv`);
- para as frases, a **frase** (`phrase`, um código fechado) e o **momento** (`momentMs`: quando a frase apareceu dentro da gravação, 500 ms);
- o que o microfone ouviu (`wav`, 16 kHz, mono) e **a voz dela que tocou** (`referenceWav`, com o mesmo tamanho): a amostra *i* de cada uma é o mesmo instante, como foi mandado tocar. O que toca é a mesma sequência de amostras que é guardada, já em 16 kHz. O resto do atraso (saída do som, ar, entrada) é achado pela análise. A voz vai em 24 kHz do servidor e é trazida a 16 kHz no celular por interpolação linear;
- um grupo por jeito e sessão (`groupId`), para o script ler um jeito inteiro. Cada vez que um jeito começa (a primeira vez ou "Refazer") nasce uma sessão nova, e dela saem os identificadores das gravações: o servidor recusa um identificador que já tem (409), então repetir a sessão perderia a gravação. Continuar um jeito pausado mantém a sessão. O script já lê a última sessão de cada jeito, por isso um jeito refeito continua analisável.

Origem `echo_test`. Nada diz o que a TV passava nem o que você falou além do código da frase.

## O servidor

- **Voz dela.** `GET /api/nodes/me/echo-tests/reading/{alone|phrases|tv}` devolve o texto fixo lido pelo servidor de voz local (o mesmo da conversa, sem cobrança) em PCM de 24 kHz. Os textos ficam no servidor (`EchoTestReading`); o celular não pode pedir outra coisa. Fica na mesma fila de limite de pedidos das amostras (60 por minuto por aparelho).
- **Gravações.** O mesmo `PUT /api/nodes/me/wake-samples/{id}` das outras amostras, com a origem `echo_test`, os campos acima e a voz que tocou. Compatível: as outras origens não podem trazer nenhum desses campos, e os limites delas não mudam. As gravações do eco podem ter até 64 s e o pedido pode ter até 8 MiB (era 1 MiB), porque cada uma leva dois áudios. Sem mudança no banco: as amostras ficam em arquivos JSON, como as outras. Servidor antigo recusa os campos novos (400); o app marca o envio como recusado e as gravações não se perdem. A tela só diz "Tudo enviado" quando nada espera e nada foi recusado: uma gravação recusada pelo servidor ou pelo portão (400, 409, 413, 422) fica guardada no celular e a tela diz "O servidor recusou uma das gravações.", mesmo que outra gravação suba depois. Depois de "Enviar tudo" a tela pergunta ao celular a cada 3 s até o envio terminar.
- Na revisão de ativações do servidor as gravações do eco aparecem com a origem `echo_test` e sem rótulo, como qualquer amostra não revisada; não servem para treinar a palavra e não devem ser rotuladas.

## Ler os resultados

Depois do envio, copie os arquivos JSON do servidor para uma pasta **fora do repositório** (são gravações privadas) e rode:

```bash
python3 scripts/echo-test/analyze.py <pasta>
```

O script só usa a biblioteca padrão. Lê só as amostras `echo_test`, pega a última sessão de cada jeito e imprime, por jeito, as frases percebidas, os alarmes falsos nos 60 s, os sons da TV e a conclusão da tabela acima. Como decide:

1. acha o atraso e o ganho com que a voz dela volta no microfone (no trecho só dela);
2. no jeito "cancelador da Aegis", tira do microfone a voz dela atrasada e com o ganho achado: o mesmo modelo (atraso e ganho) do cancelador de `HandsFreeBargeInEcho`. Os outros dois jeitos são lidos como o celular entregou;
3. aprende no trecho só dela quanto sobra da voz dela e qual o nível do quarto; uma janela de 100 ms é "outra coisa" quando passa 10 dB do que a voz dela sozinha explica, e um som são duas janelas seguidas;
4. a frase é percebida quando um som chega depois do momento em que ela apareceu; o alarme falso é um som nos 60 s só com ela.

Teste do script, só com áudio sintético: `python3 -I scripts/echo-test/test_analyze.py` (cerca de 1 minuto e meio).

## Testes

- Servidor: `WakeDatasetTests` (rótulos, tamanhos, referência do mesmo tamanho, outras origens sem campos do eco) e `NodeEchoTestControllerTests` (só as três partes, erros da voz, tamanhos dos textos).
- Celular: `NodeHandsFreeEchoTestTest` (o cancelamento durante a busca da voz, a sessão nova ao refazer, o estado do envio, a sequência com microfone e voz falsos, a referência do mesmo instante, pausar, continuar, a TV que espera, as razões de parada, a reamostragem e o armazenamento separado do "Gravar chamadas").
- Aplicativo: `tests/echoTest.test.mjs`, `scripts/echo-test-contract.test.mjs` e `tests/echo-test-browser.mjs` (a tela em 320 e 360 px, com o lado nativo simulado).
- Rust: `echo_test_control` só deixa passar palavras fechadas (o teste compila, mas o módulo do celular não roda neste computador).

## O que não foi verificado

Ninguém aqui tem celular: nada disto rodou num aparelho nem com a voz real do servidor. Falta confirmar num celular: se o modo de chamada deixa a voz tocar alto no alto-falante com a saída de mídia (é como a conversa por voz toca hoje); se a voz sai na hora em que `play()` é chamado (a análise acha o resto do atraso, mas o início só é conhecido a cerca de 40 ms); se o tamanho dos textos dá mesmo 60, 36 e 20 segundos na voz dela (se o texto acabar antes, ela fica em silêncio no fim do trecho); se o Android deixa gravar com o microfone aberto e o som tocando nos três jeitos; a conferência de fone (só no Android 13 ou mais novo); o envio real (a fila de 60 pedidos por minuto e o tamanho de cerca de 5 MB por trecho longo); e os limiares do script (10 dB, 2 janelas), que foram ajustados só com áudio sintético e precisam ser olhados com gravações de verdade antes de decidir qualquer coisa.

## Fontes

O molde é o "Teste com música" e o "Gravar chamadas" (`docs/v0.10.0/hands-free-teste-com-musica.md` e `hands-free-gravar-chamadas.md`). O modelo de eco do script segue o cancelador que já existe no mãos livres. Não foi pesquisada nenhuma fonte externa nova: a etapa 4 já traz as referências da decisão.
