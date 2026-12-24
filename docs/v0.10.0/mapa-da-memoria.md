# Mapa da memória

Tela somente leitura que mostra a memória ativa como um céu de estrelas e ligações.

## O que mostra

- Nós: pessoas, lugares e coisas citadas nas memórias ativas.
- Ligações: relações entre nós, com a palavra do predicado ou o texto curto do fato que as sustenta.
- Também citam: memórias que mencionam um nome sem formar ligação.
- Sem ligação: memórias que não entram em nenhum nó. Ficam visíveis como poeira e na lista.

## Limites

- No máximo 1.000 nós, 3.000 ligações e 5.000 fatos, do mais recente para o mais antigo.
- `truncated` é `true` quando algum limite cortou dados.
- Memórias esquecidas, substituídas e entidades aposentadas não saem do servidor em nenhum campo.
- Relações sem memória ativa de apoio não aparecem.
- Memórias com participantes resolvidos viram fatos dos nós deles; duas ou mais entidades resolvidas geram uma ligação por par (com o dono, quando ele participa), sem duplicar pares já ligados por relação.
- Participantes prováveis ou pendentes não criam nó, fato nem ligação.
- Menções exigem nome completo ou apelido por palavras inteiras, sem diferenciar acento nem maiúsculas. Nomes compartilhados por mais de uma entidade não geram menções.

## Contrato

`GET /api/memory/map`, com o mesmo acesso de `/api/chat`. A resposta vem com `Cache-Control: no-store`.

```
{ generatedAt, truncated,
  nodes:  [{ id, name, aliases[], kind, isOwner, createdAt, facts[], mentions[], group }],
  groups: [{ key, kind: "entity"|"relation"|"type", entityId?, label, members[] }],
  links:  [{ id, from, to, label, ended, validFrom, validUntil, createdAt, certainty, facts[] }],
  unlinked: [Fact] }
Fact = { id, text, createdAt, validFrom, validUntil, saidBy, certainty }
```

`label` é o predicado bruto. O cliente converte os predicados genéricos em palavras. `saidBy` e `certainty` ficam nulos até a reescrita da memória.

`isOwner` vem da marca `IsOwner` da entidade. O nome `Pedro` (`MemoryHybridRetriever.IsPersonalHub`) só vale quando nenhuma entidade está marcada.
`createdAt` de cada fato é o dia em que foi dito: `LastConfirmedAt ?? CreatedAt`. A ordem dos limites de fatos usa a mesma data.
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

- Grupos: o cliente ainda usa o agrupamento antigo (comunidades sem o dono, "Em torno de ..."; famílias de tipo). Pendente: passar a ler `groups` e `node.group`, como descrito em "Grupos" abaixo.
- "Terminou" vem do servidor (`ended`) no mês atual; em meses passados vale `validUntil`.
- Certeza nula não mostra "certo". Sem `saidBy`, o painel mostra só a data.
- Memórias sem ligação são uma nuvem de poeira tênue com a legenda "Sem ligação" e a contagem; tocar abre a lista nessa seção.
- Sem Corrigir nem Esquecer: o mapa só lê. A primeira dica diz que as estrelas podem ser arrastadas.
- Áreas seguras vêm das margens do aparelho (`env(safe-area-inset-*)`), medidas por um elemento de prova.

## Grupos (servidor)

Código: `backend/src/Aegis.Application/Memory/MemoryMapGroups.cs`, chamado por `MemoryMapService.Build`. Três coisas independentes: identidade (id da entidade), tipo semântico (`EntityType`, sem mudança) e grupos (derivados, podem se sobrepor). Nada é guardado no servidor. A mesma entrada dá os mesmos grupos em qualquer ordem.

Regras:
- **Dono fora da medição.** O dono é tirado do grafo antes de qualquer medida: um nó ligado a tudo apaga todas as medidas.
- **Peso.** Entre duas entidades que não são o dono, cada memória de participantes compartilhados vale `1/(participantes − 1)` para cada par. Uma relação soma 1 só quando nenhuma memória compartilhada apoia o par. Repetições da mesma afirmação (mesmo `ClaimIdentityHash`) contam uma vez, e a data usada é a da confirmação mais recente.
- **Satélite de e:** vizinho cujas ligações estão em pelo menos 50 % do seu peso total com `e`. Ferramenta usada por muitos projetos tem poucos satélites; um animal com as suas coisas tem muitos.
- **Pontuação de e:** `own` = memórias em que todos os participantes não-dono são `e` ou satélites de `e`; `days` = dias distintos dessas memórias. `score = √(own × days) + 0,5 × satélites`. Elegível com `own ≥ 5` e `days ≥ 3`. Pessoa importante com poucas ligações e muitos episódios entra por `own` e `days`.
- **Grupo de entidade** (até 8, do maior escore para o menor, empates por id): promovida com `score ≥ High (4,0)`. Membros: a própria entidade, seus satélites e vizinhos com pelo menos 25 % do peso no grupo. Cada entidade fica em no máximo 3 grupos de entidade (os de maior parte do peso). Memória com menos de 30 memórias não tem grupo de entidade.
- **Grupo de relação** (até 2): pessoas com o mesmo tipo de vínculo atual com o dono, quando são ao menos 4. Vocabulário de parentesco e amizade em português e inglês (`PAI`, `IRMÃO`, `CASADO`, `AMIGO`, `FRIEND_OF` etc.), usado como palavra e não como dado. Legendas "Família" e "Amigos". Vínculo encerrado sai do grupo, mas a pessoa e os fatos ficam. Família tem prioridade sobre amizade.
- **Grupo de tipo** (até 6): entidades do mesmo `EntityType` quando pelo menos 6 não são âncora de grupo de entidade. Legenda do tipo conhecido (pessoa, lugar, coisa, projeto, evento, animal); tipo desconhecido recebe o nome em maiúsculas e minúsculas, sem inventar plural.
- **Primeiro grupo de uma entidade** (onde a estrela fica): o próprio grupo se for âncora; senão o grupo de entidade com maior parte do peso entre os grupos de que é membro; senão o de relação; senão o de tipo; senão nenhum (famílias do cliente).
- **Chaves estáveis:** `e:<id>`, `r:<family|friends>`, `t:<tipo>`.

Estabilidade sem estado guardado:
- Checkpoint = dia 1 do mês corrente (UTC). Os escores do checkpoint usam só as memórias contadas antes dele e as relações criadas antes dele. Âncoras promovidas no checkpoint (`score ≥ High`) ficam enquanto o escore atual for `≥ Low (0,7 × High)`. Uma âncora nova precisa de `High` agora.
- A ordem dos grupos: primeiro a do checkpoint, depois as novas pelo escore atual.
- Teste: adicionar ou remover uma memória ou uma ligação entre entidades fora de qualquer grupo não muda nenhum outro grupo.
- Limite: a promoção no checkpoint não é recalculada a partir de checkpoints anteriores (uma única passagem). Uma entidade que foi promovida há dois meses e caiu no mês anterior pode sair sem histerese mais longa. Não testado.

Limites de medição (sintéticos, em `MemoryMapGroupsTests`): ver "Medições" abaixo.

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

Sem evidência nas fontes lidas: a estabilidade por checkpoint mensal, a exclusão do dono antes de medir, os grupos de relação por vocabulário e os grupos por tipo. São decisões de projeto, validadas só pelos sintéticos. Não há evidência de que Leiden puro seria melhor nesse tamanho. Leiden como linha de base não foi executado.

Medições (sintéticos inventados, Docker de teste, 3 CPUs; números de uma execução):

| Caso | Tempo | Tamanho |
| --- | --- | --- |
| Serviço, 1 000 memórias, 300 entidades | 115 ms | 729 KB de JSON, 300 nós |
| Serviço, 10 000 memórias, 3 000 entidades | 257 ms | 2,1 MB, 1 000 nós (limite), `truncated` |
| Serviço, 30 000 memórias, 3 000 entidades | 626 ms | 2,1 MB, 1 000 nós (limite), `truncated` |
| Construtor puro, 1 000 memórias, 300 entidades | 36 ms | grupos 12 KB |
| Construtor puro, 10 000 memórias, 3 000 entidades | 321 ms | grupos 118 KB |
| Construtor puro, 30 000 memórias, 3 000 entidades | 1 123 ms | grupos 117 KB |

Os limites de nós, ligações e fatos não foram alterados: a medição não justificou subir nenhum deles.

Sintéticos (`MemoryMapGroupsTests`, `MemoryMapServiceFixesTests`): jardineiro com 300 plantas, professora com 40 alunos em 3 turmas, dona de empresa com 12 clientes, desenvolvedor com 25 projetos e 5 ferramentas, pessoa com 30 episódios, 50 evidências repetidas, grafo aleatório, dono marcado e nome, entidade unida, datas, ordem de entrada, estabilidade. Uma mutação (limite de grupo de relação de 4 para 3) fez o teste de família falhar; o código foi restaurado.

Pendências:
- Cliente: ler `groups` e `node.group`; "Também em" no painel; lista por grupos; busca por nome de grupo; posição por id. Não feito nesta etapa.
- Correção pelo usuário e desligamento de grupos (sugestão das fontes sobre Google Photos e Apple). Não está no desenho do brief; a decisão é do proprietário.
- Histerese de vários meses e o uso de `months(e)`: não implementados (o escore não usa meses).

## Referências

- Decisão de interface: protótipo aprovado em 2026-12-23, `artifacts/memory-map/approved-2026-12-23.html` (fora do repositório).
- Código: `backend/src/Aegis.Application/Memory/MemoryMapService.cs`, `MemoryMapContracts.cs`, `backend/src/Aegis.Api/Controllers/MemoryMapController.cs`.
- Consultas: `MemoryStore.LoadMapSourceAsync`, seis consultas sem rastreamento e sem consulta por nó.
