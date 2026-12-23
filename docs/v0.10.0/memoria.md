# Memória por afirmações (v0.10.0)

Contrato técnico do rework aprovado em 23/12/2026. O porquê, as falhas reproduzidas e as metas estão em
[Rework da memória](../propostas/memoria-rework.md). Este documento diz como. Decisões podem mudar com
evidência melhor: registre o motivo aqui.

**Regra que vale para todo o rework:** nenhum tratamento por assunto, nome, idioma ou construção de frase, nem no
código nem no prompt. Um teste que só passa com um caso especial está reprovado.

## 1. Decisões

| Decisão | Motivo |
|---|---|
| Evoluir `memory_records` por acréscimo, sem segunda base | A memória atual já é uma afirmação em texto com evidência. Voltar atrás é desligar a chave, sem copiar dados |
| Tudo novo atrás de `AEGIS_MEMORY_CLAIMS_ENABLED`, desligada por padrão | A troca em produção depende do proprietário |
| O texto da afirmação carrega a própria ressalva, além dos campos | Se a chave for desligada, "Segundo a Dalva, talvez…" continua dizendo isso |
| Versões na mesma tabela, com quando valia e quando a Aegis soube | Usa `CreatedAt` e `SupersededAt`, que já existem. Não exige tabelas temporais, ausentes no PostgreSQL 16 |
| O modelo decide a identidade entre opções oferecidas, e o código confere | Nome igual não prova que é a mesma pessoa |
| O código confere trechos citados, não palavras | Funciona com qualquer assunto e com verbo sem sujeito |

## 2. Dados

Migration única, só com acréscimos. Registros antigos ficam com os campos novos vazios, que significam "não informado".

**`memory_records`, campos novos**

| Campo | Conteúdo |
|---|---|
| `Mode` | `Actual` (é ou aconteceu) ou `Intended` (pretende, planeja, decidiu fazer) |
| `Certainty` | `Firm` ou `Tentative`, conforme quem afirma |
| `Basis` | `Stated` (declaração do proprietário), `Impression` (ele acha) ou `Reported` (ele conta o que outro disse) |
| `AttributedEntityId`, `AttributedText` | Quem disse, quando `Reported`. O texto guarda a cadeia, se houver |
| `Condition` | Condição de uma intenção, em texto |
| `TimeText`, `TimePrecision` | Expressão original e `Exact`, `Approximate` ou `Unknown` |
| `LineageId` | Agrupa as versões da mesma afirmação |
| `SupersessionKind` | `Correction` (nunca foi verdade) ou `Revision` (o que se sabia mudou) |
| `LastConfirmedAt` | Última vez que o proprietário afirmou. Busca e leitura não alteram |

**Tabelas novas**

| Tabela | Conteúdo |
|---|---|
| `memory_participants` | Afirmação, entidade (pode ser vazia), papel, menção original, trecho e mensagem que o sustentam, e o vínculo: `Resolved`, `Probable` ou `Pending` |
| `memory_claim_links` | Efeito de uma afirmação sobre outra (seção 5) |
| `memory_restrictions` | Não aprender, não mencionar, só nesta conversa e limite de esquecimento |
| `memory_context_exclusions` | Mensagens que deixam de ir a qualquer modelo |

**`memory_entities`, campos novos:** `IsOwner`, com no máximo uma entidade marcada, e `MergedIntoId`.

### 2.1. Dois tempos

- **Valia:** `ValidFrom` e `ValidUntil`.
- **A Aegis soube:** de `CreatedAt` até `SupersededAt`.

Encerrar um período não edita a linha. A versão antiga recebe `SupersededAt` e `Revision`, e uma nova, da mesma linhagem, traz o fim. "O que se sabia em janeiro" lê as linhas conhecidas naquela data. "O que valia em janeiro, com o que sei hoje" lê as linhas ativas.

### 2.2. Unir e separar pessoas

Unir aponta `MergedIntoId`, e a leitura segue o ponteiro. Nada muda de dono, então separar é limpar o ponteiro. Vínculos criados depois da união voltam a `Probable` na separação.

## 3. Aprendizado

O extrator recebe a mensagem, as falas recentes, as afirmações e as entidades candidatas, cada uma com uma referência curta e o bastante para distinguir homônimos.

Para cada afirmação ele devolve: texto, operação, modo, certeza, base, tempo, participantes com papel, efeitos sobre afirmações existentes e **o trecho e a mensagem que sustentam cada parte**.

O código aceita se:

1. o trecho principal está na mensagem atual e é do proprietário;
2. o trecho de cada participante está na mensagem atual ou em uma fala recente do proprietário;
3. a referência de entidade ou afirmação foi oferecida ao modelo;
4. nenhuma restrição ou esquecimento impede;
5. não há segredo.

Um participante sem sustentação vira `Pending`. A afirmação não é descartada por causa dele, e todo descarte tem motivo contado.

**Identidade**
- Mesma entidade só com referência escolhida pelo modelo. Homônimo novo cria outra entidade.
- Na dúvida, `Probable` ou `Pending`. Um pendente é reavaliado quando a menção ou a pessoa aparece de novo, respeitando correções e esquecimentos posteriores.
- Apelido contextual resolve a conversa e não é gravado. Apelido permanente exige declaração ou uso repetido, sem conflito, em conversas diferentes.
- O proprietário é `IsOwner`. O nome não participa de nenhuma decisão.

**Ordem.** A posição da mensagem de origem acompanha a gravação. Se uma versão posterior da mesma linhagem veio de mensagem mais nova, o resultado atrasado só acrescenta evidência.

**Repetição.** Duas afirmações são a mesma quando texto, participantes, modo, certeza, base e quem disse coincidem.

## 4. Relações e índices

`memory_relations` continua sendo gravada a partir das afirmações, só para as que são `Actual`, `Firm` e `Stated`. Ela alimenta o Neo4j e mantém a volta possível. A conversa recebe afirmações, nunca a relação solta. O Neo4j é comparado com a consulta por `memory_participants` antes de qualquer decisão sobre ele.

## 5. Intenções

Não há máquina de estados. Uma novidade aponta o efeito que teve sobre o que já se sabia:

| Efeito | Encerra a intenção |
|---|---|
| Refina, satisfaz a condição, realiza em parte, adia, aproxima | Não |
| Realiza, realiza por outro caminho, substitui, abandona | Sim, como versão nova |
| Contradiz | Não. O conflito fica visível |

Exemplo: "quero convidar quando ela voltar" e depois "ela me convidou para sábado". A segunda aproxima o objetivo e não realiza o convite. O encontro continua no futuro, com `Mode` `Intended`.

O código só aplica efeito sobre afirmação oferecida ao modelo e só encerra uma `Intended`.

## 6. Busca

1. **Foco**, por código: entidades citadas na frase e, se faltar, nas falas recentes. Limite de palavra, sem tamanho mínimo.
2. **Candidatas**: afirmações dos participantes em foco e busca textual. A semântica entra quando o caminho permite e as anteriores não bastam.
3. **Aprofundar** por participantes em comum quando a pergunta pede e ainda há orçamento de tempo e de itens. O orçamento é configurável, e não um número fixo de ligações.
4. **O proprietário nunca é ponto de partida automático.** Para perguntas sobre ele, `memory_search` recebe esse alvo como parâmetro.
5. **Entrega**: cada linha traz texto, quem disse, certeza, período e se está desatualizada. Se faltar espaço, sai a linha inteira.
6. **Situação**: encontrado, não encontrado, falhou ou em conflito. O modelo recebe a diferença.

`memory_search` consulta a frase do proprietário e a reformulação do modelo e junta os resultados.

## 7. Voz

1. A leitura local, sem provedor externo, corre junto com a montagem do pedido.
2. Sem lembrança pertinente, nada muda.
3. Com lembrança, o pedido espera o aceite **positivo** e sai com ela.
4. A decisão tem três resultados: dirigida, alheia e **indisponível**. No terceiro, a conversa segue como hoje, sem lembrança automática nova. A fala fica em quarentena para o aprendizado até haver sinal de que era para a Aegis, como a continuação da conversa.
5. Sem juiz paralelo, em outro provedor, o próprio pedido principal decide. Nesse caminho a lembrança entra por `memory_search`, depois do aceite.

## 8. Esquecimento e restrições

Esquecer apaga o conteúdo da afirmação e de todas as versões. Ficam identificadores, datas e o motivo.

No momento do pedido, enquanto o conteúdo ainda existe, o código procura nas conversas as mensagens que o repetem e guarda só os identificadores em `memory_context_exclusions`. Essas mensagens continuam visíveis ao proprietário e deixam de ir ao modelo principal, ao juiz, à segunda opinião, ao extrator, aos embeddings e aos resumos.

O limite de esquecimento guarda as entidades envolvidas e a data. Uma mensagem anterior a ela não ensina de novo sobre esse conjunto de participantes, mesmo que nunca tenha sido processada. Uma declaração nova ensina, salvo com "não aprender".

**Limite conhecido:** em um reprocessamento histórico, um fato antigo e independente sobre a mesma pessoa também fica de fora e precisa de revisão manual. Cópias de segurança anteriores ainda contêm o texto. Uma restauração reaplica as restrições antes de liberar a leitura.

Unir entidades soma as restrições. Separar mantém nas duas até o proprietário decidir.

## 9. Indicador

Um evento só nasce de mudança real no banco. Reforço, repetição e reenvio não geram "Guardou". Mensagem proativa não herda a atividade do turno de origem.

## 10. Volta

Desligar a chave volta à leitura e ao extrator antigos sobre a mesma tabela. O texto continua com a ressalva, os esquecidos não têm conteúdo a ressuscitar e os campos novos ficam guardados. O extrator antigo não pode editar afirmações com `Basis` preenchida, só criar novas.

## 11. Verificação

- Testes determinísticos primeiro, com os casos de controle das falhas reproduzidas.
- Orçamento pago do rework: US$ 2 no total, com registro de cada gasto.
- Cenários classificados antes de rodar: memória indispensável, complementar, irrelevante, enganosa e evidência insuficiente.
- Histórias contrafactuais: a mesma história com um só dado trocado, e a mesma pergunta.
- Contagem separada: esperadas, propostas, aceitas, persistidas, integralmente corretas e indevidas.
