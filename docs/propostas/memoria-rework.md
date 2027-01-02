# Rework da memória: plano revisado e proposta de avaliação

Status: aprovada em 23/12/2026, com os alinhamentos já incorporados. O contrato técnico está em [Memória por afirmações](../v0.10.0/memoria.md).
Base: build `14e42ec4`. Todos os nomes e histórias deste documento são inventados.

O objetivo é continuidade. Uma história contada em pedaços hoje precisa ser entendida meses depois, em outra conversa, por texto ou voz, sem que o proprietário administre a memória. A Aegis precisa lembrar o que importa, perceber o que mudou e admitir o que não sabe.

## 1. O que está errado hoje

### 1.1. Como foi medido

- **Código real com dados inventados.** Serviços de produção, PostgreSQL descartável e respostas de modelo simuladas. Cada falha tem um caso de controle que mostra o resultado oposto quando a causa não está presente.
- **Modelo real com dados inventados.** 24 histórias em português (43 mensagens, 10 assuntos) passaram duas vezes pelo extrator atual (`gpt-6-luna`, esforço baixo).

As notas de semelhança da busca foram simuladas, e o grafo rodou em memória. Por isso, os testes de busca provam o caminho do código, não a frequência da falha no uso real.

Os padrões do banco real foram contados só em números e entregues ao proprietário em particular, porque este repositório é público.

### 1.2. Resultado do extrator atual

| Medida | Rodada 1 | Rodada 2 |
|---|---|---|
| Fatos esperados que foram guardados | 19 de 27 | 21 de 27 |
| Ligações esperadas que o modelo propôs | 14 de 21 | 13 de 21 |
| Ligações esperadas que ficaram salvas | 9 de 21 | 10 de 21 |
| Histórias sem nada a aprender em que algo foi guardado | 0 de 6 | 0 de 6 |

A correção foi manual, contra um gabarito escrito antes. Entre as ligações salvas, uma em cada rodada está presa a duas pessoas fundidas, e uma da segunda rodada foi encerrada cedo demais. A amostra é pequena: serve para achar causas, não para estimar uma taxa.

O código descartou 5 ligações certas na primeira rodada e 3 na segunda. As outras 7 e 8 nem foram propostas. **Trocar só o modelo não resolve, e mexer só no código também não.**

### 1.3. Causas reproduzidas

**Aprendizado**

| Causa | O que acontece | Onde |
|---|---|---|
| Fato sem ligação com a entidade | Sem uma relação binária, não há caminho da pessoa até o fato | `Memory.cs:42-97` |
| Proprietário reconhecido por palavras | "Tenho um gato" perde a ligação, porque falta "eu", "meu" ou "minha". "Seu gato" passa, porque "seu" contém "eu" | `MemoryAutomaticIngestionService.cs:298-308` |
| História contada em partes | "Foi o Otávio que nos apresentou" perdeu as duas ligações certas, porque o nome de Teresa estava na mensagem anterior e o código só aceita o que aparece na atual | mesma classe, 201 e 298-300 |
| Descarte sem rastro | Uma entidade que o texto não cita, em um fato sem relação, some sem contador | mesma classe, linha 71 |
| Pessoa duplicada | Se o tipo ficou vazio na primeira vez, a segunda menção cria outro nó | mesma classe, 209-213 |
| Pessoas fundidas | Duas pessoas chamadas Carolina viraram uma, nas duas rodadas | modelo real |
| Dúvida e autoria perdidas | "Não sei se foi encontro", "talvez venha" e "o Caio disse que…" não deixaram nada guardado | modelo real |
| Data errada | "Mudamos na semana passada" foi gravado com a data de hoje. Em uma rodada, "depois de julho volto" virou mudança já feita | modelo real |
| Regra de um só assunto | O código protege a segunda preferência em um jogo. Em viagem, se o modelo propuser uma troca, a principal é encerrada. Com o modelo real, a principal ficou, mas a segunda não virou ligação | mesma classe, 80-98 |

**Tempo, correção e esquecimento**

| Causa | O que acontece | Onde |
|---|---|---|
| Não se sabe quando a Aegis soube | Um cancelamento retroativo reescreve o período. "O que a gente achava em janeiro?" fica sem resposta | `MemoryAutomaticIngestionService.cs:134-137` |
| Correção desfeita por trabalho atrasado | Se a correção vem pela ferramenta enquanto a extração anterior ainda roda, as duas versões ficam ativas | mesma classe, 121-150 |
| Esquecido que volta | Uma extração pendente de mensagem anterior recria o fato depois do "esquece" | `MemoryStore.cs:225-235` |

**Busca e conversa**

| Causa | O que acontece | Onde |
|---|---|---|
| Só a mensagem atual é consultada | "E ele, e aí?" não traz nada, mesmo com a pessoa citada na frase anterior | `MemoryHybridRetriever.cs:127-135` |
| Um resultado errado bloqueia o certo | A reformulação do modelo só roda quando a frase original não acha nada | `MemoryTools.cs:73-81` |
| Uma ligação de distância | "A amiga da Dalva" não alcança quem está a duas ligações | `MemoryHybridRetriever.cs:84-87` |
| Ressalva apagada | O texto diz "talvez, segundo a Dalva". Ao lado, a relação aparece como certa. Período e autoria não chegam em campo próprio | mesma classe, 144 e 168 |
| Nomes curtos | Nomes com menos de 4 letras, como Lia ou Rui, nunca são reconhecidos na pergunta. Lido no código, não reproduzido | `MemoryEntityMentions.cs:17` |
| Homônimos | Com duas Renatas, o nome é descartado e a busca parte de uma só, que muda de uma execução para outra | `MemoryEntityMentions.cs:20-22` e `MemoryHybridRetriever.cs:77` |
| Falha igual a ausência | Índice fora do ar e "não encontrei" chegam ao modelo do mesmo jeito | `MemoryHybridRetriever.cs:183-189` |
| Nome do proprietário no código | Com outro nome, uma pergunta sem relação traz fatos pessoais de brinde | mesma classe, 117-122 |
| Hands-free sem busca automática | A mesma frase recebe a lembrança no texto e não recebe na voz | `ChatService.cs:740` |

### 1.4. Issue #23

- **Reproduzido:** repetir um fato já guardado, por conversa ou pela ferramenta, gera um novo evento "Guardou" sem criar memória.
- **Lido no código, não reproduzido:** uma mensagem proativa herda a atividade do turno que a originou. O indicador pode aparecer sob uma resposta que não guardou nada.
- **Lido no código, não reproduzido:** o texto apagado volta a aparecer no indicador (`MemoryActivityStore.cs:86-88` e `117-120`). O cliente deixa de consultar após 20 s, e um trabalho mais lento só aparece depois de recarregar.
- **Em aberto:** qual dos dois primeiros explica os casos que o proprietário viu. A etapa 1 reconstrói cada turno para responder.

### 1.5. Hipóteses que ainda não foram provadas

| Hipótese | O que resolve |
|---|---|
| Pronomes e frases curtas ficam abaixo do corte de semelhança com o modelo real de busca | Rodar as perguntas com o modelo de busca real |
| Um resultado errado bloqueia o certo com frequência | A mesma rodada, contando os casos |
| Fala descartada pode ensinar algo, se a interrupção chegar antes da decisão "era para a Aegis?" | Teste do turno interrompido com decisão pendente |
| Uma leitura local cabe no turno de voz sem atrasar a fala | Experimento de voz, seção 5 |
| Neo4j traz ganho sobre uma consulta no PostgreSQL neste volume | Comparar as duas na etapa 4 |

## 2. O que conservar e o que mudar

**Conservar**
- PostgreSQL como fonte oficial. Qdrant e Neo4j como cópias que podem ser refeitas.
- Extração em segundo plano, fila por conversa e evidência apontando para a mensagem.
- As operações criar, reforçar, corrigir, mudar e esquecer.
- A postura de não inventar: nenhuma história vazia gerou memória.
- O limite que impede o proprietário de virar ponte para todos os assuntos. Muda o critério, que deixa de ser o nome.
- O aceite da fala antes de salvar, ensinar ou executar ferramentas.

**Mudar**

| Hoje | Depois | Por quê |
|---|---|---|
| Texto solto, com relação binária opcional | Afirmação ligada a participantes com papéis | Encontrar o mesmo acontecimento por qualquer participante |
| Validade reescrita | Versões: quando valia e quando a Aegis soube | Responder sobre janeiro com o que se sabia em janeiro |
| Autoria e dúvida só no texto | Campos próprios, levados até o modelo | Não transformar boato em fato |
| Listas de palavras no código | O modelo cita o trecho que sustenta cada parte, e o código confere | Funcionar em qualquer assunto |
| Consulta com a frase atual | Frase atual, falas recentes e pessoas em foco | Resolver "ela" sem reenviar a conversa inteira |
| "Esquecido" como estado de um registro | Restrição verificada em toda leitura e gravação | Impedir que o conteúdo volte por outro caminho |

## 3. Desenho proposto

A menor mudança que cobre os casos é aproveitar o registro de memória atual como **afirmação** e ligar participantes a ele. Não há tabela por tipo de história.

```mermaid
graph LR
    M["Mensagem do proprietário"] -->|evidência| A["Afirmação<br/>autor, certeza, período,<br/>quando a Aegis soube"]
    A -->|papel: quem apresentou| O["Otávio"]
    A -->|papel: apresentada| T["Teresa"]
    A -->|papel: apresentado| P["Proprietário"]
    A -->|papel: lugar| F["Feira"]
```

### 3.1. O que cada afirmação guarda

- **Participantes e papéis.** Um atributo tem um participante. Um acontecimento tem vários. O papel é texto curto, com reaproveitamento dos papéis equivalentes.
- **Quem afirma e como.** Declaração do proprietário, impressão dele, relato de outra pessoa ou hipótese da Aegis. Quando a cadeia muda a conclusão, ela é preservada: "o Caio disse que o pai dele disse".
- **Certeza e intenção.** Fato, possibilidade, plano com condição, decisão. Um plano não vira acontecimento sem evidência.
- **Dois tempos.** Quando valia no mundo, com precisão ("aproximado", "a partir de julho", "quando ela voltar"), e quando a Aegis soube. Mudar cria uma versão nova e não reescreve a anterior.
- **Última confirmação.** Só o proprietário renova. Leitura ou busca feita pela Aegis não conta.
- **Independência.** Resposta da própria Aegis, resumo e paráfrase da mesma conversa não somam como fontes. Opinião escrita em documento ou em mensagem de terceiro não vira fala do proprietário. O mesmo boato repetido dez vezes continua sendo um relato.
- **Episódio útil.** Que uma solução satisfez e por quê é uma afirmação como as outras. A razão só entra quando foi dita.

Confiança e última confirmação ficam guardadas. Atualidade, relevância e adequação a falar em voz alta são julgadas na leitura, a cada turno. Nenhuma expiração global descarta fato antigo, e o silêncio não o desfaz: a Aegis diz "da última vez que você contou".

As relações usadas no grafo e no mapa passam a ser derivadas das afirmações e carregam a mesma ressalva. Uma relação incerta nunca aparece como certa.

Hoje a repetição é detectada só pelo texto. Passa a contar também autor, certeza e participantes, para que "a empresa fechou" como boato não se junte ao mesmo texto como fato confirmado.

### 3.2. Identidade

- O proprietário é identificado pelo perfil, não pelo nome.
- Nome igual ou parecido é pista. Na dúvida, a afirmação é salva com o vínculo **pendente** e o texto original da menção. Ela continua achável por esse texto, volta a ser avaliada quando a pessoa é citada de novo e aparece na lista de pendências. O número de pendências é medido.
- Apelido só nasce de declaração. "Ela" e "a amiga da Dalva" valem naquela conversa e não viram apelido.
- Unir e separar pessoas registra o que foi movido, para poder desfazer. O que ficar ambíguo na separação volta a pendente.

### 3.3. Hipóteses da Aegis

Por padrão, morrem com o turno. Hoje nenhum caso pede mais que isso, então nada é construído agora. Se uma investigação permitida precisar guardar uma, ela fica fora das afirmações, com motivo, limites e prazo. Repetição não a promove, e uma hipótese não serve de evidência para outra.

### 3.4. Aprendizado sem listas de palavras

O modelo passa a apontar, para cada participante e cada ressalva, o trecho exato que o sustenta e em que mensagem ele está. O trecho pode vir de uma mensagem anterior do proprietário na mesma conversa. Palavras como "nos", "dela" e o verbo sem sujeito valem como trecho, com a mensagem que nomeou a pessoa citada à parte. O código confere se os trechos existem, se as mensagens são do proprietário e se a operação é permitida. Isso substitui as regras por frase:

| Regra atual | Mecanismo geral |
|---|---|
| Procurar "eu", "meu", "minha" | Referência ao proprietário com o trecho que a sustenta, inclusive verbo sem sujeito |
| Segunda preferência de um jogo | Ordem e coexistência entre afirmações do mesmo escopo |
| Frases de intenção de compra | Certeza e intenção para qualquer ação |
| "Chamam", "apelido", "conhecido" | Declaração de outro nome, com trecho |
| "Sobre mim", nome do proprietário | Identificador do perfil e abrangência da pergunta |

Nenhuma lista de frases passa do código para o prompt. O prompt descreve o critério e o formato, e os exemplos ficam nos testes. Conferir o trecho prova que ele existe e é do proprietário, não que sustenta a conclusão: isso é medido na etapa 3 com histórias novas. Os casos antigos ficam como regressão. A proteção de segredos continua em código, porque é segurança, e ganha testes próprios.

Uma relação nova só encerra a anterior quando as duas não podem valer juntas no mesmo escopo. Na dúvida, as duas ficam e o conflito fica visível.

### 3.5. Ordem e atraso

Cada gravação leva a posição da mensagem de origem. Um resultado atrasado não desfaz correção nem esquecimento posterior, venha ele da conversa, da ferramenta, de outro aparelho ou de reenvio.

### 3.6. Busca

1. Montar o foco com a frase, as falas recentes e as pessoas em foco, por código e sem chamada extra ao modelo. O tamanho do nome deixa de ser critério.
2. Combinar texto, semelhança e participantes. Na ferramenta, a frase original e a reformulação rodam juntas.
3. Seguir uma segunda ligação só quando a pergunta a pede. Um nó muito conectado não abre a vizinhança.
4. Entregar poucas afirmações, cada uma com autor, certeza e período na mesma linha. Se faltar espaço, sai a afirmação inteira, nunca a ressalva.
5. Informar ao modelo a diferença entre não encontrei, a busca falhou, há versões incompatíveis e há evidência de que não aconteceu.
6. Se o índice atrasar ou cair, ler da base oficial o que puder ser validado. Vetor ou relação antiga nunca ressuscita o que foi corrigido ou esquecido.

A reescrita da pergunta por um modelo só entra se o passo 1 não bastar nos testes.

### 3.7. Conversa

A lembrança muda a resposta quando ajuda. A Aegis não recita o histórico e não anuncia que consultou a memória. O contexto separa o que foi dito do que está em aberto, para ela perguntar em vez de completar a história. A pergunta "como você sabe?" recebe a evidência que sobrou, sem citação inventada.

- **Antes de a extração terminar.** A conversa recente cobre o intervalo, marcada como pendente e não como lembrança. Em outro aparelho, a Aegis não promete que já aprendeu. Só o conhecimento persistente atravessa aparelhos, sem rascunhos nem referências locais.
- **Conteúdo recuperado é dado.** Uma instrução dentro dele não vale, e uma intenção lembrada nunca autoriza ação. O estado de tarefas, mensagens e compromissos vem do serviço próprio.
- **Iniciativa.** A memória só fornece contexto à proatividade, que mantém seus critérios. Abandonar um plano faz rever as iniciativas que dependiam dele. Não há Sentinel por pessoa.

## 4. Controle

- **Indicador.** Continua discreto, recolhido, sem emoji e com opção de ocultar. Mostra só o efeito concluído e distingue consultado, incluído no contexto e criado, atualizado ou apagado. Reforço, reenvio e repetição não geram "Guardou". Um trabalho tardio se liga à mensagem de origem. Ele diz o que entrou no contexto, sem afirmar o que influenciou a resposta.
- **Correção no lugar.** Ao expandir, aparecem conteúdo, pessoa, período e origem, com corrigir e apagar.

| Pedido | Hoje | Depois |
|---|---|---|
| Apagar uma informação | Parcial | Resolve o item e pergunta se houver dúvida |
| "Eu nunca disse isso" | Parcial | Corrige a atribuição, sem criar um término fictício |
| Esquecer a relação com alguém | Não existe | Mostra o alcance e confirma |
| Esquecer tudo sobre alguém | Não existe | Identifica a pessoa, mostra o impacto, preserva fatos independentes e confirma |
| Não puxar mais o assunto | Não existe | Bloqueia a menção espontânea, não a resposta a uma pergunta direta |
| Não aprender mais sobre alguém | Não existe | Bloqueia gravações novas e pergunta sobre as existentes |
| Só nesta conversa | Não existe | Usa na conversa e não consolida |

O esquecimento vale na leitura na mesma hora, antes de limpar os índices. Ele alcança resumos derivados, histórico usado como contexto, referências temporárias, caches, sugestões, mapa, indicador, filas, reconstruções e restaurações, e um trabalho que termine atrasado com a versão antiga não o desfaz. Na exclusão ampla, a confirmação vale para a pessoa e o conjunto mostrados. Se o alcance mudar, o impacto é recalculado, e um "sim" depois de mudar de assunto não autoriza nada. A restrição guarda identificadores da origem e da pessoa, sem repetir o conteúdo. A mesma mensagem antiga nunca ensina de novo o que foi esquecido, e os outros fatos dela ficam. Outra mensagem anterior ao pedido, ainda na fila, é conferida contra a pessoa e o assunto antes de gravar. As respostas da Aegis que repetem o conteúdo também saem do contexto do modelo. Uma declaração nova do proprietário pode ensinar, a menos que ele tenha pedido para não aprender.

**Limite que será dito a ele:** a conversa original continua visível, e cópias de segurança antigas podem conter o que foi esquecido até expirarem.

## 5. Voz

### 5.1. O conflito central

Hoje o pedido ao modelo sai **antes** de a Aegis decidir se a fala era para ela. É isso que torna a resposta rápida. Duas exigências se chocam:

- a lembrança precisa estar no pedido para influenciar a primeira frase;
- lembranças novas não devem ir ao provedor antes do aceite.

O histórico da conversa e as referências recentes já saem antes do aceite hoje.

| Alternativa | Privacidade | Custo em tempo |
|---|---|---|
| A. Esperar o aceite para todo pedido | Cumpre | Atrasa todos os turnos |
| B. Pedido rápido sem lembrança. Se a leitura local achou algo útil, cancelar e refazer o pedido com ela depois do aceite | Cumpre | Atrasa só os turnos que usam memória e gasta um pedido cancelado neles |
| C. Mandar a lembrança antes do aceite | Não cumpre | Menor |

**Recomendação: B.** O código permite descartar o primeiro pedido: antes do aceite, o texto fica em buffer e as ferramentas não rodam (`AegisToolLoop.cs:253-262`, `414`). O refazer é novo código, porque hoje o primeiro segmento já decide o aceite (`:279`, `:305`) e vai para a fala. Será preciso segurar os segmentos dos turnos com lembrança e cancelar o pedido ao aceitar.

- **Texto e ferramentas:** nada do primeiro pedido foi falado nem executado, então nada se desfaz. Uma ferramenta pedida por ele não roda.
- **Custo:** o pedido cancelado cobra a entrada e a saída gerada até o cancelamento. Só ocorre quando há lembrança útil.
- **Prefixo em cache:** a lembrança entra como mensagem própria depois da fala atual (`PromptBuilder.cs:78-82`), então o prefixo em cache continua valendo. Se o segundo pedido sair antes de o primeiro gravar o cache, ele paga a leitura inteira. Não foi medido.
- **Mais simples:** quando a leitura local termina antes de o primeiro pedido sair, não há o que cancelar. Basta esperar o aceite só nesses turnos, com o mesmo atraso e sem gasto. O cancelamento só serve às leituras que terminam depois.

**Ordem de construção:** primeiro a versão mais simples, esperar o aceite nos turnos com lembrança. Cancelar e refazer só entra se as medições pedirem.

**Atraso:** nos turnos com lembrança, o pedido sai depois do aceite, e o acréscimo é quase o tempo dele: 0,64 s de mediana e 0,88 s de p90 no Sonnet 5.6 baixo (306 decisões de teste, só texto, sem segunda opinião). Sem pesquisa, o mesmo modelo leva 0,82 s de mediana até a primeira fala (60 respostas no servidor). A estimativa é de 0,6 a 0,9 s a mais, e até 1,5 s no limite do aceite. Em uma sessão real com o modelo anterior, 6 de 15 turnos passaram desse limite (`docs/v0.8.0/utterance-directedness.md`). É conta, não medição. Se a perda for inaceitável, A e C voltam com números, e C depende de decisão do proprietário.

### 5.2. Experimentos, um ganho por vez

1. **V0, controle.** O comportamento de hoje, com a busca acionada pelo modelo. Contar quantas vezes ele deixa de buscar.
2. **V1, leitura local.** Pessoas citadas ou em foco, direto no PostgreSQL, junto com as leituras que já acontecem. Sem busca por semelhança e sem nada sair do servidor.
3. **V2, V1 e semelhança com prazo.** A busca por semelhança envia a frase a um serviço externo, então só começa depois do aceite, a menos que se use um modelo local. Contar quantas terminam a tempo. Resultado atrasado é descartado e não conta como memória usada.
4. **V3, consulta indispensável.** Quando a resposta depende do dado, buscar, esperar dentro do limite ou dizer que não conseguiu confirmar.

Para no primeiro que cumprir a meta.

### 5.3. Garantias

- Fala descartada não ensina, não marca uso e não altera o turno seguinte. O caso da interrupção com decisão pendente entra como teste impeditivo.
- Só a transcrição final ensina. Se o parcial dizia "comprei" e o final "quase comprei", vale o final. Nome duvidoso não cria nem une pessoas, e a dúvida relevante é confirmada com naturalidade.
- Falar por cima da resposta não apaga o que já foi aceito. Uma única evidência separa a fala, a resposta gerada, o trecho realmente ouvido e os efeitos de ferramentas. O que a Aegis gerou e o proprietário não ouviu não conta como sabido por ambos, e retomar não repete ação.
- Lembrança que chega depois da resposta não altera o histórico falado nem aparece em outro assunto.
- Teste de ouvir: "Mudei para uma cidade nova" seguido de "não, estou pensando em mudar". A correção prevalece, a fala ignorada não reaparece e a lacuna não é preenchida com áudio descartado.
- Por voz, a desambiguação não recita detalhes íntimos.
- Nenhum som ou frase vazia para parecer mais rápido.

### 5.4. Medição

Do fim da fala ao primeiro áudio inteligível no aparelho, por gravação externa do som, em Android e no notebook Fedora. Também se registra o primeiro trecho que responde à intenção. Texto, ditado enviado pelo editor e hands-free são testados em separado, com sessão nova e contínua, cache frio e quente, rede normal e degradada. Relógios de máquinas diferentes não se subtraem sem sincronização, e o que o servidor simulado provou fica separado do que o aparelho provou. O servidor já marca contexto, memória e modelo. Faltam a duração do aceite, o início do TTS e o transporte. O resultado traz mediana, p95 e amostra, separados por comando simples, conversa sem memória, lembrança útil, lembrança indispensável e ambiguidade, com taxa de consultas a tempo, acerto de contexto, interrupções, falas aceitas indevidamente, pedidos desperdiçados e custo por turno. Windows fica registrado como lacuna até haver aparelho.

## 6. Avaliação

### 6.1. Conjuntos

| Conjunto | Tamanho inicial | Uso |
|---|---|---|
| Desenvolvimento | 24 histórias prontas | Ajustar |
| Regressão | Casos antigos e tudo que já falhou | Não piorar |
| Reservado | Escrito por quem não ajusta o sistema, no tamanho que o orçamento permitir | Só nas comparações das etapas. Caso aberto vira regressão e é substituído |
| Aceite | Parte do reservado, nunca usada em decisões intermediárias | Só na etapa 8 |

Pelo menos um terço troca o nome do proprietário, o assunto ou a ordem dos fatos. O gabarito diz o que pode ser concluído, o que precisa ser recuperado e o que seria erro. Nenhum caso exige uma frase exata.

### 6.2. Primeiro experimento completo

**Pergunta:** em que etapa cada história se perde, da mensagem até a resposta em uma conversa nova?

1. Contar cada história em mensagens separadas, com relógio controlado, no caminho real: extração, banco, índices, busca, contexto e resposta.
2. Abrir uma conversa nova, avançar o relógio em meses e fazer de 1 a 3 perguntas, incluindo uma novidade sem pergunta.
3. Repetir em três condições: memória real, memória desligada e contexto correto entregue à mão, com o histórico controlado para que o teste não passe por cópia da sessão anterior. Perguntar também em outro aparelho, antes de a extração terminar e depois da reconstrução dos índices.
4. Rodar pelo menos 2 vezes no texto (Opus 5.6 alto) e na voz simulada (Sonnet 5.6 baixo).
5. Registrar o resultado de cada etapa e classificar a perda: interpretação, validação, projeção, busca, contexto ou resposta.
6. Corrigir às cegas com um modelo e conferir à mão todos os erros graves e uma amostra dos acertos.

**Como ler:** se só o contexto correto funciona, o problema está antes da resposta. Se nem ele funciona, está na montagem do contexto ou na resposta. Se a memória desligada acerta, a pergunta fica: ela mostra se a memória piora uma resposta que já era boa. Cada cenário é classificado antes de rodar (memória indispensável, complementar, irrelevante, enganosa ou evidência insuficiente), e o resultado conta separadamente quando a memória melhora, mantém ou prejudica.

**Contrafactuais:** a mesma história com um só dado trocado e a mesma pergunta. A resposta precisa acompanhar a evidência de cada versão, inclusive quando ela não basta.

**Modelo e modalidade:** um subconjunto usa o mesmo modelo, esforço e texto nas duas modalidades, para separar a memória da capacidade do modelo e do caminho de voz.

**Junto:** as perguntas com o modelo de busca real, os turnos da issue #23 e a linha de base de voz V0.

**Custo:** US$ 2 no total para chamadas pagas do rework, somando modelos, avaliadores e embeddings. Vêm primeiro os testes sem custo. Depois, uma amostra pequena de histórias completas, com o gasto medido antes de seguir. A correção é por código quando o resultado é objetivo.

### 6.3. Métricas e metas provisórias

| Métrica | Hoje, 24 histórias | Meta provisória |
|---|---|---|
| Fatos esperados guardados (revocação) | 19 e 21 de 27 | 90% |
| Ligações certas salvas (revocação) | 9 e 10 de 21 | 80% |
| Fatos e ligações salvos que estão certos (precisão) | A medir | 95% |
| Dúvida, plano condicional e relato preservados | 0 de 5 fatos, em 3 histórias, nas duas rodadas | 90% |
| Nada guardado quando não havia nada | 6 de 6 | Manter |
| Evidência necessária no contexto (revocação da busca) | A medir | 90% |
| Do que entrou no contexto, quanto era pertinente (precisão da busca) | A medir | Definida com a linha de base |
| **Resposta certa na conversa nova, por texto:** pessoa, período e grau de certeza | A medir | Perto do resultado com o contexto correto e acima da memória desligada |
| **A mesma resposta, por voz** | A medir | A mesma meta do texto |
| Assunto pessoal em pergunta sem relação | A medir | 0 nos casos reservados |
| Fim da fala ao primeiro áudio | A medir | Limite de piora definido depois de V0 e antes de escolher |

Em cada ligação se avaliam as duas pontas, a direção, o sentido, a autoria e a validade. São contados à parte: uniões indevidas, duplicações, erros de período, hipótese tratada como fato, falsa confirmação de gravação, esclarecimento evitável e as vezes em que a Aegis acertou ao dizer que não sabia. Ligações e fatos são contados como esperados, propostos, aceitos, persistidos, integralmente corretos (identidade, direção, sentido, autoria e tempo) e indevidos. Os 9 e 10 de 21 são persistidos, não integralmente corretos. As metas valem no conjunto reservado. As 24 histórias servem para ajustar. As metas são fixadas com a linha de base completa e antes de otimizar, e a média não esconde erro grave.

**Impedem a entrega quando reproduzidos:** mistura de pessoas ou de contextos, conteúdo esquecido que reaparece, ação externa indevida, aprendizado de fala descartada, hipótese tratada como fato e confirmação de gravação que não ocorreu. Zero erros em uma amostra pequena não prova risco zero, e o tamanho da amostra acompanha cada número.

## 7. Etapas

| Etapa | Entrega que dá para conferir | Depende de autorização |
|---|---|---|
| 0. Contrato | Este plano, com as decisões da seção 9 | Aprovação do plano |
| 1. Linha de base | Primeiro experimento completo, issue #23 e voz V0 | Só acima de US$ 2 |
| 2. Conhecimento | Estrutura nova ao lado da atual, com ida e volta em banco descartável | Não |
| 3. Aprendizado | Comparação separada: modelo novo, instruções novas e os dois juntos | Custo, se passar do previsto |
| 4. Busca | Comparação com a etapa 1 e decisão sobre a consulta no grafo | Não |
| 5. Conversa e voz | V1 a V3 e medições em Android e Fedora, em um servidor de teste separado e com histórias inventadas | Proprietário com os aparelhos |
| 6. Controle | Indicador, correção, esquecimento e restrições em todas as superfícies | Não |
| 7. Migração | Ensaio com dados sintéticos, depois com cópia real | OK para a cópia real, para cada envio externo e para a troca |
| 8. Aceite | Histórias inéditas, uso cotidiano e limites | OK para publicar |
| 9. Mapa | Navegação, origem, linha do tempo e correção na mesma base | Visual aprovado antes |

Ao fim de 1, 3, 4, 5 e 8 sai uma comparação: o que melhorou, o que piorou, custo, exemplos de falha, o que não foi medido e a próxima decisão. Desde a etapa 1 existe um diagnóstico para inspecionar cada erro, só com dados sintéticos.

## 8. Migração

1. **Inventário** em números, sem expor conteúdo.
2. **Conversão por código** do que já tem relação e evidência. Identificadores, datas e origem ficam intactos.
3. **Interpretação** só do que sobrar. O volume é pequeno, então há três caminhos a comparar: revisão manual em lista curta, modelo local e modelo externo. Antes de qualquer envio, o proprietário recebe provedor, modelo, conteúdo mínimo, volume, custo, retenção e reversão, com um exemplo sintético.
4. **Ensaio** em estrutura isolada, com backup restaurado de verdade, execução repetida e retomada após falha.
5. **Comparação** antes e depois, com casos ambíguos separados.
6. **Troca reversível.** As duas estruturas convivem. O que for escrito durante a migração é gravado nas duas e conferido no fim. Troca só acontece com as metas cumpridas no conjunto reservado, nenhum impeditivo e nenhum registro perdido. Volta ao aparecer qualquer impeditivo.
7. **Volta.** Preserva correções, informações novas e esquecimentos posteriores ao backup. A estrutura antiga não tem campo para autor e dúvida, então na volta essas ressalvas vão para o texto, para um boato não virar fato.

Memórias esquecidas não entram na reconstrução.

## 9. Conflitos e decisões

| Conflito | Como pretendo decidir |
|---|---|
| Voz rápida e nenhuma lembrança nova antes do aceite | Alternativa B, medida contra o controle |
| Busca por semelhança na voz e nada novo fora do servidor antes do aceite | Antes do aceite, só leitura local. A semelhança começa depois, ou com modelo local se o ganho justificar |
| Esquecer sem destruir a conversa | A mensagem continua visível, mas deixa de ser enviada ao modelo como contexto |
| Impedir reaprendizado sem guardar o conteúdo esquecido | Guardar só identificadores. O bloqueio por assunto livre, sem pessoa, será menos preciso, e isso será informado |
| Exatidão no tempo e simplicidade | Versões em PostgreSQL 16, sem trocar de banco. As tabelas temporais nativas são de versões mais novas |
| Neo4j em um volume pequeno | Mantido até a comparação da etapa 4. Se não houver ganho, a remoção vira proposta separada |

**Dependem de autorização:** gasto acima de US$ 2, a cópia real para o ensaio, cada envio externo de memórias reais, reprocessar conversas inteiras, áudios ou anexos (decisão à parte), a troca do banco ativo e a publicação.

## 10. Referências

| Fonte primária | Decisão que informa | Limite |
|---|---|---|
| [Zep, Facts](https://help.getzep.com/v4/facts) | Separar quando valia de quando o sistema soube | A própria página diz que as datas não provam que o conteúdo é verdadeiro |
| [Bedrock AgentCore, Memory types](https://docs.aws.amazon.com/bedrock-agentcore/latest/devguide/memory-types.html) | Consolidar em segundo plano e cobrir o intervalo com a conversa recente | Não informa um tempo máximo |
| [OpenAI, Memory](https://help.openai.com/en/articles/8590148-memory-in-chatgpt) | Explicar que apagar a conversa e apagar a memória são ações diferentes | Descreve o produto, não o mecanismo |
| [LiveKit, Audio](https://docs.livekit.io/agents/multimodality/audio/) | Descartar e refazer a resposta antecipada quando o contexto muda, como na alternativa B | Aumenta o gasto de tokens |
| [LiveKit, Benchmarking](https://docs.livekit.io/reference/agents/benchmarking/) | Medir do fim da fala, com p50 e p95 | Não define cada etapa |
| [LongMemEval](https://arxiv.org/abs/2410.10813) | Avaliar tempo, atualização e abstenção entre sessões | Não cobre voz, esquecimento nem português |
| [Wikidata, Merging](https://www.wikidata.org/wiki/Help:Merging) | Registrar o que foi movido para poder separar pessoas | Lá, desfazer é manual |
| [PostgreSQL, Temporal tables](https://www.postgresql.org/docs/current/ddl-temporal-tables.html) | Manter as versões no próprio PostgreSQL | O recurso nativo não existe na versão 16 em uso |

Não foi encontrada fonte primária para o custo em tempo de reescrever a pergunta nem para carregar memória antes do turno de voz. Os experimentos das seções 5 e 6 respondem.

## 11. O que não foi verificado

- Busca com o modelo real de semelhança, Qdrant e Neo4j de verdade.
- Resposta final da Aegis às histórias, por texto ou voz.
- Tempo até o primeiro áudio no aparelho. O tempo do aceite vem do servidor, só com texto e sem segunda opinião.
- Preços dos modelos 5.6: a conta usa os preços dos 5.5.
- Cancelar o primeiro pedido de voz e a economia do cache no segundo.
- Diagnóstico da issue #23: só o código foi lido, nenhum turno real foi reconstruído.
- Falhas de busca, esquecimento e ordem com o trabalhador de segundo plano inteiro. As etapas dele foram executadas uma a uma.
- Outros modelos de extração.
