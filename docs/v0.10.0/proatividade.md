# Proatividade (v0.10.0, etapas 3 e 4)

O objetivo é a Aegis avisar do que importa sem ninguém pedir, e aprender o que não interessa pela conversa.

Exemplo de aceite (dados inventados): ela sabe que a proprietária está no último ano de Enfermagem. Por conta própria, pensa que pode haver uma prova obrigatória, procura a regra no site oficial, confere se vale para o caso e avisa do prazo. Se não valer, fica em silêncio e guarda o motivo.

## 1. Lições sobre avisos

O proprietário corrige falando: "isso é spam, não me avise mais disso", "esse tipo de aviso foi ótimo". Não há joinha obrigatório.

- A lição fica na tabela `notice_lessons`, separada da memória comum: texto curto nas palavras dele, a fonte (ou todas), a mensagem de origem e a data. Pode ser listada e apagada pela conversa.
- Entra em toda decisão de aviso. Nunca entra em conversa comum: o chat só a vê pela ferramenta, quando o assunto é aviso.
- A frase que só ensina sobre avisos não vira memória comum.
- A lição orienta o modelo. Ela não cria regra de código por palavra, remetente ou assunto.

## 2. Contexto pessoal nos avisos

As memórias comuns entram em todas as decisões de aviso que passam por modelo, pela busca nova (`MemoryClaimRetriever`), com autoria, dúvida e período. "Não puxa mais esse assunto" vale aqui.

## 3. Iniciativa

Uma fonte de Sentinel, `initiative`, uma rodada por dia. Três passos, com separação de dados por estrutura:

1. **Pensar.** Um modelo sem ferramentas lê memórias vigentes, planos em aberto, lembretes e compromissos próximos, as lições e os assuntos já investigados. Devolve até duas perguntas que valem pesquisa, cada uma com o motivo e as memórias que a sustentam, ou nenhuma.
   A rodada cabe em 40 mil caracteres: lembretes (até 12 mil), depois o que está perto no tempo (últimos 30 dias ou próximos 60, até 15 mil) e, com o resto, uma fatia de todas as outras memórias que anda a cada dia, agrupada por pessoa principal e com os planos abertos primeiro. Onde a fatia parou fica no cursor, junto do livro de assuntos; cursor antigo (só a lista) continua valendo. Com 1.500 memórias de cerca de 140 caracteres, todas passam em até 10 rodadas.
   O juiz não recebe o bloco inteiro: recebe as memórias que sustentam o assunto e o que a busca nova encontra para ele e a pergunta (até 6 mil caracteres).
2. **Investigar.** O pesquisador das tarefas programadas recebe **só a pergunta pública**. Nenhum dado pessoal vai para a busca. O código recusa pergunta que contenha nome de pessoa conhecida, e-mail, telefone ou endereço.
3. **Julgar.** Um modelo sem ferramentas cruza o que foi achado com o contexto pessoal: vale para ele? ele já sabe? muda algo que ele faria agora? Avisa em até 400 caracteres, dizendo por que pensou nisso e a fonte, ou fica em silêncio com motivo.

O registro dos assuntos (pergunta, resultado, motivo e quando rever) fica no cursor da fonte. Um assunto não volta antes da data de revisão. `sentinel_history` explica por que avisou ou calou.

Ela não envia mensagem, não compra, não cria compromisso e não entra em conta. Só pesquisa e avisa.

## 4. Referências

- [ChatGPT Pulse](https://openai.com/index/introducing-chatgpt-pulse/): pesquisa a partir de memória, histórico e retorno direto da pessoa.
- [Claude Duet, segundo o 9to5Mac](https://9to5mac.com/2026/10/21/anthropic-takes-on-chatgpt-dots-and-meta-muse-with-claude-duet/): usa a mesma memória do chat, avisa quando algo precisa da pessoa e pede permissão antes de agir.
- Limite: a página oficial dos dots recusou a leitura automática; não foi usada como fonte.
