# Latência da voz: como a Aegis pode começar a falar em 2,5 a 3 segundos

Estudo de 16/12/2026. Só leitura e medição: nada neste documento foi alterado no produto.

> **Atualização do mesmo dia.** As seções 1 a 11 são o estudo original. A seção 12 corrige a parte da voz (o motor em produção é outro) e registra o que já foi implementado e medido. Onde elas divergem, vale a seção 12.

O tempo estudado é um só: **do instante em que você para de falar até o primeiro som da resposta**.

## 1. Resposta curta

- **Hoje, no celular, no melhor caminho, a conta dá cerca de 6 segundos.** É uma soma de etapas medidas em dias diferentes, não uma medição única.
- **Com as mudanças que eu recomendo, a conta chega a 3,4 a 3,7 segundos.**
- **Para 3 segundos falta ainda meio segundo que ninguém sabe explicar.** Ele fica entre o áudio chegar ao celular e o som sair. Só uma medição diz se dá para tirar (seção 7).
- **Para 2,5 segundos é preciso uma decisão a mais**, e todas as opções são suas (seção 6).
- **Três mudanças respondem por quase todo o ganho:**
  1. A voz. Do pedido de voz até o som sair passam 2,9 s: é a maior fatia. Só o servidor de voz leva 1,6 a 1,7 s para soltar o primeiro som.
  2. Um modelo mais rápido só para a voz. O atual leva cerca de 2,1 s até a primeira frase. O Haiku leva cerca de 0,9 s.
  3. O celular preparar a saída de som enquanto espera, e não depois que o áudio chega.
- **Sem mexer no servidor de voz, o piso fica perto de 4,5 segundos**, mesmo com o modelo mais rápido.
- O código do servidor da Aegis em si não é o problema: o tempo próprio dele é de 3 a 7 milésimos de segundo.

## 2. Onde o tempo vai hoje

Celular Android, pergunta simples, sem ferramenta, melhor caminho.

| Etapa | Tempo | Como eu sei |
|---|---|---|
| Esperar você terminar de falar | 0,86 s | Medido no celular, 26 turnos |
| Transcrever a fala (em tempo real) | 0,26 s | Medido no celular, 10 turnos |
| Modelo decidir e escrever a primeira frase | 2,06 s | Medido por mim no servidor, 12 pedidos, modelo atual |
| Servidor de voz entregar o primeiro byte | 1,71 s | Medido no celular, 23 turnos |
| Do primeiro byte até o som útil ir para a saída | 1,15 s | Medido no celular (2,86 s − 1,71 s, médias de turnos diferentes) |
| **Total** | **cerca de 6,0 s** | Soma. Não é uma medição de ponta a ponta |

Duas observações sobre a tabela:

- "Som útil" é uma marca do aplicativo: a primeira amostra de áudio acima de um volume mínimo. Não é som medido na caixa.
- Falta na soma a rede entre o celular e o servidor no pedido ao modelo. Ninguém mediu. Em rede boa é pequena.

O que piora esse número:

| Situação | Custo extra | Como eu sei |
|---|---|---|
| A transcrição cai para o modo "em lote" | +1,4 s | Medido: 1,71 s em lote contra 0,26 s em tempo real |
| Mais de 5 minutos sem falar com ela | +1,0 s | Medido por mim: 3,1 s contra 2,1 s (2 amostras) |
| A resposta precisa de ferramenta (lembrete, agenda, pesquisa) | uma rodada de modelo a mais por ferramenta | Lido no código; não medi |
| Computador em vez de celular | cerca de +2 s | Lido no código; nunca foi medido |

Sobre cada linha:

- **Transcrição em lote.** É quando o áudio inteiro é enviado só depois que você termina. Em dezembro, 12 turnos mediram transcrição em lote e 10 em tempo real. Ruído constante no ambiente é uma das causas do lote, mas o motivo de cada turno não foi registrado.
- **Mais de 5 minutos parada.** O provedor guarda por 5 minutos a parte fixa do pedido (ferramentas e identidade), para o modelo não reler tudo. Isso se chama cache. Passado esse tempo, o pedido seguinte relê tudo e demora mais.
- **Computador.** Ele espera 1,4 s de silêncio para fechar a fala (o celular espera 0,8 s) e só tem transcrição em lote.
- **A média de 11,3 s** que está no registro de 15/12 é da época da OpenAI. Lá o modelo sozinho levava 4,6 s em média. Desde a troca para a Anthropic ninguém mediu o caminho inteiro num aparelho.

## 3. A conta da meta

Para caber em 3 segundos, cada etapa teria este orçamento. É uma meta, não uma previsão.

| Etapa | Hoje | Orçamento | Diferença |
|---|---|---|---|
| Esperar o fim da fala | 0,86 s | 0,86 s | nenhuma (regra sua, não mexo) |
| Transcrição | 0,26 s | 0,26 s | nenhuma, desde que fique sempre em tempo real |
| Modelo até a primeira frase | 2,06 s | 0,9 s | −1,2 s |
| Voz: do pedido até o som na saída | 2,86 s | 0,9 s | −2,0 s |
| **Total** | **6,0 s** | **2,9 s** | **−3,1 s** |

Dois terços do corte teriam que vir da voz. Um terço, do modelo.

Referência de mercado: um relato público com medições (36 turnos) chegou a 1,4 s de mediana, com 0,55 s de fim de fala, 0,57 s de modelo e 0,24 s de voz. A Aegis perde nessa comparação em dois pontos: voz (1,7 s contra 0,24 s) e modelo (2,1 s contra 0,57 s).

## 4. O que dá para fazer, do maior ganho para o menor

### 4.1 Voz sintetizada: ganho estimado de 1,2 a 1,5 s

> Esta seção analisa o servidor de voz antigo (`aegis-tts`), que não é o que está em produção. Veja a seção 12.1.

**Por que demora 1,6 s.** Li o código do servidor de voz (`aegis-tts`). Ele só solta o primeiro pedaço de som depois de ter gerado **1,75 s de voz**. Ele faz isso para tratar o timbre (a "AegisVoice") com contexto suficiente e cortar num ponto silencioso. O servidor gera voz cerca de 1,6 vez mais rápido que o tempo real, com 0,3 s de partida.

Conta minha, a partir das 6 medições que estão no próprio repositório do servidor de voz:

| Parte | Tempo estimado |
|---|---|
| Partida do pedido | 0,3 s |
| Gerar 1,75 s de voz | 1,1 s |
| Tratar o timbre do primeiro pedaço | 0,2 s |
| **Primeiro som sai** | **1,6 s** (medido: 1,62 s, 6 chamadas) |

A divisão acima é estimativa. O total é medido.

**Opções, todas no servidor de voz, mantendo a mesma voz:**

| Opção | Primeiro som estimado | Ganho | Custo ou risco |
|---|---|---|---|
| A. Usar a variante `initial-quiet-900ms-v1` | 1,25 s | 0,35 s | Ela existe só num ramo de teste do repositório do servidor de voz. Não está instalada e nunca foi ouvida. Precisa montar, instalar e ouvir. Só age quando há uma pausa natural perto de 0,9 s; senão vale o comportamento atual |
| B. A resposta abrir com 2 ou 3 palavras ("Claro.", "São nove e quinze.") | 1,0 a 1,2 s | 0,4 a 0,6 s | Uma frase com menos de 1,75 s de voz sai assim que termina. Seis palavras já passam disso: a frase de teste do servidor tem 6 palavras e deu 3 s de voz. Depois da abertura pode ficar uma pausa de cerca de meio segundo, porque a frase seguinte passa pela mesma espera |
| C. Baixar a espera para cerca de 0,5 s de voz | 0,7 s | 0,9 s | O timbre do começo pode soar diferente e pode haver emenda audível. Precisa do seu ouvido |
| D. Mandar o primeiro pedaço sem tratamento de timbre | 0,35 s | 1,25 s | O primeiro segundo sairia com outra voz. Não recomendo |

Todos os tempos da coluna "estimado" são conta, não medição. As opções não se somam: valem uma de cada vez.

**Opção fora do servidor atual: trocar o motor de voz.** Serviços pagos de voz em tempo real anunciam primeiro som em 0,10 a 0,15 s e aceitam português do Brasil. Motores locais leves (Piper) também são rápidos, com qualidade menor. Nos dois casos **a voz muda**. Só faz sentido se você aceitar perder a voz atual ou recriá-la em outro lugar.

**O trecho depois do primeiro byte: 1,15 s.** Depois que o primeiro byte chega ao celular, passam em média mais 0,87 s até a primeira amostra acima do volume mínimo, e mais 0,28 s até ela ser entregue à saída de som.

- **Parte conhecida:** o celular só prepara a saída de som (modo de chamada, cancelamento de eco, escuta de interrupção) **depois** que o primeiro áudio chega. Um turno medido mostrou 0,6 s nisso; o registro fala em 0,25 a 0,97 s. O código tem esperas de até 0,15 s por checagem, até 0,75 s pela escuta de interrupção e 0,16 s de reserva antes de tocar.
- **Parte sem explicação:** o resto, cerca de meio segundo. Pode ser silêncio no começo da voz gerada, que o servidor de voz não corta. As 6 medições do servidor mostram som já no primeiro bloco enviado, o que torna essa causa menos provável, mas não a descarta. Pode ser também espera dentro do aplicativo.

**Mudança no aplicativo:** preparar a saída de som assim que você termina de falar, em paralelo com a transcrição e o modelo. Ganho estimado de 0,3 a 0,6 s. Risco: o modo de áudio muda mais cedo, o que altera a janela de interrupção e pode causar um estalo. Precisa de teste no aparelho.

O ganho do título soma a opção C (0,9 s) com essa mudança no aplicativo (0,3 a 0,6 s). Se a parte sem explicação também sair, passa de 1,5 s.

### 4.2 Modelo: ganho de até 1,1 s

Medi daqui do servidor, com a sua chave, o pedido de voz real (mesmas ferramentas, mesma identidade, cache quente). Tempo até a primeira frase pronta para virar voz:

| Configuração | Pedidos | Mediana | Faixa |
|---|---|---|---|
| Sonnet 5.5, esforço baixo (hoje) | 12 | 2,06 s | 1,80 a 3,12 s |
| Sonnet 5.5, só com as ferramentas de voz | 6 | 1,68 s | 1,22 a 2,07 s |
| Sonnet 5.5, só com as ferramentas de voz e instrução de falar direto | 6 | 2,18 s | 1,21 a 2,48 s |
| Sonnet 5.5, pedindo primeira frase de até 8 palavras | 5 | 1,88 s | 1,77 a 2,02 s |
| Haiku 5.5 | 12 | 0,93 s | 0,77 a 1,88 s |
| Haiku 5.5, com instrução de falar direto | 6 | 0,82 s | 0,67 a 1,79 s |

O que isso diz:

- **Haiku na voz corta 1,1 s.** É a única mudança de modelo com ganho claro. Pelos preços publicados, o pedido de voz também fica cerca de 15 vezes mais barato. **Não avaliei a qualidade das respostas nem o acerto no uso de ferramentas.** Medi só velocidade. Dá para usar Haiku só na voz e manter o Sonnet no texto.
- **Menos ferramentas no pedido de voz: ganho incerto, entre 0 e 0,4 s.** Em 6 pedidos caiu 0,4 s. Em outros 6, com a instrução de falar direto, não caiu. Hoje as 54 ferramentas vão em todo pedido. O custo de reduzir é a voz perder acesso direto a parte delas, ou precisar de um segundo passo.
- **Pedir primeira frase de até 8 palavras: 0,2 s, com pouca amostra.** Em 1 dos 6 pedidos o modelo não produziu nenhuma frase; teria que ser tratado antes de valer. Para ajudar também na voz, a abertura teria que ter 2 ou 3 palavras (opção B da seção 4.1), o que eu não testei.
- **Soltar o primeiro trecho na primeira vírgula.** No Sonnet costumam passar 0,5 a 1,1 s entre o primeiro texto e a primeira frase completa. Parte é texto que ninguém ouve, parte é esperar a frase terminar. Cortar antes é uma opção que não testei.
- **Cache de 1 hora** não acelera o caminho normal. Ele evita o segundo a mais quando você fala com ela depois de 5 a 60 minutos parada.
- **Pré-aquecer ao ouvir "Aegis".** Enquanto você ainda fala, o servidor pode abrir a conexão com o modelo e renovar o cache com um pedido vazio. Tira o custo de conexão nova e de cache vencido. É um pedido por ativação, não um batimento periódico, mas fica perto da regra "sem sondas novas": decisão sua.

O que testei e **não funcionou**:

- Mandar o modelo "falar direto, sem texto antes": sem ganho mensurável no Sonnet (2,21 s contra 2,06 s).
- Obrigar o modelo a chamar a ferramenta de fala: o Sonnet 5.5 recusa esse modo (erro 400). No Haiku é aceito e não muda o tempo (0,87 s).
- Modo rápido da Anthropic: não existe para Sonnet nem para Haiku.

Observação: antes de falar, o modelo quase sempre escreve um texto que ninguém ouve, decidindo se a fala era para ela. Tirar esse texto por instrução não deu ganho mensurável.

### 4.3 Transcrição: ganho de 1,4 s nos turnos que hoje caem no lote

- **Celular:** manter a transcrição em tempo real também com ruído constante no ambiente. Hoje o código a desliga nesse caso, porque o modo em tempo real não consegue "desenviar" áudio já transmitido. Precisa de uma decisão de desenho.
- **Computador:** não existe transcrição em tempo real. Criar esse caminho tira cerca de 1,4 s. Baixar a espera de silêncio de 1,4 s para 0,8 s (igual ao celular) tira mais 0,6 s, mas isso é regra de fim de fala: decisão sua.

### 4.4 Começar antes de você terminar: ganho de 0,2 a 0,5 s

Os 0,8 s de silêncio que fecham a fala são tempo parado. Dá para começar o modelo com a transcrição parcial depois de uns 0,3 s de silêncio e **descartar** se você continuar falando. A fala só fecha na regra de sempre; nada é dito antes.

- Ganho publicado por quem faz isso: 0,15 a 0,25 s, com 50% a 70% mais chamadas de modelo. O teto teórico aqui é 0,5 s (começar aos 0,3 s de silêncio em vez de aos 0,8 s).
- O código hoje proíbe usar texto parcial como comando. Seria uma mudança de desenho.
- Encosta na regra de fim de fala. Decisão sua.

### 4.5 O que não vale o esforço

- **Banco de dados e código do servidor da Aegis.** Há gravações e leituras em série antes da primeira frase sair, mas tudo somado mede 3 a 7 milésimos de segundo.
- **Checagens de identidade repetidas no celular e no computador, cópias de áudio, troca de linha de execução.** Existem, ninguém mediu, e pelo código são pequenas. Só mexeria depois de medir.

## 5. Quatro cenários

Celular, pergunta simples, melhor caminho. Só a primeira linha vem de medições; as outras são conta. Cada cenário inclui o anterior.

| Cenário | O que muda | Total estimado |
|---|---|---|
| Hoje | nada | 6,0 s |
| 1. Só o aplicativo | O celular prepara a saída de som antes (−0,3 a −0,6 s) | 5,4 a 5,7 s |
| 2. + Haiku na voz | Modelo de 2,06 s para 0,93 s | 4,3 a 4,6 s |
| 3. + servidor de voz soltando o som em 0,7 s | Opção C da seção 4.1 (−0,9 s) | 3,4 a 3,7 s |
| 4. + a parte sem explicação resolvida | Depende de uma medição. Pode não ser possível | cerca de 3,1 s |

Conta do cenário 3: 0,86 (fim de fala) + 0,26 (transcrição) + 0,93 (modelo) + 0,8 (voz, com a rede) + 0,55 a 0,85 (celular) = 3,4 a 3,7 s.

No cenário 4, o trecho do celular cairia para cerca de 0,3 s.

Se preferir manter o Sonnet, some 0,8 a 1,1 s aos cenários 2, 3 e 4.

## 6. Para chegar a 2,5 s

O cenário 4, o melhor, para perto de 3,1 s. Para descer mais meio segundo existem três caminhos, e os três são decisões suas:

1. **Começar o modelo antes do fim da fala** (seção 4.4): −0,2 s pelo que é publicado, até −0,5 s no teto teórico.
2. **Baixar o silêncio de fim de fala** de 0,8 s para 0,5 s: −0,3 s. Mais cortes no meio da frase.
3. **Trocar o motor de voz** por um que solte som em 0,15 s: cerca de −0,6 s. A voz muda.

Só o terceiro dá o meio segundo inteiro sozinho. Os dois primeiros juntos também dão.

## 7. O que falta medir

Nenhum destes pontos dá para medir daqui sem a sua permissão ou sem o aparelho.

| Dúvida | Como resolver |
|---|---|
| Quanto do 1,6 s do servidor de voz é partida, geração e tratamento | Ligar `AEGIS_TTS_PROFILE_LATENCY=1` no servidor de voz e fazer algumas chamadas. O código já grava cada parte |
| Quanto silêncio existe no começo da voz gerada | A mesma medição acima |
| O que preenche o 1,15 s depois do primeiro byte no celular | Exportar uma sessão de voz da versão atual e ler as marcas de reprodução |
| Tempo real de ponta a ponta com a Anthropic | Uma sessão de voz no celular com a versão atual, exportada |
| Tempo do computador | Nunca exportado. Uma sessão no Fedora com a versão atual |
| Qualidade do Haiku nas respostas por voz | Comparação com perguntas reais nos dois modelos |

## 8. Ordem que eu recomendo

1. **Medir o servidor de voz e exportar uma sessão do celular** (seção 7). Custa minutos e decide qual opção da seção 4.1 vale e se o cenário 4 existe.
2. **Celular preparar a saída de som antes.** Só código do aplicativo. Sai numa versão de teste para você experimentar.
3. **Comparar Haiku e Sonnet na voz** com perguntas reais, e você decide o modelo.
4. **Baixar a espera do servidor de voz** (opções A ou C), ouvindo o resultado.
5. **Transcrição em tempo real sempre** no celular e no computador.
6. **Abertura curta ou corte na primeira vírgula**, se a medição do passo 1 mostrar que ainda compensa.
7. Só então, se ainda faltar, as decisões da seção 6.

## 9. Decisões que são suas

Nada abaixo foi feito. Cada item espera um sim ou um não.

1. Posso chamar o servidor de voz direto daqui (rede interna, cerca de 10 frases curtas, sem custo) para medir o primeiro som?
2. Posso montar a comparação Haiku contra Sonnet na voz? Custo estimado abaixo de US$ 1 na sua chave.
3. Quer o cache de 1 hora? (pergunta já feita antes)
4. Quer o pré-aquecimento ao ouvir "Aegis"?
5. Aceita testar a saída de som do celular preparada antes, numa versão de teste?
6. Aceita mexer na espera do servidor de voz (opções A ou C)? A instalação é no servidor de voz, a que eu não tenho acesso.
7. Começar o modelo antes do fim da fala: sim ou não?

## 10. Limites deste estudo

- Nenhum aparelho foi usado. Nada do que acontece no celular, no computador ou na caixa de som foi medido agora; os números do celular são das suas sessões de 02 a 15/12, na versão `0.10.0-unstable.18`, ainda com a OpenAI.
- As etapas do celular não são do mesmo conjunto de turnos. Somar médias dá uma boa ordem de grandeza, não um total exato.
- As minhas medições do modelo usaram perguntas simples, sem ferramenta, a partir do servidor. Elas não incluem a rede do celular, e as somas deste documento também não.
- Não chamei o servidor de voz. O que sei dele vem do código (versão `d3b4c07`, ramo `perf/v0.8.0-first-audio-latency` do repositório) e das 6 medições que você já tinha gravado lá. O próprio repositório avisa que a versão instalada no servidor não foi conferida.
- Os tempos marcados como "estimado" são conta feita com esses números, não medição.
- Uma revisão independente conferiu os números deste documento contra as fontes e apontou seis erros na primeira versão, todos corrigidos aqui. O texto corrigido não passou por uma segunda revisão.
- As medições do modelo custaram cerca de US$ 0,15 a 0,30 na sua chave da Anthropic; a segunda rodada (seção 11), cerca de US$ 0,15 a mais. A seção 11 não passou pela revisão independente.

## 11. Segunda rodada: decisão em paralelo e resposta em texto direto

Medido em 16/12, depois da primeira versão deste documento, a partir de três ideias suas: separar a decisão "era comigo?" da resposta, usar chamadas em paralelo e manter o áudio aberto a conversa inteira. Restrição dada por você: não mudar a voz nem a inteligência do modelo.

**Como é hoje.** Uma única chamada ao modelo decide se a fala era para a Aegis e escreve a resposta. Antes da primeira frase ela escreve um texto de decisão e abre uma ferramenta de fala.

**O que medi.** O mesmo Sonnet 5.5, mesmo esforço, respondendo em texto corrido, sem a ferramenta de fala e sem decidir nada:

| Configuração | Pedidos | Primeira frase pronta (mediana) | Faixa |
|---|---|---|---|
| Hoje (decisão e resposta juntas) | 12 | 2,06 s | 1,80 a 3,12 s |
| Texto direto, com as ferramentas normais | 6 | 1,23 s | 0,95 a 1,62 s |
| Texto direto, sem ferramentas na primeira rodada | 6 | 1,01 s | 0,66 a 1,28 s |

A decisão "era comigo?" numa chamada própria, minúscula, em paralelo:

| Modelo da decisão | Pedidos | Mediana | Faixa | Acertos no meu teste |
|---|---|---|---|---|
| Sonnet 5.5 | 7 | 0,60 s | 0,56 a 1,37 s | 8 de 8 |
| Haiku 5.5 | 7 | 0,49 s | 0,47 a 0,51 s | 8 de 8 |

O que isso diz:

- **Ganho de 0,8 a 1,0 s sem trocar de modelo.** A decisão termina antes de a primeira frase existir, então nada é sintetizado nem falado quando a fala não era para ela.
- A decisão pode ficar no próprio Sonnet: a diferença para o Haiku é 0,1 s e ela não está no caminho crítico.
- **Limites da medição:** 6 pedidos por configuração; o pedido em texto direto não levou o bloco de instruções de voz que o pedido real leva, então o número real deve ser um pouco maior; os 8 acertos são um teste de sanidade, não uma avaliação. Hoje a decisão vê o contexto inteiro; a chamada pequena vê só as últimas falas. Isso precisa de avaliação com exemplos reais antes de valer.
- A ferramenta de fala de hoje também diz se a Aegis espera resposta ("continuar ouvindo" ou "fechar"). No desenho novo essa informação precisa de outro caminho. Ela só é usada no fim da resposta, fora do tempo até o primeiro som.

**Áudio aberto a conversa inteira (full-duplex).** Hoje o celular abre a saída de som, o cancelamento de eco e a escuta de interrupção a cada resposta, depois que o áudio chega. Mantê-los abertos da ativação até o fim da conversa tira essa preparação do caminho: é a mudança da seção 4.1 levada ao fim, com o mesmo ganho estimado (0,3 a 0,6 s). Não encurta modelo nem voz. Custos a testar no aparelho: o modo de chamada fica ativo a conversa toda (afeta outro áudio tocando no celular), a transcrição passa a ouvir pelo microfone tratado e a bateria gasta mais durante a conversa.

**O chão sem mudar a voz nem o modelo.** Só a primeira linha é medida; o resto é conta.

| Passo | Ganho | Total estimado |
|---|---|---|
| Hoje | | 6,0 s |
| 1. Decisão em paralelo e resposta em texto direto | −0,8 s (medido no modelo) | 5,2 s |
| 2. Áudio aberto a conversa inteira | −0,3 a −0,6 s | 4,6 a 4,9 s |
| 3. Começar o modelo durante o silêncio de fim de fala e descartar se você continuar | −0,5 a −0,75 s | 3,9 a 4,4 s |
| 4. Primeira rodada sem as 54 ferramentas | −0,2 s (medido no modelo) | 3,6 a 4,2 s |
| 5. O meio segundo sem explicação no celular, se a medição mostrar que sai | −0,25 a −0,55 s | 3,4 a 3,6 s |

Quando a resposta abre com até 3 palavras, o servidor de voz solta o som mais cedo e o total cai mais 0,5 s: cerca de 2,9 a 3,1 s.

Nesse ponto o que sobra é: 0,4 a 0,6 s de fim de fala, 1,0 s de modelo, 1,7 s de servidor de voz e 0,3 s de celular. O servidor de voz passa a ser metade do tempo. Sem mexer nele, o único jeito de ir abaixo disso é tocar uma abertura curta já gravada na voz dela ("Certo.") enquanto a resposta é gerada: o primeiro som cairia para cerca de 1,3 s, com o custo de soar repetitivo.

No servidor de voz, o que não muda a voz: máquina mais rápida (a espera de 1,1 s é proporcional à velocidade de geração), medir e reduzir a partida (0,3 s) e o tratamento (0,2 s), e o servidor da Aegis pedir a voz direto quando a frase existe, sem esperar o celular pedir.

## 12. Terceira rodada: o que foi feito e medido (16/12/2026)

Esta seção corrige um erro das anteriores e registra o que já está implementado.

### 12.1 Correção: o motor de voz em produção é outro

As seções 1, 4.1, 5 e 11 descrevem o servidor de voz antigo (`aegis-tts`, que espera gerar 1,75 s de voz antes de soltar o primeiro som). **Esse não é o motor que fala com você hoje.** O servidor 47 roda o F5-TTS (`aegis-f5-production`). Os números de voz daquelas seções não valem para a produção. O que vale:

- O F5 levava **1,40 s fixos** até o primeiro som, qualquer que fosse o tamanho da frase. Não há espera de 1,75 s.
- A causa era o custo de coordenar, em Python, cerca de 108 mil operações pequenas por síntese. A placa de vídeo ficava ociosa a maior parte do tempo.

### 12.2 Voz: de 1,40 s para 0,70 a 1,2 s, sem trocar a voz

Feito no servidor 47 e já em produção. O modelo, os pesos, a semente e o número de passos são os mesmos. Mudou só a forma de executar: os 22 blocos do modelo passaram a ser compilados (`torch.compile`) na partida do serviço.

| Tamanho da frase | Primeiro som, antes | Primeiro som, agora |
|---|---|---|
| 1 a 5 palavras | 1,40 s | 0,70 a 0,80 s |
| 9 a 10 palavras | 1,40 s | 0,94 s |
| 18 a 41 palavras | 1,40 s | 1,10 a 1,19 s |

- **O som não é idêntico byte a byte.** A diferença medida entre o áudio antigo e o novo é de 0,2 a 1,1 dB, a mesma ordem do ruído de arredondamento que o motor já tinha (0,1 a 0,9 dB). Outra "tomada" da mesma frase difere de 12 a 24 dB.
- **Conferido de ouvido.** Em 2026-12-16 o proprietário ouviu cinco pares de comparação, a mesma frase na versão anterior e na compilada, de 1 a 17 palavras, e não percebeu diferença.
- A partida do serviço ficou cerca de 23 s mais lenta (compilação).
- Voltar atrás, no servidor 47: `python3 ~/.local/share/aegis-tts-f5/activate_version.py rollback`.

### 12.3 Modelo: primeira frase em cerca de 1,0 s em vez de 1,7 s

Implementado no servidor da Aegis, só para turnos de voz e só com a Anthropic como provedor. Detalhes em [direção da fala](../v0.8.0/utterance-directedness.md).

- **Resposta em texto direto.** Antes, a resposta vinha dentro de uma chamada de ferramenta, e antes dela o modelo escrevia a decisão "era comigo?". Agora ele escreve a resposta direto, entre as marcas `<fala>` e `</fala>`, e cada frase vai para a voz assim que termina. Uma marca `<continua/>` no fim mantém a escuta aberta.
- **Juiz separado, em paralelo.** A decisão "era com ela?" virou um pedido pequeno que roda ao mesmo tempo. Nada é falado nem executado antes do veredito.
- **Pré-aquecimento.** Quando a palavra "Aegis" é aceita, o servidor já grava no cache da Anthropic as ferramentas e a identidade (cerca de 30 mil tokens).

Medido no caminho real do servidor, com o modelo real, mesmas 13 falas:

| Situação | Caminho antigo | Caminho novo |
|---|---|---|
| Primeira frase pronta, cache quente (mediana) | 1,68 a 1,76 s | 0,99 a 1,09 s |
| Faixa observada, cache quente | 1,2 a 3,0 s | 0,64 a 1,5 s |
| Primeiro pedido depois de 5 minutos parada | 1,1 a 2,8 s (5 amostras, sem pré-aquecimento) | 0,84 a 0,89 s (2 amostras, com pré-aquecimento) |

O que apareceu no caminho e foi corrigido antes de publicar:

- **Ferramenta final não funciona no Sonnet 5.5.** A primeira versão encerrava o turno com uma ferramenta. Depois de usar outra ferramenta (lembretes, pesquisa), o modelo devolvia a resposta como "nota de progresso", fora do texto, e o turno ficava mudo: 7 turnos ruins em 11. Com o encerramento em texto puro: 0 em 17.
- **O juiz no Sonnet às vezes demora.** Sozinho, ele levou de 0,49 a 1,74 s, com uma amostra de 4,19 s. Numa sessão, passou de 1,5 s em 6 de 15 turnos. O Haiku responde em 0,37 a 0,82 s, mas erra mais.

| Juiz | Falas legítimas atendidas | Falas alheias ignoradas | Total |
|---|---|---|---|
| Decisão antiga, dentro do pedido (Sonnet) | 74 de 82 | 62 de 69 | 136 de 151 |
| Juiz separado no Sonnet | 81 de 82 | 69 de 69 | 150 de 151 |
| Juiz separado no Haiku | 80 de 82 | 65 de 69 | 145 de 151 |

Por isso o Sonnet continua sendo o juiz. Ele tem um segundo pedido idêntico aos 0,6 s e limite de 1,5 s. O Haiku roda junto e só decide quando o Sonnet não respondeu no limite. Sem nenhum veredito no limite, a fala é atendida.

Ressalva: o texto do juiz foi ajustado olhando esse mesmo banco de 151 falas. A nota dele é otimista.

### 12.4 A conta nova (estimada, não medida de ponta a ponta)

| Etapa | Antes | Agora |
|---|---|---|
| Fim de fala e transcrição | 0,4 a 0,6 s | igual |
| Modelo até a primeira frase | cerca de 1,7 s | cerca de 1,0 s |
| Voz até o primeiro som (frase curta) | 1,4 s | 0,7 a 0,9 s |
| Celular até o som sair | 0,3 a 0,8 s | igual |
| **Soma** | **3,8 a 4,5 s** | **2,4 a 3,3 s** |

Essa soma junta medições feitas em pontos diferentes. Só uma medição no seu celular diz o número real.

### 12.5 O que não foi feito e por quê

- **Áudio do Android** (saída de som aberta antes, escuta contínua): não há celular ao meu alcance para verificar.
- **Servidor pedir a voz antes do celular:** mexe na máquina de estados do pedido de fala; sem aparelho para testar, o risco não compensa.
- **Começar a responder durante o silêncio:** depende da sua regra de fim de fala, que só muda com o seu sim.
- **Modelo mais rápido para responder (Haiku):** muda a inteligência da resposta, que você pediu para não alterar.

### 12.6 Limites desta rodada

- Tudo foi medido do servidor até o modelo e do servidor até o servidor de voz. Nada passou por um celular de verdade.
- As ferramentas falham no ambiente de teste (sem banco de dados). Os turnos com ferramenta provam o formato da resposta, não o resultado da ferramenta.
- Os tempos da Anthropic variam com a hora. As faixas vêm de 4 sessões no mesmo dia.
- Os interruptores `AEGIS_VOICE_DIRECT_REPLY` e `AEGIS_VOICE_PREWARM` entraram no `docker-compose.yml` do repositório depois desta rodada, ligados por padrão. O caminho de volta é uma mudança da instalação, sem republicar: a variável com `false` no Compose e no `.env` reais e a API recriada.

### 12.7 Primeiro relato de uso real (20/12/2026)

O proprietário usou o mãos-livres no celular e percebeu cerca de 4 segundos de ponta a ponta, da fala dele até ouvir a resposta. É uma impressão de uso, não uma medição com o protocolo: é um bom indício, mas faltam mais testes medidos.

Na mesma época apareceu no aplicativo a mensagem "O controle nativo não conseguiu concluir a operação." (falha `native_failure` do mãos-livres) sem nenhum erro percebido no uso. A origem não foi investigada.

### 12.8 Anúncio de intenção antes de pesquisa (21/12/2026)

**Regra.** Antes de um trabalho que leva tempo (pesquisa na web, várias ferramentas, análise longa), o modelo diz uma vez, em uma frase curta, o que vai fazer. Em voz, essa frase fica dentro de `<fala>` e é falada assim que termina, antes da próxima chamada ao modelo. Em pedidos simples, a Aegis responde direto, sem anúncio. Essa regra está em `backend/src/Aegis.Api/Prompts/aegis_identity.md` (seção "Ferramentas e operações", compartilhada por texto e voz) e na orientação de voz `SpokenReply.Guidance` (`backend/src/Aegis.Application/Voice/SpokenReply.cs`).

**Decisões do proprietário.** O anúncio é bem-vindo em pesquisa, raciocínio mais longo, uso de várias ferramentas e análise. Repetições constantes de "vou pesquisar" foram rejeitadas. Nenhuma frase fixa é escrita pelo código: a frase é do modelo. No chat de texto, vale o texto que o modelo escreveu.

**Um anúncio por turno.** Se o modelo já escreveu ou falou texto nesse turno e depois delega a pesquisa (`delegate_web_research`), o `intent` da delegação não é repetido. Em texto, `AegisToolLoop.cs` só acrescenta o `intent` quando nenhum texto foi emitido antes no turno. Em voz direta, a guarda existente (`spoken.Count == 0`) já cobria o caso.

**Evidência ao vivo (21/12/2026).** Chamadas diretas à API com a instrução de sistema equivalente, em `artifacts/intent56/run1.txt`, uma execução por pedido:

- Pedidos de pesquisa (3 pedidos × 2 modelos): a intenção veio como texto normal, antes do primeiro `server_tool_use`, em 5 de 6 casos (0,65 a 0,8 s). Só `claude-sonnet-5-6` (baixo) em "quanto tá o dólar hoje?" começou direto pela pesquisa.
- Pedidos simples (2 pedidos × 2 modelos: conta e dica de sono): nenhum anúncio, em 4 de 4 casos. Os dois modelos responderam direto em `<fala>`.

Limites dessa evidência: são 10 chamadas em uma única execução, sem repetição estatística. Ela mostra que o modelo segue a instrução; não garante que ele siga em todos os casos. Não foi medido no celular nem na voz ponta a ponta.

**Medição no caminho da voz da Aegis (21/12/2026).** Teste temporário que monta o turno de voz como o `ChatService` (prompt de identidade, contexto de voz, `<fala>`, portão `request_web_search`, delegação ligada), com Sonnet 5.6 baixo e só leitura de páginas e busca como ferramentas (`artifacts/voice-latency/`):

- Só a instrução na identidade: 11 de 40 perguntas com pesquisa começaram pela frase de intenção. O modelo costumava chamar `request_web_search` direto.
- Com a frase também na descrição de `request_web_search` e na orientação da pesquisa: 17 de 20 perguntas com pesquisa começaram pela intenção. A primeira fala veio em 1,2 s (mediana), contra 6,6 s antes da mudança. O tempo total ficou igual (7,1 s contra 6,6 s).
- Perguntas sem pesquisa: 0 de 20 anúncios; primeira fala em 0,96 s (mediana).
- Nenhuma resposta repetiu o anúncio.

No chat, com Opus 5.6 alto (`artifacts/chat-live-answer/picker/`), as perguntas com pesquisa direta começaram por uma frase de intenção em 4 de 4 casos e a pergunta simples não teve anúncio. Quando a pesquisa é delegada, a frase veio antes da delegação em 2 de 4 casos (1,8 a 2,7 s); nos outros dois, veio pela própria delegação, depois de 6 a 9 s.

**Testes.** `DirectVoiceReplyTests`: `VoiceIntentInTheGateRoundIsSpokenBeforeTheSearchRoundStarts` (a frase da rodada de `request_web_search` é falada antes da requisição da rodada seguinte), `TextIntentBeforeADelegationIsAnnouncedOnlyOnce`, `TextDelegationWithoutEarlierTextAnnouncesItsIntentOnce`, e `ResearchDelegationAfterSpeechDoesNotThrowOrSpeakAnotherIntent` para a voz. `IntentAnnouncementPromptTests` confere a instrução na identidade e na orientação de voz em vários pedidos parecidos.

## 13. Fontes

Medições e registros do projeto:

- [Registro de latência de 15/12](hands-free-latency-20261215.md): números do celular (fim de fala, transcrição, voz, reprodução), limites definidos por você e ideias já listadas.
- [Protocolo de medição](hands-free-latency-protocol.md).
- Repositório `aegis-tts`, arquivos `docs/v0.8.0/first-audio-latency.md` e `docs/v0.8.0/tts-direct-baseline.json`: 6 chamadas reais, primeiro som em 1.606 a 1.658 ms; código em `gateway/voice_pipeline.py` (espera de 1,75 s e variante `initial-quiet-900ms-v1`); frases de teste em `scripts/benchmark-first-audio.py`.
- Medições do modelo feitas neste estudo, em 16/12, contra a API da Anthropic, com o pedido de voz real montado pelo código da Aegis.
- Segunda rodada de medições (seção 11), também em 16/12: resposta em texto direto pelo código da Aegis e chamada de decisão feita direto na API.

Código lido (caminho da voz): `NodeHandsFree.kt`, `NodeHandsFreeBackend.kt`, `NodeHandsFreePlayback.kt`, `NodeHandsFreeConversationAudio.kt`, `NodeHandsFreeBargeInCapture.kt` (celular); `windows_voice_backend.rs`, `windows_voice_signal.rs`, `linux_voice_audio.rs` (computador); `ChatService.cs`, `AegisToolLoop.cs`, `VoiceController.cs` (servidor).

Páginas públicas usadas na comparação:

- Relato com medições de um agente de voz (36 turnos): https://huggingface.co/blog/dvalle08/voice-agent-latency-playbook
- Início antecipado e custo em chamadas: https://deepgram.com/blog/introducing-flux-conversational-speech-recognition
- Detecção de fim de fala por modelo: https://livekit.com/blog/turn-detector-v1-1
- Voz em tempo real, primeiro som: https://elevenlabs.io/docs/eleven-api/concepts/latency
- Cache de prompt e pré-aquecimento: https://platform.claude.com/docs/en/build-with-claude/prompt-caching.md
- Preços por modelo (Sonnet 5.5 e Haiku 5.5): https://platform.claude.com/docs/en/about-claude/pricing.md
