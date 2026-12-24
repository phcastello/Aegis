# Mapa da memória

Tela somente leitura que mostra a memória ativa como um céu de estrelas e ligações.

## O que mostra

- Nós: pessoas, lugares e coisas citadas nas memórias ativas.
- Ligações: relações entre nós, com a palavra do predicado ou o texto curto do fato que as sustenta.
- Também citam: memórias que mencionam um nome sem formar ligação.
- Sem ligação: memórias que não entram em nenhum nó. Ficam visíveis como poeira e na lista.

## Limites

- Todas as entidades válidas viram nós compactos (sem fatos quando cortados). No máximo 3.000 ligações e 5.000 fatos desenhados, do mais recente para o mais antigo.
- Grupos, contagens e totais são calculados antes de qualquer corte; o corte afeta só fatos e ligações desenhadas.
- `truncated` é `true` quando algum limite cortou dados.
- Memórias esquecidas, substituídas e entidades aposentadas não saem do servidor em nenhum campo.
- Relações sem memória ativa de apoio não aparecem.
- Memórias com participantes resolvidos viram fatos dos nós deles; duas ou mais entidades resolvidas geram uma ligação por par (com o dono, quando ele participa), sem duplicar pares já ligados por relação.
- Participantes prováveis ou pendentes não criam nó, fato nem ligação.
- Menções exigem nome completo ou apelido por palavras inteiras, sem diferenciar acento nem maiúsculas. Nomes compartilhados por mais de uma entidade não geram menções.
- Fusões: a entidade aparece no fim da cadeia de `MergedIntoId`, com os nomes antigos como apelidos. Alvo ausente ou aposentado mantém a própria entidade. Em ciclo, vence o menor id. Relações que viram auto-ligação são descartadas.

## Contrato

`GET /api/memory/map`, com o mesmo acesso de `/api/chat`. A resposta vem com `Cache-Control: no-store`.

```
{ generatedAt, truncated,
  nodes:  [{ id, name, aliases[], kind, isOwner, createdAt, facts[], mentions[], group }],
  groups: [{ key, kind: "entity"|"theme"|"bond"|"type", entityId?, label, featured, members[] }],
  links:  [{ id, from, to, label, ended, validFrom, validUntil, createdAt, certainty, facts[] }],
  unlinked: [Fact], hasOwner }
Fact = { id, text, createdAt, validFrom, validUntil, saidBy, certainty, ended, timeText, timePrecision }
```

`label` é o predicado bruto. O cliente converte os predicados genéricos em palavras. `saidBy` e `certainty` ficam nulos até a reescrita da memória.

`isOwner` vem da marca `IsOwner` da entidade. Sem entidade marcada, vale o nome configurado (`AEGIS_OWNER_NAME`) somente quando exatamente uma entidade o tem (sem distinguir maiúsculas). Sem dono, `hasOwner` é `false`, não há grupos de entidade, tema nem vínculo, e o mapa mostra só os grupos de tipo e as famílias. O nome `Pedro` do padrão de configuração não é mais usado pelo mapa.
`createdAt` de cada fato é a última vez em que foi dito: `LastConfirmedAt ?? CreatedAt`. A ordem dos limites de fatos usa a mesma data. Para os grupos, cada afirmação conta um dia só: o dia da primeira vez em que foi dita (`CreatedAt`), e a repetição não acrescenta dias. Limite: não há tabela de evidências por memória, então a primeira evidência é a criação do registro.
`ended` é `true` quando `validUntil` já passou. `timeText` e `timePrecision` (`Exact`, `Approximate`, `Unknown`) dizem quando o fato aconteceu, quando a memória os tem.
Ligações entre a mesma entidade (ou entre duas entidades que se fundiram) não aparecem. Ligações derivadas de memórias usam a mesma data de "última vez dito" dos fatos.
`groups` e `node.group` são aditivos: apps antigos os ignoram. Ver "Grupos" abaixo.

## Cliente

O motor do protótipo aprovado é o motor do app. O código dele foi movido para `packages/aegis-client/src/services/` com a menor mudança que TypeScript, Vue e dados reais pedem, dividido por assunto:

- `memoryMapEngine.ts`: o laço do protótipo (câmera 3D com rotação, voos, arrasto com mola, anel de foco com setas e "incerto", páginas de vizinhos "+N", painel com alça e três alturas, chegada, linha do tempo, busca que cresce da pílula, lista, Reorganizar, vibração, cuidado com bateria). Fecha tudo ao sair: ouvintes, temporizadores, contexto gráfico.
- `memoryMapShaders.ts`, `memoryMapGl.ts`, `memoryMapCanvas.ts`: shaders do protótipo, desenho em WebGL2 (com perda e volta de contexto) e o desenho 2D de reserva.
- `memoryMapLayout.ts`: posiciona as constelações separadas por espaço escuro, preenchendo a altura da tela, mais a nuvem de poeira.
- `memoryMapModel.ts`, `memoryMapScene.ts`: do JSON do servidor para o modelo e daí para o vocabulário do motor.
- `memoryMapLabels.ts`: palavras dos predicados, tipos (nomes em inglês do servidor e em português caem em poucos visuais; desconhecido fica neutro) e frases.
- `MemoryMapView.vue`: o HTML e o CSS do protótipo sob `.mm-root`, carregamento, estados e diálogo (fundo inerte, foco preso, foco devolvido).

Decisões:

- Grupos: quando o servidor envia `groups`, o modelo usa esses grupos, a `key`, o `label`, `featured` e `node.group`. Sem `groups` no JSON, vale o agrupamento antigo (comunidades sem o dono, "Em torno de ..."; famílias de tipo) e a tela é a de antes. Um tipo de grupo desconhecido aparece como qualquer outro.
- Onde a estrela fica: no grupo principal só quando ele está em destaque (`featured`, tem legenda no céu); senão fica na família do tipo, como antes, e o grupo é alcançado pela lista, pela busca e pelo "Também em". `star.groups` guarda todos os grupos da estrela. A legenda e a cor de névoa vão para os grupos em destaque e para as quatro famílias (a névoa tem 12 cores no shader: valem os 12 primeiros por destaque e tamanho). Sem grupos do servidor, as 12 maiores constelações têm legenda, como antes.
- "+N": com grupos do servidor, cada grupo desenha as 24 estrelas com mais fatos (empate pelo id). As outras esperam fora do céu e entram quando o grupo é aberto (legenda, lista, busca, "Também em") ou quando uma delas é focada. A legenda mostra `NOME · +N`; tocar nela abre o grupo: expande, refaz o layout sem perder as estrelas que o dono arrastou e leva a câmera até lá. Sem grupos do servidor, todas as estrelas são desenhadas (o limite de 24 não vale).
- Abrir um grupo que não tem lugar no céu (suas estrelas estão nas famílias) abre a lista na seção dele.
- Painel da estrela: "Também em: ..." com um botão por grupo (os mesmos botões abrem o grupo); a mesma estrela aparece uma vez no céu. As ligações do painel incluem vizinhas que ainda esperam fora do céu; tocar numa delas a desenha.
- Lista: com grupos do servidor, uma seção por grupo (a estrela aparece em cada grupo dela); quem não tem grupo do servidor aparece sob a família. O total conta cada estrela uma vez. Sem grupos do servidor, a lista é por tipo, como antes. As linhas fora da tela não são desenhadas pelo navegador (`content-visibility`), e só as primeiras ganham animação de entrada.
- Busca: acha estrelas (nome e apelido, também as que não estão desenhadas) e nomes de grupos (até três, em destaque primeiro); escolher um grupo o abre. Ela vale para o mês escolhido na linha do tempo e não depende de a estrela estar desenhada.
- Posição semeada pelo id: o ponto de partida de cada estrela, a profundidade e a fase da oscilação vêm de um hash do id e da chave do grupo, e a ordem e a profundidade das constelações vêm do hash da chave; a posição no vetor não conta. Teste: a mesma estrela cai no mesmo lugar com a lista invertida. Limites: o relaxamento depende do tamanho do grupo, então um grupo que ganha uma estrela se reacomoda por inteiro, e a vizinhança muda de lugar quando o empacotamento das constelações muda.
- Datas do fato, em palavras: "Aconteceu: ..." (`timeText`, senão "desde ..." pelo `validFrom` e `timePrecision`: `Exact` mostra o dia, `Approximate` mostra o mês "(aproximado)", `Unknown` o mês), "Contado em ..." (primeira vez, `firstToldAt`) com "confirmado em ..." quando a última é outra, e "Terminou em ..."/"Já não vale" (`ended` ou `validUntil` passado), com o fato esmaecido. A linha do tempo usa o mês da primeira vez em que foi dito, então uma história importada de uma vez não parece recente. Sem `firstToldAt` o painel diz o que dizia antes ("... contou · mês").
- Cortes do servidor: `factCount`/`linkCount` dizem o total real. Quando a estrela trouxe menos, o painel avisa e oferece "Carregar o resto" (`GET /api/memory/map/entities/{id}`); chegam os fatos, o que cita a estrela e as ligações que o céu não desenha (listadas no painel, não desenhadas). Servidor sem a rota: o botão não muda nada e o painel fica como estava.
- Sem dono (`hasOwner: false` ou nenhum `isOwner`): sem sol, só os grupos e as famílias. Testado no navegador.
- Teclado e leitor de tela: a lista tem os mesmos grupos, estrelas e totais do céu e é por onde se chega a tudo; abrir um grupo anuncia quantas estrelas entraram. O "+N" da legenda só existe no céu, o equivalente por teclado é abrir o grupo pela lista, pela busca ou pelo botão do painel.

Medições do cliente, parte pura (`packages/aegis-client/scripts/measure-memory-map.mjs`, dados inventados, mediana de cinco execuções, máquina de desenvolvimento com outras cargas ao mesmo tempo, então os números oscilam). Com grupos do servidor o layout conta só as estrelas desenhadas (24 por grupo):

| Memórias / entidades | Grupos | JSON cru / gzip | Modelo | Cena | Layout (estrelas) |
|---|---|---|---|---|---|
| 1 000 / 300 | antigos | 244 KB / 17 KB | 6 ms | 3 ms | 216 ms (301) |
| 1 000 / 300 | do servidor | 256 KB / 20 KB | 5 ms | 4 ms | 103 ms (169) |
| 10 000 / 3 000 | antigos | 2,4 MB / 163 KB | 48 ms | 47 ms | 4 366 ms (3 001) |
| 10 000 / 3 000 | do servidor | 2,5 MB / 175 KB | 124 ms | 65 ms | 112 ms (169) |
| 30 000 / 3 000 | antigos | 5,6 MB / 356 KB | 169 ms | 194 ms | 4 032 ms (3 001) |
| 30 000 / 3 000 | do servidor | 5,6 MB / 368 KB | 157 ms | 72 ms | 56 ms (169) |

O custo estava no empacotamento das constelações (busca em espiral com `Math.hypot`, a partir do zero para cada uma). Começar a espiral na distância mínima e comparar quadrados dá o mesmo resultado e derrubou o layout antigo de 23 s para cerca de 4 s com 500 grupos; o relaxamento passou a comparar só pares do mesmo grupo nos céus grandes. No gerador, só 12 grupos têm estrelas no céu e as outras ficam nas famílias, por isso "169" estrelas desenhadas. O agrupamento antigo (sem servidor) continua a desenhar todas e segue lento com milhares de grupos pequenos; não foi mexido porque é o caminho de servidores antigos.

Medições na tela real (`packages/aegis-client/tests/memory-map-groups-browser.mjs`, Chromium com WebGL por software da SwiftShader, servidor de desenvolvimento do Vite, dados inventados de 900 entidades e 1 500 fatos e de 40 entidades; a máquina estava com carga 9 a 16, então são ordens de grandeza). Celular 390x844 com CPU 4x mais lenta, e computador 1440x900:

| Medida | Celular 4x | Celular sem limite | Computador |
|---|---|---|---|
| Modelo + cena | 127 ms | 39 ms | 57 ms |
| Layout inicial (370 estrelas desenhadas de 900) | 563 ms | 125 ms | 128 ms |
| Abrir o mapa até o primeiro desenho | 1 799 ms | 332 ms | 1 004 ms |
| Quadro, parte da CPU (mediana / p95) | 14 / 40 ms | 2,5 / 6 ms | 2,6 / 12 ms |
| Abrir o maior grupo (+284 estrelas, relayout) | 750 ms | | 459 ms |
| Montar a lista (899 linhas, 24 seções) | 198 ms | | 49 ms |
| Busca (nome de grupo) | 46 ms | | 10 ms |

Com 40 entidades: modelo + cena 33 ms, layout 185 ms (celular 4x), primeiro desenho em cerca de 920 ms (celular 4x) e 670 ms (computador). O intervalo real entre quadros nessas execuções ficou em 400 a 550 ms porque o WebGL por software não acompanha; ele não diz nada sobre uma GPU, e só o custo de CPU por quadro (linhas acima) vale como medida. Telas em `artifacts/memimport/telas/`; as imagens foram olhadas, e legendas que tocavam nomes de estrela ou o anel do sol foram corrigidas (margem de 2 px nas legendas, caixa maior para o anel do sol). Resta, com a legenda do celular, que em 16 grupos só poucas cabem de uma vez: as outras aparecem ao aproximar. Não medido: GPU e aparelho reais, alocação de memória do navegador no celular, expansão de grupos muito maiores que 300 estrelas.
- "Terminou" vem do servidor (`ended`) no mês atual; em meses passados vale `validUntil`.
- Certeza nula não mostra "certo". Sem `saidBy`, o painel mostra só a data.
- Memórias sem ligação são uma nuvem de poeira tênue com a legenda "Sem ligação" e a contagem; tocar abre a lista nessa seção.
- Sem Corrigir nem Esquecer: o mapa só lê. A primeira dica diz que as estrelas podem ser arrastadas.
- Áreas seguras vêm das margens do aparelho (`env(safe-area-inset-*)`), medidas por um elemento de prova.

## Grupos (servidor)
Código: `backend/src/Aegis.Application/Memory/MemoryMapGroups.cs`, chamado por `MemoryMapService.Build`. Três coisas independentes: identidade (id da entidade), tipo semântico (`EntityType`, sem mudança) e grupos (derivados, podem se sobrepor). Nada é guardado no servidor. A mesma entrada dá os mesmos grupos em qualquer ordem (testado com a entrada embaralhada).

Regras:
- **Dono fora da medição.** O dono é tirado do grafo antes de qualquer medida: um nó ligado a tudo apaga todas as medidas.
- **Peso.** Cada memória vale 1 quando é Actual, Firm ou Stated (ou sem atributos, legado) e 0,5 quando é Intended, Tentative, Impression ou Reported. Entre duas entidades que não são o dono, a memória compartilhada vale `peso/(participantes − 1)` para cada par. Uma relação soma 1 só quando nenhuma memória compartilhada apoia o par. Repetições da mesma afirmação (mesmo `ClaimIdentityHash`) contam uma vez. Memória com mais de 12 participantes não gera pares, mas conta como fato de cada um.
- **Dia da memória.** Cada memória dá um dia. O builder recebe uma data por memória (`LastConfirmedAt ?? CreatedAt`). A regra "primeiro dia em que foi dita" só vale quando o serviço passar essa data; hoje o serviço passa a data de confirmação. Ver pendências.
- **Satélite de e:** vizinho cujas ligações estão em pelo menos 50 % do seu peso total com `e`.
- **Pontuação de e:** `own` = soma dos pesos das memórias em que todos os participantes não-dono são `e` ou satélites; `days` = dias distintos dessas memórias. `score = √(own × days) + 0,5 × satélites`. Elegível com `own ≥ 5` e `days ≥ 3`.
- **Grupo de entidade** (até 8): promovida com `score ≥ High (4,0)`. Membros: a própria entidade, seus satélites e vizinhos com pelo menos 25 % do peso no grupo. Cada entidade fica em no máximo 3 grupos de entidade. Memória com menos de 30 memórias não tem grupo de entidade.
- **Tema** (comunidade de tipos diferentes sem dono único). Detecção: Louvain determinístico (nós em ordem de id, passes fixos, resolução 1,0 como modelo nulo da modularidade), seguido da divisão de cada comunidade em suas partes conexas. Transversais (entidades com mais que o dobro da mediana de vizinhos, por exemplo uma língua ou uma ferramenta) ficam fora da partição e entram depois na comunidade onde está a maior parte do peso delas. Critérios para ser tema: pelo menos 5 entidades; pelo menos 2 tipos diferentes; pelo menos 60 % do peso dos membros fica dentro (sem contar o peso nos transversais); fatos de pelo menos 3 dias (memórias com dois ou mais membros, todos dentro da comunidade); nenhum grupo de entidade com 70 % ou mais dos membros; nome confiável. Nome: a entidade com mais peso interno quando toca metade dos membros; senão "A e B" quando as duas cobrem pelo menos 40 %; senão não há tema. Nome com mais de 40 caracteres é cortado com reticências. Sobreposição: entidade com pelo menos 25 % do peso dentro de outro tema também aparece nele (os transversais não contam para isso). Chave: `c:<id do membro mais forte>`.
- **Grupo de vínculo** (sem limite): pessoas com o mesmo tipo de vínculo atual com o dono, quando são ao menos 4. Um vínculo conta quando é relação com o dono ou uma memória com exatamente duas pessoas, o dono e a outra, de peso 1. Vocabulário pequeno normaliza os tipos (família, amigos, parceiros, trabalho, estudo, vizinhos, cuidado); outro predicado forma seu próprio tipo com as palavras dele. Vínculo encerrado sai do grupo, mas a pessoa e os fatos ficam. Família tem prioridade.
- **Grupo de tipo** (até 6): entidades do mesmo tipo, sem as âncoras de grupo de entidade, quando são pelo menos 6. Tipos escritos de dois jeitos (`Jogo` e `GAME`) caem no mesmo grupo pela lista de sinônimos do servidor. Tipo desconhecido recebe o nome em maiúsculas e minúsculas.
- **Grupos em destaque (`featured`).** Doze no total, ordenados pelos fatos atuais que tocam o grupo (memórias com um membro no grupo, sem o dono). Os onze primeiros são os mais fortes; o décimo segundo lugar fica com quem o tinha no checkpoint, salvo se um desafiante vencer por 20 %. Os demais existem, aparecem na lista e na busca, e as estrelas ficam na família até serem abertos.
- **Primeiro grupo de uma entidade** (onde a estrela fica): o próprio grupo se for âncora; senão o grupo de entidade ou tema com maior parte do peso; senão o de vínculo; senão o de tipo; senão nenhum (famílias do cliente).
- **Chaves estáveis:** `e:<id>`, `c:<id>`, `b:<vínculo>`, `t:<tipo>`.

Estabilidade sem estado guardado:
- Checkpoint = dia 1 do mês corrente (UTC). O mapa roda a mesma análise sobre as memórias ditas antes dele e as relações criadas antes dele. Âncoras e temas promovidos no checkpoint ficam enquanto passam num limiar mais baixo (âncora `≥ Low (0,7 × High)`; tema com 50 % de peso dentro, em vez de 60 %), e um tema novo do mês casa com o antigo quando metade dos membros coincide. O décimo segundo lugar em destaque também tem margem de 20 %.
- Testado: entidade clara mantém chave e membros com a virada do mês; adicionar fato irrelevante não muda outro grupo; ordem de entrada não muda nada.
- Limite: a análise do checkpoint é uma só passagem; não há histerese de vários meses. Correções e esquecimentos reescrevem o checkpoint, e a virada do mês pode mudar grupos. É redução de mudanças injustificadas, não garantia.
- Não testado ainda: entidade isolada que chega, duas comunidades que ganham uma ligação, candidato que disputa o último lugar em destaque, importação antiga, correção e esquecimento de entidade importante, e fim de relação em grupo grande.

Comparação de métodos de tema (sintéticos com cenas conhecidas, `MemoryMapGroupsTests.Theme_methods_are_compared_on_known_scenes`). Reconhecida = cena com um tema que tem pelo menos 80 % das suas pessoas. Colagem = tema com 3 ou mais pessoas de duas cenas.

| Caso | Método | Temas | Reconhecidas | Colagens |
| --- | --- | --- | --- | --- |
| 8 cenas (banda, curso, esporte) | Louvain | 3 | 3/3 | 0 |
| 8 cenas | Propagação de rótulos | 3 | 3/3 | 0 |
| 8 cenas | Só entidade e tipo | 0 | 0/3 | 0 |
| 9 língua em todas | Louvain | 2 | 2/2 | 0 |
| 9 língua em todas | Propagação de rótulos | 2 | 2/2 | 0 |
| 9 língua em todas | Só entidade e tipo | 0 | 0/2 | 0 |
| 10 duas cenas com 2 pessoas em comum | Louvain | 2 | 2/2 | 1 (a 3ª pessoa da segunda cena entra no primeiro tema pela sobreposição) |
| 10 duas cenas com 2 pessoas em comum | Propagação de rótulos | 1 | 2/2 | 1 (as duas cenas no mesmo tema, 7 + 7) |
| 10 duas cenas com 2 pessoas em comum | Só entidade e tipo | 0 | 0/2 | 0 |
| 11 homônimos em cenas diferentes | Louvain | 2 | 2/2 | 0 |
| 11 homônimos | Propagação de rótulos | 2 | 2/2 | 0 |
| 11 homônimos | Só entidade e tipo | 0 | 0/2 | 0 |
| 14 dono em quase todos os fatos | Louvain | 3 | 3/3 | 0 |
| 14 dono em quase todos os fatos | Propagação de rótulos | 3 | 3/3 | 0 |
| 14 dono em quase todos os fatos | Só entidade e tipo | 0 | 0/3 | 0 |
| 7 grafo aleatório (30 pessoas, 300 fatos) | qualquer | 0 | — | 0 |
| 18 escala (6 cenas de 15 pessoas, 1 800 fatos) | Louvain | 6 | 6/6 | 0 (127 ms) |
| 18 escala | Propagação de rótulos | 6 | 6/6 | 0 (123 ms) |
| 18 escala | Só entidade e tipo | 0 | 0/6 | 0 (33 ms) |

Resolução do Louvain (mesmos casos): com 0,5 o caso 10 vira um tema só com as duas cenas (7/7); com 2,0 os casos 10 e 11 perdem todos os temas. A resolução 1,0 é a única testada que mantém as cenas separadas sem perder nenhuma.

Decisão: o Louvain com resolução 1,0 é o método escolhido. A propagação de rótulos é mais simples, mas junta as duas cenas do caso 10. O caso 10 mostra um custo real da sobreposição: a terceira pessoa entra no primeiro tema pela regra de 25 %, o que o critério de colagem desta tabela conta. A regra é a do brief; não foi alterada para esconder o caso.

Medições (sintéticos inventados, mesma execução dos testes, 3 CPUs de teste; números de uma execução):
| Caso | Tempo do construtor | Tamanho dos grupos |
| --- | --- | --- |
| 1 000 memórias, 300 entidades | 68 ms | 12 KB, 2 grupos |
| 10 000 memórias, 3 000 entidades | 2 211 ms | 118 KB, 4 grupos |
| 30 000 memórias, 3 000 entidades | 3 603 ms | 117 KB, 2 grupos |

Antes dos temas e do checkpoint completo, o mesmo caso de 10 000 memórias levava cerca de 320 ms. Esse aumento não foi otimizado: o Louvain e a segunda análise (checkpoint) são os suspeitos, e não foram perfilados separadamente. Um pedido com 10 000 memórias custa cerca de 2 s no construtor; isso é um limite a resolver antes de usar a rota com muitas memórias.

Serviço (mesma execução, inclui a montagem da resposta; os limites de nós, ligações e fatos não mudaram):
| Caso | Tempo | Tamanho |
| --- | --- | --- |
| 1 000 memórias, 300 entidades | 88 ms | 750 KB, 300 nós, sem corte |
| 10 000 memórias, 3 000 entidades | 243 ms | 2,1 MB, 1 000 nós (limite), `truncated` |
| 30 000 memórias, 3 000 entidades | 285 ms | 2,1 MB, 1 000 nós (limite), `truncated` |

Observe que o serviço mede 243 ms no caso de 10 000 memórias enquanto o construtor mede 2 211 ms: as duas medições não estão no mesmo trecho do pedido, e a diferença não foi explicada nesta etapa. Não há medição de cliente.

Sintéticos com teste (`MemoryMapGroupsTests`, `MemoryMapServiceFixesTests`): 1 jardineiro com 300 plantas (sem grupo de entidade); 2 professora com 40 alunos em 3 turmas; 3 dona de empresa com 12 clientes; 4 desenvolvedor com 25 projetos e 5 ferramentas (ferramenta sem grupo, projetos não colados); 5 pessoa com 30 episódios; 6 50 e 151 evidências repetidas (não formam grupo); 7 grafo aleatório (sem explosão); 8 cenas com tipos diferentes (um tema por cena); 9 entidade universal; 10 comunidades sobrepostas; 11 homônimos; 13 importação em um dia só (sem tema nem grupo de entidade); 14 dono em quase todos os fatos (nas cenas da comparação); 15 uma memória com 3 000 participantes (sem pares, sem grupo de entidade); 16 ordem embaralhada; 17 família de terceiro (não vira família do dono) — não testado; 12 relações encerradas — parcial (vínculo encerrado sai do grupo); 18 escala medida. Uma mutação do limite de dono de grupo de vínculo e uma da regra de pares (vínculo com duas pessoas) fizeram os testes falharem; uma mutação da detecção de transversais fez o caso 9 falhar; o código foi restaurado em cada caso.

Fontes (pesquisa em `artifacts/memimport/pesquisa-mapa.md`; abertas em 2026-12-24):
- Traag, Waltman, van Eck, "From Louvain to Leiden", https://arxiv.org/abs/1810.08473. Usada como referência do problema de comunidades mal conectadas. Os números de porcentagem vêm do resumo.
- Fortunato & Barthélemy, limite de resolução, https://arxiv.org/abs/physics/0607100. Usada como argumento contra partição por modularidade para grupos pequenos. Estimativa, não medida.
- Epasto, Lattanzi, Paes Leme (KDD 2017), "Ego-splitting Framework", https://research.google/pubs/ego-splitting-framework-from-non-overlapping-to-overlapping-clusters/. Usada só como base conceitual para sobreposição. O algoritmo não foi usado: exige clustering local e global.
- Microsoft GraphRAG, https://microsoft.github.io/graphrag/index/default_dataflow/. Usada como referência de hierarquia; o resumo por modelo não se aplica, porque o projeto não chama provedores de modelo.
- Neo4j GDS, Leiden, https://neo4j.com/docs/graph-data-science/current/algorithms/leiden/. Contraste: partição disjunta, sem sobreposição. Usada para o parâmetro de tamanho mínimo como ideia.
- Obsidian, visão de grafo, https://obsidian.md/help/plugins/graph. Precedente de visão local com profundidade e de grupos por busca. Não é precedente de agrupamento automático.
- Google Photos, grupos de rostos, https://support.google.com/photos/answer/6128838?hl=en. Mostra que o usuário precisa poder corrigir grupos. Não implementado (ver pendências).
- Apple Photos, Pessoas e Pets, https://support.apple.com/en-us/HT207103. Precedente parcial de rebaixar uma entidade sem apagá-la. A parte de coleções no Mac não foi verificada.
- Van Ham & Perer (InfoVis 2009), "Search, Show Context, Expand on Demand", https://dig.cmu.edu/publications/2009-doigraphs.html. Base da visão local e da expansão sob demanda ("+N"). Só o resumo foi lido.
- Balog & Kenter (ICTIR 2019), "Personal Knowledge Graphs", https://research.google/pubs/pub48375. Só enquadramento. O PDF não foi lido.
- Não usadas: Neo4j Bloom (a página não traz evidência), Shneiderman 1996 (não foi aberto).

Sem evidência nas fontes lidas: a estabilidade por checkpoint mensal, a exclusão do dono antes de medir, o vocabulário de vínculos, a lista de sinônimos de tipos, a regra de transversais (2× a mediana), os limiares de 60 % e 50 %, a margem de 20 % do destaque, os 40 caracteres do nome e a pontuação por fatos do destaque. São decisões de projeto, validadas só pelos sintéticos. Não há evidência de que Leiden puro seria melhor nesse tamanho. Leiden como linha de base não foi executado.

Feito no serviço nesta etapa: dono (marca, depois nome configurado único, senão `hasOwner = false`), fusões (cadeias, alvo ausente, ciclos, auto-ligações), data e fim dos fatos (`ended`, `timeText`, `timePrecision`), e a data da ligação de memórias igual à dos fatos. Testes: `MemoryMapServiceFixesTests` (dono configurado e ambíguo, alvo ausente com ciclo, auto-ligação) e a suíte filtrada `MemoryMap`: 62 aprovados, 0 falhas. Ainda não feito no serviço: limites (todas as entidades como nós compactos, cortes só de fatos e ligações, totais reais e busca no servidor), endpoint sob demanda de uma entidade, e medições de servidor desta etapa (a suíte não foi medida de novo). Mutação dos testes novos (reverter a regra e ver a falha) não foi executada.

Pendências deste trecho (o cliente não faz parte desta etapa):
- O serviço ainda não passa o peso: `MemoryMapService` monta cada `Claim` e cada `Bond` com o peso padrão 1. Logo, a regra de 0,5 para memórias incertas e a regra de certeza dos vínculos não valem no mapa real até o serviço ler a certeza de cada memória e da relação.
- O serviço passa `LastConfirmedAt ?? CreatedAt`. A regra "primeiro dia em que foi dita" pede a data da primeira evidência, que não é passada.
- A lista `KIND_WORDS` do cliente (`memoryMapLabels.ts`) serve para aparência (pessoa, animal, lugar, etc.), não para tipos de entidade. A lista de sinônimos de tipo do servidor ainda não é a mesma; não há teste que prove a concordância.
- Cliente: ler `groups`, `featured`, `node.group`; "Também em" no painel; lista por grupos; busca por nome de grupo. Não feito.
- Desempenho: 2,2 s no construtor com 10 000 memórias (ver medições). Não otimizado além do índice por pessoa.
- Correção pelo usuário e desligamento de grupos (sugestão das fontes sobre Google Photos e Apple). Não está no desenho do brief; a decisão é do proprietário.
- Histerese de vários meses: não implementada (a análise do checkpoint é uma só passagem).

## Referências

- Decisão de interface: protótipo aprovado em 2026-12-23, `artifacts/memory-map/approved-2026-12-23.html` (fora do repositório).
- Código: `backend/src/Aegis.Application/Memory/MemoryMapService.cs`, `MemoryMapContracts.cs`, `backend/src/Aegis.Api/Controllers/MemoryMapController.cs`.
- Consultas: `MemoryStore.LoadMapSourceAsync`, seis consultas sem rastreamento e sem consulta por nó.
