# Mapa da memória

Tela somente leitura que mostra a memória ativa como um céu de estrelas e ligações.

## O que mostra

- Nós: pessoas, lugares e coisas citadas nas memórias ativas.
- Ligações: relações entre nós, com a palavra do predicado ou o texto curto do fato que as sustenta.
- Também citam: memórias que mencionam um nome sem formar ligação.
- Sem ligação: memórias que não entram em nenhum nó. Ficam visíveis como poeira e na lista.

## Limites

- Todas as entidades válidas viram nós compactos (sem fatos quando cortados). No máximo 3.000 ligações e 5.000 fatos desenhados, do mais recente para o mais antigo.
- Grupos, contagens e totais são calculados antes de qualquer corte; o corte afeta só fatos e ligações desenhadas. O armazenamento lê toda a memória ativa para o mapa (`LoadFullMapSourceAsync`); a leitura com teto de 5.000 fatos e 3.000 ligações continua só para os Sentinels (`LoadMapSourceAsync`).
- Totais reais: `totalFacts` e `totalLinks` na resposta; `factCount` e `linkCount` em cada nó. O que o corte tirou se carrega por entidade (`GET /api/memory/map/entities/{id}`, até 2.000 fatos e 2.000 ligações, com `truncated`) ou se acha pela busca do servidor (`GET /api/memory/map/search?q=`, até 50 entidades por nome ou apelido e 50 fatos por texto).
- Uma memória com mais de 12 pessoas além do dono não desenha ligações (3.000 participantes dariam 3.000 linhas, ou 4,5 milhões de pares no grafo); continua sendo fato de cada uma e entra na contagem.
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
Fact = { id, text, createdAt, validFrom, validUntil, saidBy, certainty, ended, timeText, timePrecision, firstToldAt, mode, when }
```

Campos aditivos desta etapa: `totalFacts`, `totalLinks` (resposta); `factCount`, `linkCount` (nó); `firstToldAt` (fato). Rotas novas, com o mesmo acesso e `no-store`:

```
GET /api/memory/map/entities/{id} -> { id, facts[], mentions[], links[], truncated }   (404 se a entidade não existe; um id fundido responde pela entidade final)
GET /api/memory/map/search?q=     -> { entities: [id], facts: [{ fact, entities: [id] }] }   (q com menos de 2 letras responde vazio)
```

A busca compara nomes e apelidos sem acento nem maiúsculas; o texto dos fatos é comparado só sem maiúsculas (o PostgreSQL do projeto não tem `unaccent`), então "joao" não acha "João" no texto de um fato, mas acha o nome. A rota de uma entidade lê toda a memória como o mapa e custa o mesmo.

`label` é o predicado bruto. O cliente converte os predicados genéricos em palavras. `saidBy` e `certainty` ficam nulos até a reescrita da memória.

`isOwner` vem da marca `IsOwner` da entidade. Sem entidade marcada, vale o nome configurado (`AEGIS_OWNER_NAME`) somente quando exatamente uma entidade o tem (sem distinguir maiúsculas). Sem dono, `hasOwner` é `false`, não há grupos de entidade, tema nem vínculo, e o mapa mostra só os grupos de tipo e as famílias. O nome `Pedro` do padrão de configuração não é mais usado pelo mapa.
`createdAt` de cada fato é a última vez em que foi dito: `LastConfirmedAt ?? CreatedAt`. A ordem dos limites de fatos usa a mesma data. Para os grupos, cada afirmação conta um dia só: o dia da primeira vez em que foi dita, e a repetição não acrescenta dias. Esse dia é o menor `ObservedAt` das evidências da memória (`memory_evidence`), lido numa única consulta agrupada; sem evidência vale `LastConfirmedAt ?? CreatedAt`. Uma história importada de uma vez tem `CreatedAt` igual ao dia da importação, e por isso `CreatedAt` não serve para contar dias: ele só entra no checkpoint mensal (o que o mapa sabia no dia 1). Erro da tentativa anterior, corrigido: o serviço passava `CreatedAt` como primeiro dia, e o conjunto 13 (tudo importado num dia, evidência em dois anos) nunca formaria grupos.
`ended` é `true` quando `validUntil` já passou, exceto numa intenção: ela termina só com um desfecho (realizou, cancelou, substituiu). Numa intenção, `validFrom`, `validUntil` e `timeText` vêm nulos: o período previsto está em `when`. `mode` é `actual`, `intended` ou nulo (legado). `timeText` e `timePrecision` (`Exact`, `Approximate`, `Unknown`) dizem quando o fato aconteceu, quando a memória os tem.
Ligações entre a mesma entidade (ou entre duas entidades que se fundiram) não aparecem. Ligações derivadas de memórias usam a mesma data de "última vez dito" dos fatos.
`groups` e `node.group` são aditivos: apps antigos os ignoram. Ver "Grupos" abaixo.

## Cliente

O motor do protótipo aprovado é o motor do app. O código dele foi movido para `packages/aegis-client/src/services/` com a menor mudança que TypeScript, Vue e dados reais pedem, dividido por assunto:

- `memoryMapEngine.ts`: o laço do protótipo (câmera sempre de frente, com profundidade e um balanço lento, sem gesto que incline o céu, voos, arrasto com mola, anel de foco com setas e "incerto", páginas de vizinhos "+N", painel com alça e três alturas, chegada, linha do tempo, busca que cresce da pílula, lista, Reorganizar, vibração, cuidado com bateria). Fecha tudo ao sair: ouvintes, temporizadores, contexto gráfico.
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
- A legenda de um grupo só aparece enquanto alguma estrela dele está na tela. O texto da relação embaixo de um nome é cortado com reticências quando não cabe; nunca é espremido.
- Dois toques no vazio voltam a mostrar o céu inteiro.
- Painel da estrela: "Também em: ..." com um botão por grupo (os mesmos botões abrem o grupo); a mesma estrela aparece uma vez no céu. As ligações do painel incluem vizinhas que ainda esperam fora do céu; tocar numa delas a desenha.
- Lista: com grupos do servidor, uma seção por grupo (a estrela aparece em cada grupo dela); quem não tem grupo do servidor aparece sob a família. O total conta cada estrela uma vez. Sem grupos do servidor, a lista é por tipo, como antes. As linhas fora da tela não são desenhadas pelo navegador (`content-visibility`), e só as primeiras ganham animação de entrada.
- Busca: acha estrelas (nome e apelido, também as que não estão desenhadas) e nomes de grupos (até três, em destaque primeiro); escolher um grupo o abre. Ela vale para o mês escolhido na linha do tempo e não depende de a estrela estar desenhada.
- Posição semeada pelo id: o ponto de partida de cada estrela, a profundidade e a fase da oscilação vêm de um hash do id e da chave do grupo, e a ordem e a profundidade das constelações vêm do hash da chave; a posição no vetor não conta. Teste: a mesma estrela cai no mesmo lugar com a lista invertida. Limites: o relaxamento depende do tamanho do grupo, então um grupo que ganha uma estrela se reacomoda por inteiro, e a vizinhança muda de lugar quando o empacotamento das constelações muda.
- Datas do fato, em palavras: `when` (frase pronta do servidor: "Previsto para ...", "Realizado", "Cancelado", "Desde ...", "De ... a ...", "Aconteceu em ..." só para `Actual` com início e fim passados, "Quando: <timeText>"). Sem `when` (servidor antigo), "Quando: ..." com `timeText` ou `validFrom`, nunca "Aconteceu". "Contado em ..." (primeira vez, `firstToldAt`) com "contado de novo em ..." quando a última é outra, e "Terminou em ..."/"Já não vale" (`ended` ou `validUntil` passado), com o fato esmaecido. A linha do tempo usa o mês da primeira vez em que foi dito, então uma história importada de uma vez não parece recente. Sem `firstToldAt` o painel diz o que dizia antes ("... contou · mês").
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
- **Dia da memória.** Cada memória dá um dia: o da primeira evidência (`Claim.FirstTold`, vindo do serviço), senão a última vez dita. O checkpoint usa outra data, a do registro (`Claim.Created`, o `CreatedAt` da memória).
- **Satélite de e:** vizinho cujas ligações estão em pelo menos 50 % do seu peso total com `e`.
- **Pontuação de e:** `own` = soma dos pesos das memórias em que todos os participantes não-dono são `e` ou satélites; `days` = dias distintos dessas memórias. `score = √(own × days) + 0,5 × satélites`. Elegível com `own ≥ 5` e `days ≥ 3`.
- **Grupo de entidade** (sem limite de quantidade): promovida com `score ≥ High (4,0)`. Membros: a própria entidade, seus satélites e vizinhos com pelo menos 25 % do peso no grupo. Cada entidade fica em no máximo 3 grupos de entidade. Memória com menos de 30 memórias não tem grupo de entidade.
- **Tema** (comunidade de tipos diferentes sem dono único). Detecção: Louvain determinístico (nós em ordem de id, passes fixos, resolução 1,0 como modelo nulo da modularidade), seguido da divisão de cada comunidade em suas partes conexas. Transversais (entidades com pelo menos 12 vizinhos e pelo menos o dobro da mediana de vizinhos, contada só entre entidades com 2 ou mais vizinhos, por exemplo uma língua ou uma ferramenta; a versão anterior contava as folhas na mediana e uma professora com 40 alunos transformava todo mundo em transversal, e o piso de 12 impede que apagar uma entidade distante mude o resultado) ficam fora da partição e entram depois na comunidade onde está a maior parte do peso delas. Critérios para ser tema: pelo menos 5 entidades; pelo menos 2 tipos diferentes; pelo menos 60 % do peso dos membros fica dentro (sem contar o peso nos transversais); fatos de pelo menos 3 dias (memórias com dois ou mais membros, todos dentro da comunidade); nenhum grupo de entidade com 70 % ou mais dos membros; nome confiável. Nome: a entidade com mais peso interno quando toca metade dos membros; senão "A e B" quando as duas cobrem pelo menos 40 %; senão não há tema. Nome com mais de 40 caracteres é cortado com reticências. Sobreposição: entidade com pelo menos 25 % do peso dentro de outro tema também aparece nele (os transversais não contam para isso). Chave: `c:<id do membro mais forte>`.
- **Grupo de vínculo** (sem limite): pessoas com o mesmo tipo de vínculo atual com o dono, quando são ao menos 4. Um vínculo conta quando é relação com o dono ou uma memória com exatamente duas pessoas, o dono e a outra, de peso 1. Vocabulário pequeno normaliza os tipos (família, amigos, parceiros, trabalho, estudo, vizinhos, cuidado); outro predicado forma seu próprio tipo com as palavras dele. Vínculo encerrado sai do grupo, mas a pessoa e os fatos ficam. Família tem prioridade. Palavras do vocabulário de vínculos ("irmã", "amigo", "colega") valem para qualquer tipo, porque "minhas irmãs" pode estar guardado como grupo. Outra palavra só forma vínculo quando o membro é pessoa ou animal: o que o dono usou, jogou ou comprou é agrupado pelo próprio tipo.
- **Grupo de tipo** (sem limite): entidades do mesmo tipo, sem as âncoras de grupo de entidade, quando são pelo menos 6. A lista de palavras é uma só para servidor e cliente: `KIND_WORDS` em `memoryMapLabels.ts` (pessoa, animal, projeto, lugar, coisa, evento, organização, com palavras em português e inglês, singular e plural), copiada em `MemoryMapGroups.KindFamilies`. Palavra da lista dá a chave da família (`t:PERSON`, `t:PET`, `t:PROJECT`, `t:PLACE`, `t:THING`, `t:EVENT`, `t:ORGANIZATION`), com a mesma dobra do cliente (sem acento, minúsculas, só letras: `VIDEO_GAME`, `Jogo` e `game` caem em `t:THING`). Tipo desconhecido forma o próprio grupo, com as palavras dele (`t:GARDEN_PLANT`) e a legenda em maiúsculas e minúsculas, sem adivinhar plural. A copia é conferida por teste (`MemoryMapKindWordsTests`), que lê o arquivo do cliente e falha se as listas diferirem. Custo: a família de coisas é grossa (jogo, ferramenta e livro são coisas), como o visual do cliente já era; o backend não pode embutir um arquivo de fora de `backend/`, porque a imagem de produção usa `backend/` como contexto.
- **Grupos em destaque (`featured`).** Doze no total. Só pelos fatos, os tipos amplos ocupariam quase tudo em qualquer memória grande e esconderiam o que é próprio dela. Por isso há lugares reservados: até 5 grupos de entidade (contam os fatos em que a própria entidade participa), até 2 de vínculo e até 2 temas que não contenham uma entidade já destacada. Os lugares que sobram vão para os grupos com mais fatos atuais. Em cada parte, quem já estava em destaque no checkpoint mantém o último lugar, a menos que o desafiante tenha 20% mais fatos.

Por que 12 (decisão de projeto, sem fonte): a névoa do shader tem 12 cores, e no celular só poucas legendas cabem ao mesmo tempo (ver as medições do cliente). Grupos existentes pelo serviço sintético, mesmo gerador de 1 000, 10 000 e 30 000 memórias: cerca de 30, 250 e 1 700 (os do gerador aleatório; um caso real tem bem menos), então 12 destaques são 40 %, 5 % e menos de 1 % dos grupos. A medida que importa é que o céu continue legível com 12 legendas e que todos os grupos sigam alcançáveis pela lista e pela busca; o número não foi comparado com outros valores em tela real.
- **Primeiro grupo de uma entidade** (onde a estrela fica): o próprio grupo se for âncora; senão o grupo de entidade ou tema com maior parte do peso; senão o de vínculo; senão o de tipo; senão nenhum (famílias do cliente).
- **Chaves estáveis:** `e:<id>`, `c:<id>`, `b:<vínculo>`, `t:<tipo>`.

Estabilidade sem estado guardado:
- Checkpoint = dia 1 do mês corrente (UTC). O mapa roda a mesma análise sobre as memórias ditas antes dele e as relações criadas antes dele. Âncoras e temas promovidos no checkpoint ficam enquanto passam num limiar mais baixo (âncora `≥ Low (0,7 × High)`; tema com 50 % de peso dentro, em vez de 60 %), e um tema novo do mês casa com o antigo quando metade dos membros coincide. O décimo segundo lugar em destaque também tem margem de 20 %.
- Testado (`MemoryMapGroupsTests`, `MemoryMapStabilityTests`): entidade clara mantém chave e membros com a virada do mês; fato irrelevante e entidade isolada que chegam; duas comunidades que ganham uma ligação (chaves e membros dos temas iguais, os outros grupos iguais e na mesma ordem); entidade promovida no checkpoint que cai abaixo da barra de quem chega (sem checkpoint, o mesmo caso não promove); desafiante do último lugar em destaque (perde com 19 contra 18, ganha com 22, margem de 20 %); importação antiga (evidência de dois anos, registrada hoje); correção que troca uma estudante de turma; esquecimento de uma entidade importante; fim de uma relação de família. Em cada um, os grupos não tocados mantêm chave, membros e ordem. Ordem de entrada não muda nada.
- Limite: a análise do checkpoint é uma só passagem; não há histerese de vários meses. Correções e esquecimentos reescrevem o checkpoint, e a virada do mês pode mudar grupos. É redução de mudanças injustificadas, não garantia.
- Limites achados pelos testes: a mediana de vizinhos é global, então uma mudança grande no resto da memória pode mover o limite dos transversais (o piso de 12 reduz isso); a promoção só olha o mês corrente e o anterior ao checkpoint.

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

Medições do servidor (conjunto 18, dados inventados: 3 000 entidades, 30 em torno de um dono, ruído aleatório; build de depuração dentro do contêiner de teste com 3 CPUs, com baixa prioridade e PostgreSQL descartável; as execuções oscilam bastante com a carga da máquina, então valem como ordem de grandeza; Release não foi medido).

Construtor puro (`MemoryMapGroupsTests.Scale_of_the_pure_builder_is_measured`, execução isolada, a frio):

| Caso | Antes | Depois | Tamanho dos grupos |
| --- | --- | --- | --- |
| 1 000 memórias, 300 entidades | 68 ms | 28 ms | 12 KB, 2 grupos |
| 10 000 memórias, 3 000 entidades | 2 044 a 2 211 ms | 672 ms | 118 KB, 5 grupos |
| 30 000 memórias, 3 000 entidades | 3 603 a 5 084 ms | 1 967 ms | 117 KB, 2 grupos |

O que custava os 2,2 s (perfil com marcas de tempo por etapa, caso de 10 000 memórias, as duas análises somadas, 3 747 ms no total): 1 669 ms eram o primeiro grupo de cada entidade e os fatos em destaque (cada entidade era comparada com todos os grupos e cada grupo lia todas as memórias: 249 grupos × 10 000 memórias); 673 ms o Louvain (dicionário e ordenação por nó); 311 ms a avaliação dos temas (para cada comunidade, contava a interseção com todos os grupos de entidade); 160 ms a leitura das palavras de vínculo (uma expressão regular por memória). Correções: lista de grupos candidatos por entidade e contagem de fatos de todos os grupos numa passada só; vizinhança em vetores planos no Louvain; contagem de sobreposição por entidade; tipo e palavra de vínculo calculados uma vez por texto distinto; mediana de vizinhos sem as folhas. O resultado dos testes de cenas e de comparação não mudou.

Serviço completo (`MemoryMapServiceFixesTests.Scale_of_the_map_service_is_measured`, só a montagem em memória, execução isolada):

| Caso | Tempo | JSON cru | Nós / ligações / grupos |
| --- | --- | --- | --- |
| 1 000 memórias, 300 entidades | 42 ms | 0,9 MB | 300 / 299 / 29 |
| 10 000 memórias, 3 000 entidades | 587 ms | 5,5 MB | 2 990 / 2 989 / 249 (`truncated`) |
| 30 000 memórias, 3 000 entidades | 2 227 ms | 5,8 MB | 3 001 / 3 000 / 1 711 (`truncated`) |

O número antigo do serviço (243 ms com 10 000) media o mapa antigo, com no máximo 1 000 nós e só os fatos cortados; hoje todos os nós seguem e os grupos leem tudo, por isso a medição mudou de natureza.

Pedido completo com PostgreSQL (`MemoryMapPostgresTests.Scale_of_load_groups_and_response_is_measured_on_postgres`: leitura de `LoadFullMapSourceAsync`, montagem com grupos, serialização; segunda rodada, JIT quente; alocação medida pelo coletor; execução isolada):

| Caso | Leitura | Montagem e grupos | Serialização | Total | JSON cru / gzip | Alocado |
| --- | --- | --- | --- | --- | --- | --- |
| 1 000 / 300 | 352 ms | 48 a 215 ms | 12 ms | 0,4 a 0,6 s | 0,99 MB / 174 KB | 13 MB |
| 10 000 / 3 000 | 794 ms | 764 ms | 49 ms | 1 607 ms | 5,8 MB / 1,14 MB | 154 MB |
| 30 000 / 3 000 | 1 324 ms | 2 025 ms | 109 ms | 3 458 ms | 6,1 MB / 1,16 MB | 343 MB |

A meta de menos de 500 ms com 10 000 memórias (leitura, grupos e resposta) NÃO foi atingida neste ambiente: 1,6 s em depuração. A parte dos grupos caiu de 2,2 s para cerca de 0,7 s e a serialização é pequena; o que sobrou é a leitura (cerca de 0,8 s: as consultas somam cerca de 0,25 s no PostgreSQL, dos quais 0,1 a 0,2 s são os participantes, e o resto é a materialização de 25 000 participantes, 10 000 memórias e 10 000 evidências pelo EF) e a segunda análise do checkpoint. Não medido: Release, PostgreSQL de produção. Ideias não feitas, por custo contra benefício: cache em memória por versão dos dados (uma consulta de contagem e data máxima por tabela, invalidada pela hora por causa de `ended` e do checkpoint) e leitura mais magra de participantes. A medição pede o cache quando houver uso repetido; hoje o mapa só roda ao abrir a tela.

Tamanho da resposta: 5,8 MB crus e 1,1 MB comprimidos com 10 000 memórias, porque os 3 000 nós carregam até 5 000 fatos. Com gzip na rota o celular recebe o equivalente a 1 MB.

Sintéticos com teste (`MemoryMapGroupsTests`, `MemoryMapServiceFixesTests`, `MemoryMapStabilityTests`): 1 jardineiro com 300 plantas (sem grupo de entidade); 2 professora com 40 alunos em 3 turmas; 3 dona de empresa com 12 clientes; 4 desenvolvedor com 25 projetos e 5 ferramentas (ferramenta sem grupo, projetos não colados); 5 pessoa com 30 episódios; 6 50 e 151 evidências repetidas (não formam grupo); 7 grafo aleatório (sem explosão); 8 cenas com tipos diferentes (um tema por cena); 9 entidade universal; 10 comunidades sobrepostas; 11 homônimos; 12 relações encerradas (seis de nove encerradas: sem grupo de vínculo, mas as nove pessoas, as nove ligações marcadas e os fatos continuam; com oito vínculos e dois encerrados, o grupo `b:family` tem exatamente os seis atuais); 13 importação em um dia só, com evidência de dois anos (forma tema e grupo de entidade; sem evidência não forma) e, no pure builder, tudo registrado na mesma hora; 14 dono em quase todos os fatos (nas cenas da comparação); 15 uma memória com 3 000 participantes (sem pares, sem grupo de entidade; no serviço, 12 pessoas desenham 12 ligações e 13 desenham nenhuma); 16 ordem embaralhada; 17 família de terceiro (não vira família do dono); 18 escala medida. Mutações executadas juntas numa rodada e revertidas: dia de contagem passado como `CreatedAt` (falhou o conjunto 13 no serviço), limite de 12 participantes tirado do serviço (falhou o caso de 13), checkpoint pelo dia dito em vez do registro e margem do último lugar em destaque em 0 (falharam os dois testes de estabilidade; não separei qual mutação derrubou qual). Mutações antigas: limite de dono de grupo de vínculo, regra de pares do vínculo e detecção de transversais, cada uma fez um teste falhar.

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

Feito no serviço: dono (marca, depois nome configurado único, senão `hasOwner = false`), fusões (cadeias, alvo ausente, ciclos, auto-ligações), datas do fato (`ended`, `timeText`, `timePrecision`, `firstToldAt`), peso das memórias e dos vínculos pela certeza, primeiro dia pela evidência, leitura completa com cortes só no que se desenha, totais reais, rota de uma entidade, busca no servidor, limite de 12 participantes também nas ligações do serviço, lista de palavras de tipo igual à do cliente e testada. Testes: filtro `MemoryMap|Initiative|Sentinel`, 366 aprovados, 0 falhas, 0 ignorados (inclui PostgreSQL descartável).

Pendências:
- Meta de desempenho: não atingida (1,6 s com 10 000 memórias em depuração; ver as medições). Release e PostgreSQL de produção não medidos. Cache por versão não feito.
- Os nomes `IsPersonalHub` e similares não estão mais no caminho do mapa. Usos do nome fora do mapa, achados e não tocados: `MemoryHybridRetriever.PersonalHubName` ("Pedro"), que é o padrão de `AEGIS_OWNER_NAME` em `Aegis.Infrastructure/DependencyInjection.cs`, e as comparações com o nome "Pedro" em `MemoryAutomaticIngestionService.cs` (linhas 303 a 309). O mapa só lê `options.OwnerName` quando nenhuma entidade tem a marca de dono.
- A lista de palavras de tipo existe em duas cópias (cliente e servidor), conferidas por um teste que lê o arquivo do cliente; o backend não pode embutir o arquivo porque a imagem usa `backend/` como contexto. Mudar um lado e não o outro falha o teste.
- A busca de texto de fato distingue acento (sem `unaccent` no PostgreSQL). O nome e o apelido não.
- A rota de uma entidade lê toda a memória, como o mapa. Se virar gargalo, ler só o que toca a entidade.
- Correção pelo usuário e desligamento de grupos (sugestão das fontes sobre Google Photos e Apple). Não está no desenho do brief; a decisão é do proprietário.
- Histerese de vários meses: não implementada (a análise do checkpoint é uma só passagem).

## Referências

- Decisão de interface: protótipo aprovado em 2026-12-23, `artifacts/memory-map/approved-2026-12-23.html` (fora do repositório).
- Código: `backend/src/Aegis.Application/Memory/MemoryMapService.cs`, `MemoryMapContracts.cs`, `backend/src/Aegis.Api/Controllers/MemoryMapController.cs`.
- Consultas: `MemoryStore.LoadFullMapSourceAsync` (mapa; sem teto) e `LoadMapSourceAsync` (Sentinels; com teto), consultas sem rastreamento e sem consulta por nó, mais uma agrupada para o primeiro dia de cada memória. Busca: `MemoryStore.SearchMapAsync`.

## Conferência com uma memória real grande

Resposta do servidor sobre uma memória com 854 entidades, 1.424 afirmações ativas e 890 ligações, em uma cópia isolada do banco: 0,40 a 0,53 s com o processo aquecido (4,7 s na primeira vez, com a compilação do .NET), 2,3 MB em JSON e 0,54 MB com gzip. Na tela, em navegador sem GPU, do pedido ao primeiro desenho foram 1,2 s em tamanho de celular.

O brilho de cada estrela é relativo à que tem mais fatos. Com o limite fixo anterior (14 fatos), os grupos de uma memória grande viravam manchas brancas no celular.
