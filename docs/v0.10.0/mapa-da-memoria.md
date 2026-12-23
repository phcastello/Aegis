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

## Referências

- Decisão de interface: protótipo aprovado em 2026-12-23, `artifacts/memory-map/approved-2026-12-23.html` (fora do repositório).
- Código: `backend/src/Aegis.Application/Memory/MemoryMapService.cs`, `MemoryMapContracts.cs`, `backend/src/Aegis.Api/Controllers/MemoryMapController.cs`.
- Consultas: `MemoryStore.LoadMapSourceAsync`, cinco consultas sem rastreamento e sem consulta por nó.
