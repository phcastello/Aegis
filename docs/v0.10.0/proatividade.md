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

Uma fonte de Sentinel, `initiative`. Ela não olha num horário fixo. Uma checagem barata, só em código, roda a cada 20 minutos e decide se há motivo para olhar; só então um modelo pensa, pesquisa e julga. Cada olhada tem três passos, com separação de dados por estrutura:

1. **Pensar.** Um modelo sem ferramentas lê memórias vigentes, planos em aberto, lembretes e compromissos próximos, as lições e os assuntos já investigados. Devolve até duas perguntas que valem pesquisa, cada uma com o motivo e as memórias que a sustentam, ou nenhuma.
   A olhada de rotina cabe em 40 mil caracteres: lembretes (até 12 mil), depois o que está perto no tempo (últimos 30 dias ou próximos 60, até 15 mil) e, com o resto, uma fatia de todas as outras memórias que anda a cada rotina, agrupada por pessoa principal e com os planos abertos primeiro. As olhadas por motivo leem só o que o motivo pede: novidade (memórias novas até 6 mil e lembretes até 3 mil), data que chega (memórias perto no tempo até 6 mil e lembretes até 3 mil), começo do dia (lembretes das próximas 48 horas até 8 mil) e revisão (só os assuntos vencidos, pelo registro).
   O modelo também recebe `lookReason` (por que esta olhada existe) e `followed`: os assuntos que ele já acompanha numa tarefa ou outro acompanhamento. Não pergunta sobre eles de novo. Onde a fatia parou fica no cursor, junto do livro de assuntos; cursor antigo (só a lista) continua valendo. Com 1.500 memórias de cerca de 140 caracteres, todas passam em até 10 rodadas.
   O juiz não recebe o bloco inteiro: recebe as memórias que sustentam o assunto e o que a busca nova encontra para ele e a pergunta (até 6 mil caracteres).
2. **Investigar.** O pesquisador das tarefas programadas recebe **só a pergunta pública**. Nenhum dado pessoal vai para a busca. O código recusa pergunta que contenha nome completo de pessoa conhecida, ou um primeiro nome conhecido escrito com inicial maiúscula (também no início da frase; interrogativas e artigos como "Qual" ou "Como" nunca contam como nome), e-mail, telefone (com DDD, código de país, `98765-4321`, `11987654321` ou `+351 912 345 678`), CEP (com a palavra CEP ou qualquer sequência de oito dígitos), CPF, CNPJ, número de cartão e endereço (rua, avenida e similares seguidos de número, inclusive `número 120` ou `n. 120`). Na dúvida, recusa. Leis, resoluções, versões, anos, intervalos de anos como `2019-2026`, datas, preços e nomes de lugares públicos não são recusados. Pessoas são as entidades de tipo vazio, `pessoa`, `pessoas`, `person` ou `people`; `personagem` não conta.
3. **Julgar.** Um modelo sem ferramentas cruza o que foi achado com o contexto pessoal: vale para ele? ele já sabe? muda algo que ele faria agora? Avisa em até 400 caracteres, dizendo por que pensou nisso e a fonte, ou fica em silêncio com motivo.

O registro dos assuntos (pergunta, resultado, motivo e quando rever) fica no cursor da fonte. Um assunto não volta antes da data de revisão. `sentinel_history` explica por que avisou ou calou.

Cada rodada grava um motivo. Silêncio normal não avisa e não gera alarme; falha técnica é repetida na própria rodada e, depois de três dias seguidos com falha, gera um único aviso na conversa, que só se repete depois de a etapa que falhou voltar a funcionar e falhar de novo.

| Motivo | Tipo | O que acontece |
| --- | --- | --- |
| `nothing_to_ask` | Normal | O modelo não viu assunto que valha pesquisa. A próxima olhada de rotina cai em outro horário sorteado. |
| `no_new_subject` | Normal | Os assuntos da rodada já foram investigados e ainda não chegou a data de revisão. |
| `daily_limit_reached` | Normal | O limite diário de avisos do Sentinel foi atingido. Na iniciativa, os avisos contam pelo dia local dele (de 00:00 a 24:00 em Brasília), não pelo dia UTC; a checagem volta na manhã seguinte. |
| `daily_budget_reached` | Normal | O dia já teve cinco olhadas (contando a vaga guardada da rotina, que as outras não tomam) ou o gasto do dia não comporta outra olhada com pelo menos uma pergunta. A checagem volta na manhã seguinte. |
| `notice_held` | Normal | Um aviso foi encontrado quando ele conversava, ou já nas horas de silêncio. Fica guardado no cursor e sai quando a conversa assenta e fora do silêncio, no mais tardar na manhã seguinte. |
| `contains_email`, `contains_phone`, `contains_postal_code`, `contains_document_number`, `contains_street_number`, `contains_person_name` | Normal (proteção) | A pergunta não vai para a busca. Fica no registro como recusada e o assunto pode voltar em outra rodada. |
| `nothing_found` | Normal | A pesquisa não trouxe fonte com link. O assunto é revisto na data indicada pelo modelo. |
| Motivo do juiz, como `not_relevant` ou `already_known` | Normal | O juiz decidiu que não vale avisar agora. O assunto espera a data de revisão. |
| `reason_invalid` | Normal, registrado | O juiz devolveu um motivo ilegível. Conta como silêncio; o assunto espera a revisão. |
| `text_invalid` | Normal, registrado | O aviso veio vazio, longo demais ou com caractere de controle. É descartado; o assunto espera a revisão. |
| `research_failed` | Falha | Uma pesquisa falhou mesmo após nova tentativa. Se outra pergunta da mesma olhada funcionou, a olhada vale como feita e a pergunta que falhou fica vencida no registro. Se todas falharam, a olhada é repetida em 1 hora, até três vezes por dia, enquanto o gasto do dia couber. |
| `model_output_invalid` | Falha | O modelo respondeu algo que não é JSON válido. Repetida em 1 hora, até três vezes por dia. Uma olhada de rotina que falhou não viu nada: a posição e a contagem ficam onde estavam e a repetição lê a mesma fatia (qualquer falha técnica). Só se a resposta continuar ilegível num segundo dia seguido a fatia é passada, sem ser contada como vista, para que uma fatia ruim não trave a rotação. |
| `evaluation_timeout` | Falha | A rodada passou do limite próprio da iniciativa, 30 segundos antes dos 6 minutos da concessão, para que um aviso já encontrado seja salvo e o cursor gravado. Repetida em 1 hora, até três vezes por dia. Nova pergunta só começa nos 3 primeiros minutos. |
| `evaluation_failed` | Falha | Erro interno na rodada. Repetida em 1 hora, até três vezes por dia. |
| `memory_read_failed` | Falha | Não foi possível ler as memórias ou as lições. Repetida em 1 hora, até três vezes por dia. |

Três dias seguidos com falha geram uma mensagem na conversa com o motivo da última falha. A sequência termina só quando a etapa que falhou volta a funcionar: pensar (o modelo respondeu), pesquisar (uma pesquisa concluída) ou julgar (um veredito concluído). Uma rodada que não chega a essa etapa, como uma sem perguntas ou com assunto já investigado, mantém a sequência: os dias continuam contando, o aviso de três dias sai uma única vez mesmo nessa rodada e `sentinel_history` continua mostrando a falha. A sequência mantida não acrescenta rodadas: a repetição vem só depois de uma falha, em 1 hora, no máximo três vezes por dia, então a sequência soma no máximo três rodadas extras por dia. Fora disso, nenhuma falha técnica aparece na conversa.

`sentinel_history` traz o bloco `initiative`: os dez assuntos mais recentes com data, resultado e motivo em linguagem simples; as dez olhadas mais recentes, com data e hora local, motivo em palavras e número de perguntas; o limite para a próxima olhada de rotina (`noLaterThan`, a hora sorteada ou a próxima checagem, o que for mais tarde; uma novidade pode antecipar a olhada); quanto da memória já passou pela rotação neste ciclo (`covered` de `pool`); desde quando esse ciclo começou (`passSince`); se ela está atrasada no prazo (`late`, com `boundDays`); os vinte assuntos mais recentes um a um (`subjects`: assunto, data, se avisou, o motivo em português, quando volta a olhar e a pergunta pública só quando foi pesquisada, isto é, depois do filtro de dados pessoais); e a falha atual, se houver. A mesma informação aparece em Configurações, Assistente, Iniciativa (`GET api/nodes/settings/initiative`, comando fixo `node_initiative`), com estados de erro, desligada, sem olhada ainda e vazia. Em uma olhada, a iniciativa tem 6 minutos e a concessão do Sentinel dura 9 minutos.

### Cobertura da memória: prazo de 14 dias

**Compromisso.** Toda memória vigente que entra na rotação é mostrada ao pensar pelo menos uma vez a cada 14 dias (`InitiativeSource.CoverageDays`), qualquer que seja o padrão de conversa dele, e também quando a memória cresce. Memória que chega atrás da posição espera o resto do ciclo; memória apagada só sai da conta. O ciclo (`passStart`, `covered`, `pool`, `position`) recomeça onde parou; cursor de produção de antes desta mudança continua sem reinício nem migração: o único campo novo, `passStart`, é preenchido com o dia da primeira checagem depois da atualização (a data de início real do ciclo em curso não está guardada, então o prazo de 14 dias conta dali).

**Como o código cumpre.**
1. A rotina tem vaga própria por dia (ver "Orçamento do dia"), e às 21h passa na frente de tudo.
2. Ritmo: o ciclo deve acabar em 8 dias (`PassTarget`, folga de seis dias dentro dos 14 para dias de falha). Em cada dia do ciclo ele deve ter visto um oitavo do total. Se está atrás, a rotina passa a ter as 5 vagas do dia, passa na frente das olhadas de novidade, revisão e começo do dia (não da data que chega a 1 dia) e também roda ao lado de uma conversa (não ao lado de uma extração de memória); o aviso dessa olhada fica guardado até a conversa assentar. Quando alcança o ritmo, volta à frequência pedida.
3. Uma olhada de rotina que falha não conta nem anda a posição (ver a tabela de motivos).
4. O custo: a olhada de rotina comum é só pensar, cerca de US$ 0,04, mais as perguntas que o modelo fizer (US$ 0,23 cada, sob o mesmo teto de US$ 0,95). Uma olhada por dia com 1.382 memórias de 150 caracteres cobre tudo em cerca de 9 dias e custa em média US$ 0,18 por dia; com linhas de 400 caracteres (pior que o real) o ritmo pede até 2 a 5 olhadas por dia e a média sobe a US$ 0,38 por dia.

**Quando não dá.** O estado diz, não esconde: `late` fica verdadeiro quando o ciclo em curso passa de 14 dias sem terminar ou quando a próxima olhada de rotina está atrasada mais de um dia (falhas seguidas, teto de gasto, servidor desligado, limite diário de avisos). A tela mostra "Estou atrasada" e a falha atual; a ferramenta `sentinel_history` traz o mesmo.

**Simulação** (`InitiativeCoverageSimulationTests`, 45 dias, relógio, modelo e pesquisa de mentira, o código real da fonte): 1.400 memórias, três chegando por dia no meio da ordem e duas removidas por dia, um dia de cada sete com o modelo respondendo algo ilegível; três padrões de conversa (nunca, três vezes por dia com memória nova e data todo dia, e de 7h30 a 22h30 sem pausa); frequências de 1, 2 e 6 olhadas por dia pedidas; linhas de 150 e de 400 caracteres: 18 cenários. O teste lê o que cada chamada ao modelo recebeu e exige que nenhuma memória espere mais de 14 dias entre duas vistas (nem da chegada até a primeira), que nenhum dia passe de US$ 1 e que o estado não diga "atrasada". Resultado: pior espera 13,0 dias (três conversas por dia, linhas de 400 caracteres), de 3 a 10,4 dias com linhas de 150; custo médio por dia de US$ 0,18 a 0,81 e máximo de US$ 0,91. No código anterior, 18 de 18 cenários falham (pior espera de 45 dias em quem conversa). Outros testes: cursor de produção (230 de 1.382, sem `passStart`) continua na posição e o ledger fica igual; quando toda rodada falha, o estado diz "atrasada" e nada é contado como visto.

### Quando ela olha

- **Motivos** (o mais forte vence): `new`, algo novo na conversa (memória criada depois da última olhada); `date`, uma data a 7 ou 1 dia (lembretes e memórias com validade); `revisit`, um assunto chegou à data de revisão; `day`, primeira mensagem dele no dia local a partir das 7 h, só se houver algo nas próximas 48 horas; `quiet`, olhada de rotina. Uma olhada que não é de revisão não gasta a revisão de um assunto: ele continua vencido até uma olhada de revisão.
- **Só é data o que é novo.** Um lembrete de série (diário, semanal) não conta como data nem como "algo nas próximas 48 horas": a próxima ocorrência não é novidade. Datas únicas contam uma vez por marca (7 e 1 dia).
- **Atividade dele.** A conversa em andamento é lida das mensagens do próprio proprietário (últimos dois dias). Avisos, lembretes e títulos que a Aegis grava não contam como atividade dele.
- **Checagem.** A cada 20 minutos, em código e sem modelo (ou antes, se a olhada de rotina vence antes): contagem de memórias novas, última mensagem dele, pendências de extração, datas que cruzaram uma marca e o que está nas próximas 48 horas. Se nada muda, nada é gravado no histórico e nenhum modelo roda.
- **Orçamento do dia.** O dia é o dia local dele. O gasto é contado pelo que foi feito de verdade, em US$ e pelos preços da tabela abaixo: o pensar, quando é enviado (pelo tamanho enviado), cada pergunta quando a pesquisa começa (uma nova tentativa de pesquisa conta de novo) e as falhas também. O gasto fica no cursor. Uma olhada só começa se couber, no teto de US$ 0,95 do dia, o pensar dela mais uma pergunta; cada pergunta só começa se couber. No máximo 5 olhadas por dia. O teto vale também para as repetições depois de falha. A olhada de rotina tem lugar e dinheiro guardados: enquanto ela não aconteceu no dia, as outras olhadas deixam livre uma das 5 vagas e o dinheiro do pensar dela (cerca de US$ 0,04), e a primeira tentativa dela não exige sobra para uma pergunta (se não couber pergunta, ela só pensa, e as memórias foram vistas do mesmo jeito). O teto de US$ 0,95 continua valendo para ela.
- **Proteções.** Duas olhadas com modelo ficam pelo menos 60 minutos afastadas. Silêncio de 22 h às 7 h (horário de Brasília): é uma constante do código até o proprietário dizer outra coisa, não há configuração. Nenhuma olhada enquanto ele conversa (15 minutos depois da última mensagem) ou enquanto uma extração de memória ainda roda. A data que chega a 1 dia é a única que ignora a distância mínima; não ignora o silêncio, a conversa nem o orçamento. O limite diário de avisos (2, por dia local) e as lições continuam como antes.
- **Rotina em hora sorteada.** Em dia quieto a olhada cai num horário que varia de verdade entre 7h30 e 21h, sorteado quando a olhada do dia termina, para o dia local seguinte, uniformemente na janela (com mais de uma olhada por dia, a primeira cai na primeira parte da janela, para as outras caberem depois). Nunca vira uma hora fixa. A olhada de revisão, de novidade, de data ou de começo do dia **não** vale como a olhada de rotina: a rotina tem vaga própria e só uma olhada de rotina a gasta. Antes desta mudança, com uma olhada por dia, qualquer novidade gastava a vaga e a rotina ficava para o dia seguinte, todos os dias em que ele conversava: a rotação pela memória parou (medido em produção em 01/01/2027: 230 de 1.382 memórias vistas em 7 dias).
- **Um dia sem olhada de rotina é impossível.** Às 21h, se o dia local ainda não teve a olhada de rotina, ela olha mesmo com ele conversando (e mesmo que uma extração rode), e essa olhada passa na frente das outras. O aviso dessa olhada, se houver, fica guardado até a conversa assentar e o silêncio acabar. Todo aviso é conferido de novo no fim da olhada: se as 22 h chegaram ou ele voltou a conversar nesse tempo, também fica guardado.
- **Assuntos já acompanhados.** O pensar recebe os assuntos que ele já acompanha numa tarefa ou outro acompanhamento, numerados, e diz em cada pergunta a qual deles ela pertence (`followed`), ou nenhum. O código recusa a pergunta que o modelo atribuiu a um assunto acompanhado e também a que ele mesmo julga igual: pelo menos duas palavras em comum e a metade do menor conjunto, contando as palavras de cinco letras ou mais (cortadas em cinco letras, sem lista de palavras) e os nomes, que valem mesmo curtos: palavras com inicial maiúscula de três letras ou mais e números ("The Town 2027"). A recusa não pesquisa nem julga. Tarefa pausada, encerrada ou excluída libera o assunto na hora: a recusa não bloqueia o assunto por 7 dias, e a data de revisão não dispara olhada para ela.
- **Lembretes não são assuntos acompanhados.** Um lembrete é um momento marcado e entra no pensar como data; é o motivo `date`. Tratá-lo como assunto acompanhado calaria justamente as datas que chegam, que são a razão de olhar. Fica registrado como decisão.
- **Frequência.** `sentinel_update` aceita para a iniciativa `intervalMinutes` de 240 a 1440. Quer dizer quantas olhadas de rotina por dia: 1440 é uma, 720 são duas (de 12 em 12 horas), até 5. Vale na hora (as olhadas do dia são sorteadas de novo). Toda olhada de rotina lê o orçamento inteiro de 40 mil caracteres (só os lembretes e o que está perto no tempo são proporcionais): a memória vista por dia não diminui quando ele pede mais olhadas, e o pensar custa no máximo US$ 0,04 a olhada. Se ele pedir mais que 5 por dia (menos de 288 minutos), a Aegis olha 5 e diz isso a ele na resposta.
- **Estado.** Os campos novos ficam no cursor da fonte (`watermark`, `lastLookAt`, `lastModelAt`, `lastRevisitAt`, `nextQuietAt`, `period`, contadores do dia local, `daySpent`, `held`, `looks` e `passStart`). Um cursor antigo continua valendo: a primeira checagem depois da atualização não olha novidade, e a rotina cai numa hora sorteada do dia. Uma versão antiga lê o cursor novo ignorando os campos desconhecidos: na primeira vez roda uma rodada a mais e depois volta à rodada diária.

Custo. Os preços vêm dos tokens de um ensaio de três dias com 1.163 memórias inventadas e o modelo de segundo plano (Sonnet, 26/12/2026): 0,27 dólar por dia, quase tudo na pesquisa. O pensar custa cerca de `0,01 + 0,03 × caracteres / 40.000` e uma pergunta (pesquisa, busca na internet e juiz) cerca de `0,23`. Uma nova tentativa de pesquisa custa outra pergunta. A primeira versão desta conta usava o preço do Opus por engano.

O código gasta essas contas de um orçamento do dia local, com teto de US$ 0,95, e recusa o que não cabe. Por isso o pior dia é limitado pela construção: no máximo 5 olhadas e US$ 0,95, falhas e repetições incluídas, sem depender de a aritmética estar certa. Se os preços reais forem maiores que os supostos, o teto em dólares deixa de valer em dinheiro real; a medida é ajustar as constantes.

Simulação de 60 dias (`InitiativeSimulationTests`, pelo código real da fonte, com modelo, pesquisa, mensagens e memórias de mentira; o relógio anda como o do worker; 24 dias quietos, 12 comuns, 6 movimentados, 6 com falha e 12 com conversa à noite). O teste imprime por dia as olhadas, a hora de cada uma, as chamadas ao modelo e o custo estimado, e confere: ao menos uma olhada por dia, no máximo 5, nenhuma olhada ou aviso entre 22 h e 7 h, nenhum aviso com ele conversando, cada dia abaixo de US$ 1, média abaixo de US$ 0,50 e olhadas quietas espalhadas por pelo menos 7 horas do dia, sem que uma hora concentre um terço delas.

| Dia | Olhadas por dia | Custo médio | Custo máximo |
|---|---|---|---|
| Quieto | 1,5 (em horas diferentes) | 0,18 | 0,52 |
| Comum (conversa e uma memória nova) | 3,1 | 0,46 | 0,78 |
| Movimentado (3 memórias novas e uma data) | 4,3 | 0,70 | 0,80 |
| Com falha (o modelo não responde) | 4,0 | 0,17 | 0,17 |
| Com conversa à noite | 1,3 | 0,18 | 0,29 |
| Os 60 dias | cerca de 2,3 | 0,29 | 0,80 |

Os dias comuns e movimentados ficam acima da média por terem mais de uma olhada. Com 1.500 memórias de cerca de 150 caracteres, a rotina fica atrás do ritmo de 8 dias nos primeiros dias e roda mais de uma vez por dia até alcançá-lo (1,5 olhada por dia em dia quieto, contra 1,0 antes desta mudança). O dia com falha tenta mais vezes, mas só paga o pensar.

Verificações sem modelo: uma checagem sem novidade custa zero modelo. São cerca de 72 checagens por dia, cada uma com poucas consultas pequenas. Na simulação, 2.275 checagens em 60 dias geraram 137 olhadas.

Quando a conta não fechar, a parte que protege é o orçamento do dia e o teto de cinco olhadas, não a aritmética.

Ela não envia mensagem, não compra, não cria compromisso e não entra em conta. Só pesquisa e avisa.

## 4. Referências

- [ChatGPT Pulse](https://openai.com/index/introducing-chatgpt-pulse/): pesquisa a partir de memória, histórico e retorno direto da pessoa.
- [Claude Duet, segundo o 9to5Mac](https://9to5mac.com/2026/10/21/anthropic-takes-on-chatgpt-dots-and-meta-muse-with-claude-duet/): usa a mesma memória do chat, avisa quando algo precisa da pessoa e pede permissão antes de agir.
- Limite: a página oficial dos dots recusou a leitura automática; não foi usada como fonte.
- [Kubernetes, API Priority and Fairness](https://kubernetes.io/docs/concepts/cluster-administration/flow-control/), [starvation](https://en.wikipedia.org/wiki/Starvation_%28computer_science%29), [aging](https://en.wikipedia.org/wiki/Aging_%28scheduling%29) e [round-robin](https://en.wikipedia.org/wiki/Round-robin_scheduling): a solução usual contra a fome de uma tarefa que perde sempre para as urgentes é dar a ela uma cota própria (vaga reservada) e, quando atrasa, subir a prioridade dela; a rotação em círculo com um cursor é o round-robin. Foi o que se fez com a olhada de rotina (lida em 01/01/2027).
- Mecanismo tomado destas fontes, como registrado no plano: checagem barata e periódica, silêncio por padrão, frequência dita em palavras simples. Os trechos citados no plano não foram lidos de novo nesta mudança.
