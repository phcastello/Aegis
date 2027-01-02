# Registro de decisões, 31/12/2026 e 01/01/2027

Decisões tomadas sem consulta, a pedido do proprietário, durante o trabalho sobre gasto de IA, testes, pronúncia,
ensaio do lançamento e gravação de chamadas. Regras do período: nenhuma chamada paga, nenhum histórico reescrito,
pesquisar antes de escolher e anotar o motivo.

| Decisão | Por quê | Como desfazer |
| --- | --- | --- |
| Cada chamada a um modelo deixa uma linha em `model_usage`: finalidade, provedor, modelo, tokens, buscas e resultado, sem texto. | Avisos, iniciativa própria e memória não guardavam o gasto, então ninguém sabia o que custavam. Tabela simples em vez de uma plataforma de observabilidade externa. | A migração só cria a tabela; reverter o código basta. |
| Preço só para modelos conhecidos pelo nome exato, como estimativa. | Um modelo futuro com preço antigo enganaria. Sem preço conhecido, a tela mostra só os tokens. | Editar `ModelPricing`. |
| **Não** usar cache de 1 hora. | Testado no papel com os intervalos reais: ganho de cerca de US$ 0,50 em duas semanas, perdido nas respostas com pesquisa, em que a lista de ferramentas muda e o prefixo é regravado mais caro. | Reavaliar com os números da tela "Uso de IA". |
| Retirar a entrada de cache do fim do pedido nas chamadas de uma rodada só. | Nunca era lida de volta e custava 25% a mais que a entrada comum. As respostas não mudam. | Um commit. |
| Não mexer em nada que possa mudar a qualidade: catálogo de ferramentas, modelo, esforço e histórico ficam como estão. | São propostas, e dependem do proprietário. | Não se aplica. |
| Gravação guiada: mesmo microfone da escuta, 4 s por chamada, sem corte automático. | Com chuveiro ou TV, cortar pelo som mais alto pode perder a palavra. O corte fica para o treino. | Um commit. |
| Gravação guiada: pedir só com a tela e vibração, descartando 0,5 s depois da vibração. | Um som entraria na gravação. | Um commit. |
| Testes novos só onde nenhum teste falhava quando a regra era quebrada. | Evita cobertura repetida. Nenhuma regra mudou. | Não se aplica. |
| Issue 23 encerrada. | Com a memória nova em uso, nenhum indicador sem gravação real nem ligado à mensagem errada. | Reabrir. |
| Issue 26 comentada e mantida aberta. | O defeito não voltou a aparecer, mas só há uma amostra real dele, e falta a conferência de ouvido. | Não se aplica. |
| Reconhecimento da voz do proprietário: só medido, nada construído. | Um modelo aberto separou bem de vozes públicas, mas falta gente de verdade no mesmo aparelho. Voz serve como filtro, não como autenticação (NIST SP 800-63B-4). | Não se aplica. |
| Nada publicado. | A publicação depende de aprovação. | Não se aplica. |
