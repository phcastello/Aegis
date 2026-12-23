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
  nodes:  [{ id, name, aliases[], kind, isOwner, createdAt, facts[], mentions[] }],
  links:  [{ id, from, to, label, ended, validFrom, validUntil, createdAt, certainty, facts[] }],
  unlinked: [Fact] }
Fact = { id, text, createdAt, validFrom, validUntil, saidBy, certainty }
```

`label` é o predicado bruto. O cliente converte os predicados genéricos em palavras. `saidBy` e `certainty` ficam nulos até a reescrita da memória.

`isOwner` usa o mesmo critério de `MemoryHybridRetriever`. A reescrita da memória deve trocar esse critério por uma marca explícita.

## Cliente

O motor do protótipo aprovado é o motor do app. O código dele foi movido para `packages/aegis-client/src/services/` com a menor mudança que TypeScript, Vue e dados reais pedem, dividido por assunto:

- `memoryMapEngine.ts`: o laço do protótipo (câmera 3D com rotação, voos, arrasto com mola, anel de foco com setas e "incerto", páginas de vizinhos "+N", painel com alça e três alturas, chegada, linha do tempo, busca que cresce da pílula, lista, Reorganizar, vibração, cuidado com bateria). Fecha tudo ao sair: ouvintes, temporizadores, contexto gráfico.
- `memoryMapShaders.ts`, `memoryMapGl.ts`, `memoryMapCanvas.ts`: shaders do protótipo, desenho em WebGL2 (com perda e volta de contexto) e o desenho 2D de reserva.
- `memoryMapLayout.ts`: posiciona as constelações separadas por espaço escuro, preenchendo a altura da tela, mais a nuvem de poeira.
- `memoryMapModel.ts`, `memoryMapScene.ts`: do JSON do servidor para o modelo e daí para o vocabulário do motor.
- `memoryMapLabels.ts`: palavras dos predicados, tipos (nomes em inglês do servidor e em português caem em poucos visuais; desconhecido fica neutro) e frases.
- `MemoryMapView.vue`: o HTML e o CSS do protótipo sob `.mm-root`, carregamento, estados e diálogo (fundo inerte, foco preso, foco devolvido).

Decisões:

- Grupos: comunidades sem o dono com pelo menos 3 estrelas ("Em torno de ..."); as demais por família de tipo (Pessoas, Lugares, Coisas e projetos, Eventos), cada uma com legenda.
- "Terminou" vem do servidor (`ended`) no mês atual; em meses passados vale `validUntil`.
- Certeza nula não mostra "certo". Sem `saidBy`, o painel mostra só a data.
- Memórias sem ligação são uma nuvem de poeira tênue com a legenda "Sem ligação" e a contagem; tocar abre a lista nessa seção.
- Sem Corrigir nem Esquecer: o mapa só lê. A primeira dica diz que as estrelas podem ser arrastadas.
- Áreas seguras vêm das margens do aparelho (`env(safe-area-inset-*)`), medidas por um elemento de prova.

## Referências

- Decisão de interface: protótipo aprovado em 2026-12-23, `artifacts/memory-map/approved-2026-12-23.html` (fora do repositório).
- Código: `backend/src/Aegis.Application/Memory/MemoryMapService.cs`, `MemoryMapContracts.cs`, `backend/src/Aegis.Api/Controllers/MemoryMapController.cs`.
- Consultas: `MemoryStore.LoadMapSourceAsync`, seis consultas sem rastreamento e sem consulta por nó.
