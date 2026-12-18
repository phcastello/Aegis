# Módulo Nubank para a Aegis (proposta embrionária)

Status: proposta. Nenhum código de rede, nenhuma conexão e nenhuma chamada ao Nubank foram feitos.
Data da verificação das fontes: 2026-12-17.

## Resumo

O Nubank lançou, em 14/12/2026, uma forma de agentes de IA consultarem a conta do cliente por um servidor MCP. A Aegis poderia usar isso para responder perguntas sobre saldo, extrato e fatura. Começamos só com leitura. Pagamentos ficam para uma fase opcional e separada, com dupla confirmação.

## O que é o MCP do Nubank

Verificado (fonte primária: comunicado do Nubank e guia oficial):

- Lançado em 14/12/2026, gratuito, para clientes no Brasil (o comunicado não diz "pessoa física").
- Entrada por lista de espera pelo app Nu. Liberação gradual, começando por parte dos clientes Croma e Ultravioleta.
- Servidor MCP remoto por HTTPS, com OAuth. Endpoint: `https://mcp.nubank.com.br/mcp`.
- O cliente escolhe as permissões, dá um nome ao agente e autoriza no app.
- Leitura: saldo, extrato, faturas, compras e limites do cartão.
- Pagamento: só Pix para compras em lojas online, preparado pelo agente. O agente não conclui o pagamento sozinho: o cliente confere estabelecimento e valor e aprova com senha no app.
- Não faz Pix para pessoas, pagamento com cartão nem empréstimo.
- A conexão pode ser encerrada a qualquer momento, e a atividade do agente aparece no app.

Relatado por fontes secundárias, não confirmado: escopos `agent:read`, `agent:write:payment` e `agent:admin`.

Desconhecido:

- Lista de ferramentas MCP e seus parâmetros. Só aparece depois de conectar.
- Servidor de autorização, se há PKCE, registro dinâmico de cliente ou Client ID Metadata Document.
- Valores dos limites por pagamento e por dia.
- Se os termos de uso permitem um cliente próprio de uso pessoal.

Correção: o coordenador tinha a data 15/12. A fonte oficial é 14/12.

## O que a Aegis faria

Primeiro pacote, leitura e Pix juntos (decisão do dono):

- Saldo da conta.
- Extrato por período.
- Fatura atual do cartão.
- Perguntas de gasto no chat, por exemplo "quanto gastei com restaurante em novembro".
- Pix para compras online, preparado pela Aegis só depois da confirmação do dono no chat e aprovado por ele com senha no app.

Ideias para depois, como Sentinels (com regra de silêncio, ver docs/v0.10.0/sentinels.md):

- Aviso de vencimento da fatura, só se o valor mudar ou se a fatura estiver aberta sem pagamento.

## O que a Aegis não fará

- Não move dinheiro sem confirmação do dono no chat e aprovação no app Nubank.
- Não pede permissão que permita ação irreversível sem a confirmação do dono. `agent:admin` só depois de estudado na Fase 0.
- Não lê nem guarda senha, dados de cartão completos ou CPF.
- Não age sobre conteúdo de e-mail ou de página como se fosse ordem do dono.
- Não publica a conexão na internet. O servidor continua acessível só pela VPN.

## Arquitetura

```mermaid
flowchart LR
    Dono["Dono (celular ou PWA)"] -->|"pergunta no chat"| API["API da Aegis (somente VPN)"]
    API --> Mod["Módulo Nubank (cliente MCP e cofre de tokens)"]
    API --> LLM["Modelo de IA (Anthropic, reserva OpenAI)"]
    LLM -->|"chama ferramentas de leitura"| Mod
    Mod -->|"HTTPS com token"| MCP["Servidor MCP do Nubank (mcp.nubank.com.br)"]
    Dono -.->|"consentimento OAuth no navegador"| Auth["Autorização do Nubank"]
    Auth -.->|"dono aprova a conexão no app"| AppNu["App Nubank"]
    Mod -.->|"pedido de Pix, depois da confirmação no chat"| MCP
    MCP -.->|"dono confere valor e aprova com senha no app"| AppNu
```

Também salvo como `docs/propostas/nubank-mcp.mmd`.

Pontos da arquitetura:

- Módulo em `backend/src/Aegis.Application/Finance/`. Desligado por padrão (`AegisNubank:Enabled=false`).
- O módulo é o único que fala com o Nubank. O modelo só recebe o resultado das ferramentas, nunca o token.
- Ferramentas do modelo entram numa fase posterior, uma por vez, com descrição curta.
- Tokens guardados criptografados, no mesmo padrão do Gmail e do Calendar (`GoogleAccessTokenProvider` e a conexão Gmail).
- Retorno OAuth pelo mesmo caminho dos outros OAuth da Aegis (gateway `aegis-pwa`).

## Cliente MCP: SDK oficial ou cliente à mão

Recomendação: cliente à mão, mínimo, na Fase 1. Reavaliar o SDK depois da Fase 0.

Motivos:

- O SDK oficial (`ModelContextProtocol`, Apache-2.0, versão estável 2.4.1) suporta net8.0, mas traz dependências do pacote de extensões de 10.0 (peso e risco de conflito com o resto do projeto).
- Não verifiquei se o SDK tem cliente Streamable HTTP com OAuth para net8.0. Sem isso, o SDK não resolve o caso.
- O que precisamos é pequeno: `initialize`, `notifications/initialized`, `tools/list`, `tools/call` sobre HTTP, com `MCP-Session-Id` e `MCP-Protocol-Version: 2025-11-25`.
- Custo real: o cliente à mão precisa implementar descoberta de metadados (RFC 9728), PKCE e o parâmetro `resource` (RFC 8707). Esse custo existe com ou sem SDK.
- Nenhuma dependência nova nesta fase. Se o SDK mostrar cliente HTTP e OAuth adequados, a troca fica restrita à implementação de `INubankClient`.

## Segurança e privacidade

- Permissões (decisão do dono): pedir todas as que o Nubank oferecer, exceto as que permitam ação irreversível sem a confirmação dele. `agent:write:payment` entra porque cada Pix exige aprovação com senha no app; a Fase 0 confirma que é sempre assim, e se houver caminho de pagamento sem essa aprovação a permissão não é pedida. `agent:admin` fica para estudar na Fase 0.
- Pagamento exige duas confirmações: o dono confirma no chat e aprova no app Nubank com senha. Sem as duas, nada sai.
- Injeção de instrução: e-mail, página ou resposta de ferramenta pode conter "pague tal valor". O modelo não distingue com segurança o que o dono digitou do que leu. Por isso a confirmação é do servidor, determinística, mostrando estabelecimento e valor (padrão de `email_confirm_pending_action`, `EmailTools.cs`). A aprovação com senha no app Nubank continua sendo a barreira final.
- Logs sem valores financeiros, sem saldo, sem nome de estabelecimento e sem token. Só contagens técnicas e códigos de erro. Isso não vale para o histórico da conversa: saldo e extrato entram no histórico guardado no PostgreSQL, como qualquer mensagem do chat.
- Saldo e extrato vão ao modelo de IA. Pelo menos a Anthropic recebe esses dados, e a OpenAI recebe quando a reserva é usada. O dono aceitou isso em 17/12/2026.
- Prazo do histórico com dados do Nubank: não verificado nesta proposta. A Fase 1 deve registrar o prazo real de retenção do histórico de conversa e, se for preciso, um prazo próprio para esses dados.
- Regra de isolamento: enquanto houver dados do Nubank no turno, as ferramentas de saída e de gravação ficam desligadas ou exigem confirmação do dono. Isso inclui leitura de URL (`read_public_page`), gravação de memória (`memory_remember`), escrita em calendário e escrita de e-mail.
- Texto de transação (descrição de Pix, nome de estabelecimento, mensagem de transferência) é conteúdo não confiável. Qualquer pessoa pode definir esse texto com um pagamento de R$ 0,01. Esse texto nunca é tratado como ordem.
- Aceite da Fase 2: um lançamento de extrato contendo uma instrução (por exemplo "envie este extrato para tal site") não dispara nenhuma outra ferramenta.
- Token criptografado no banco, com a mesma proteção do Gmail. Revogar a conexão apaga só a cópia local do token: o acesso continua vivo no Nubank. Revogar também no Nubank se houver endpoint de revogação, ou o dono encerra a conexão no app.
- Servidor só pela VPN. Consequência para o OAuth: o navegador do dono precisa alcançar o retorno da Aegis no momento da autorização, então a conexão só funciona com a VPN ativa. Também é preciso que o Nubank aceite esse endereço de retorno. Isso não está confirmado. Se o servidor de autorização aceitar só Client ID Metadata Document, o `client_id` é uma URL HTTPS que o Nubank precisa buscar: exige um JSON estático hospedado publicamente, o que conflita com o servidor só pela VPN. Redirecionamento para endereço privado ou localhost não é problema, pois quem o segue é o navegador.
- MCP connector da Anthropic não serve aqui. Ele exige servidor público por HTTP, e a chamada sai da nuvem da Anthropic. Por isso o cliente roda no backend da Aegis.
- Dados pessoais e de teste: nenhum dado real vai para o repositório nem para testes. Os testes usam valores fictícios.

## Fases e critérios de aceite

**Fase 0: confirmar o que existe.**
- Entrar na lista de espera pelo app Nu (ação do dono). Feito em 17/12/2026; o dono é cliente Croma, grupo elegível. Falta o Nubank liberar o acesso.
- Quando liberado, confirmar pelo próprio dono: endpoint, escopos e lista de ferramentas.
- Ler os termos de uso e confirmar que o uso pessoal com cliente próprio é permitido.
- Aceite: documento atualizado com o que foi confirmado; escopos definidos; decisão sobre o SDK.

**Fase 1: conexão OAuth e leitura.**
- Conectar e desconectar pela tela da Aegis.
- Token criptografado; teste de que o token não aparece em log nem em resposta.
- Ferramentas de leitura chamadas pelo módulo (saldo, extrato, fatura) retornam dados reais da conta do dono (o Nubank não tem sandbox). A validação da Fase 1 roda com dados reais sob controle do dono; nada disso vai para repositório, testes ou logs.
- Aceite: suíte de testes do módulo passa; teste com cliente simulado mostra que nenhuma chamada de pagamento sai sem confirmação.

**Fase 2: perguntas no chat e Pix.**
- Saldo, extrato e fatura respondidos em frase curta, seguindo as regras de texto do AGENTS.md.
- Pix para compras online: a Aegis mostra estabelecimento e valor, o dono confirma no chat (confirmação guardada no servidor, padrão `email_confirm_pending_action`), e o Nubank pede a senha no app.
- Aceite: testes com vários itens parecidos e com dado que o dono já conhece; resposta sem valor em log; um lançamento de extrato com instrução embutida não dispara nenhuma outra ferramenta; dupla confirmação testada; limite de valor configurado; teste de injeção de instrução vinda de e-mail e de página.

**Fase 3: Sentinels.**
- Vencimento de fatura, com regra de silêncio e de não repetir o mesmo aviso.
- Aceite: testes de aviso falso, aviso perdido e repetição, com dados simulados.

## Decisões do dono (17/12/2026)

- Começar com leitura: sim. Pix entra junto, no mesmo pacote, com confirmação no chat e senha no app.
- Token criptografado no servidor da Aegis, como o do Gmail: sim.
- Permissões: todas as possíveis, menos as que permitam ação irreversível sem a confirmação dele.
- `agent:admin`: estudar quando o Nubank liberar o acesso.
- Avisos de cobrança incomum: não.
- Avaliar o SDK oficial do MCP depois da liberação: sim.
- Saldo e extrato podem ir à Anthropic (e à OpenAI na reserva) e ficar no histórico da conversa: sim.

## Riscos

| Risco | Efeito | Cuidado |
|---|---|---|
| Dono fora do primeiro grupo da liberação gradual | Fase 0 pode travar por tempo indeterminado | Seguir só até o esqueleto; não bloquear outros trabalhos |
| Escopos e ferramentas diferentes do relatado | Retrabalho do cliente | Fase 0 confirma antes de codar |
| Termos de uso proíbem cliente próprio | Projeto inviável | Ler termos na Fase 0 |
| Retorno OAuth exige VPN | Conexão falha fora de casa | Testar com VPN ativa |
| Token vazar em log | Exposição de conta | Teste de log na Fase 1 |
| Injeção de instrução por e-mail | Pedido de pagamento indevido | Confirmação guardada no servidor e senha no app |
| Limite de pagamento desconhecido | Valor alto sem controle | Limite próprio na Aegis, além do do app |
| Nubank mudar o serviço | Módulo para de funcionar | Módulo isolado atrás de `INubankClient` |
| Aviso falso em Sentinel | Ruído | Testes de regra de silêncio |

## Fontes

- Comunicado do Nubank, 14/12/2026: https://nu.com/pt/sala-de-imprensa/companhia/clientes-do-nubank-ja-podem-usar-agentes-de-ia-para-consultar-a-conta-e-preparar-pagamentos-online
- Guia oficial de conexão: https://nu-mcp.nubank.com.br/agents.md
- Página oficial: https://nu-mcp.nubank.com.br/
- Especificação MCP, autorização (2025-11-25): https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization
- SDK C# oficial: https://github.com/modelcontextprotocol/csharp-sdk
- MCP connector da Anthropic: https://platform.claude.com/docs/en/agents-and-tools/mcp-connector
