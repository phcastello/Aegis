# Instruções de engenharia

## Identidade e critérios de decisão

A Aegis é uma assistente pessoal privada, destinada ao uso de seu proprietário.
Combina serviços próprios e modelos acessados por API. Privacidade, utilidade,
previsibilidade e baixo custo operacional orientam as decisões.

**Maximizar a utilidade com o menor trabalho necessário, tornando a Aegis cada vez
mais facilitadora.** Prefira soluções simples, eficientes e incrementais.

## Pesquisa antes de implementar uma funcionalidade

- Estude como empresas ou projetos reconhecidos resolvem o mesmo problema em uso real. Priorize fontes primárias e aproveite a pesquisa existente quando ela cobrir a decisão atual.
- Não reinvente a roda: descubra como quem já faz isso bem em grande escala construiu a solução e implemente essa abordagem na Aegis, de preferência localmente. Isso não quer dizer contratar o serviço pronto. Evite acrescentar serviços externos além dos que o projeto já usa; quando um for mesmo necessário, explique por que a implementação própria não serve e peça a aprovação do proprietário. Se a abordagem comprovada não servir, registre o que foi avaliado e qual medição justifica a diferença.
- Em mudança grande, como trocar a arquitetura de voz, conclua a pesquisa e o plano, com as fontes, antes de escrever código do produto. Protótipo descartável para responder a uma dúvida do plano é permitido.
- Registre na documentação da funcionalidade as referências, as condições de uso e o motivo da abordagem escolhida. Valide na Aegis o comportamento que motivou a escolha.
- Prefira uma solução que sirva aos dispositivos e cenários previstos na etapa da versão. Quando ela depender de uma capacidade específica, detecte sua disponibilidade, avalie uma alternativa para os demais dispositivos e documente os limites de suporte.

Veja a [filosofia de desenvolvimento](README.md#filosofia-de-desenvolvimento).

## Implementação

- Prefira a menor solução correta. Leia o código, os contratos e a documentação
  existentes antes de propor abstrações; reutilize serviços e contratos adequados.
- Limite o escopo à tarefa. Evite refatorações desnecessárias e não transforme
  necessidades futuras em funcionalidades presentes.
- Preserve compatibilidade com os clientes existentes quando exigida. Ao alterar
  contratos compartilhados, identifique e valide seus consumidores.
- Justifique novas dependências. Preserve limites de recursos, segurança,
  persistência, observabilidade e tratamento de falhas.
- Nunca exponha credenciais, dados pessoais ou segredos em código, logs ou artefatos.

## Identidade de versões

- Antes de iniciar uma nova versão, confirme com o proprietário o número da versão. O agente deve perguntar sempre que essa decisão ainda estiver em aberto. Nunca proponha nem escolha por iniciativa própria uma versão ou um número de versão.
- Ao iniciar uma nova família major/minor, pergunte também qual é o codinome. Registre somente o codinome escolhido pelo proprietário. Ideias de nomes podem ser apresentadas quando o proprietário as pedir. A família mantém seu codinome nos patches e nas prévias.
- Toda versão candidata a build ou distribuição deve ter uma identidade editorial definida e passar a validação de codinome. A interface pode mostrar que a identidade é indisponível para uma versão desconhecida, mas uma nova release conhecida pelo projeto exige codinome explícito.

## Branches e distribuição

- Trabalhe na branch designada; preserve a worktree original, alterações locais e
  outras branches. Use uma worktree isolada quando necessário.
- Não modifique diretamente a `main`, não use force push e não faça merge sem
  autorização. Preserve as regras de proteção e os checks obrigatórios.
- Desenvolva cada versão na branch autorizada, com commits e pushes incrementais. Publique as unstables para teste pelo `publish-dev` nessa branch. Não abra pull requests durante esse ciclo, inclusive para disparar a CI. Abra um PR somente quando o proprietário autorizar explicitamente sua criação para integração. Preserve o estado draft quando pedido.
- Faça commits por responsabilidade e push na branch de desenvolvimento quando
  isso fizer parte da tarefa solicitada, após as verificações pertinentes.
- Implementação comum: implemente, teste, corrija, faça commit e push na branch
  designada e relate o resultado. Push não publica automaticamente.
- Quando o proprietário pedir que uma implementação seja **disponibilizada para
  teste**, implemente, execute os testes pertinentes, faça commit e push, execute
  `python3 scripts/publish-dev.py --ref <branch-ou-SHA>` pelo acesso privado ao
  servidor e informe o resultado. Essa solicitação autoriza a publicação de
  desenvolvimento; executar `publish-dev` basta para iniciar a distribuição.
  Veja [publish-dev](docs/publish-dev.md).
- Não exija aprovações redundantes nem mantenha um processo ativo para sustentar
  a publicação. O workflow confiável da `main` compila, assina e publica sozinho;
  as chaves ficam no environment restrito e o código candidato não executa com
  elas. Pushes comuns não publicam. Publicação de desenvolvimento não autoriza
  release estável, merge na main, exclusão de dados nem mudança de credenciais.
- Se a publicação falhar, investigue e corrija o problema técnico possível.
  Push ou build bem-sucedido não conclui uma tarefa destinada a teste. Bloqueie
  operações sensíveis quando dependerem de ação administrativa ou risco aos dados;
  conclua o trabalho independente e informe precisamente a evidência e o bloqueio.
- Depois de publicar uma versão estável, confirme que seus instaladores estão
  disponíveis e que os feeds recomendados apontam para a distribuição estável.
  Em seguida, exclua do GitHub as páginas e os assets das pré-releases `unstable`,
  incluindo as sobras de linhas anteriores. Preserve as tags Git, o histórico,
  o ledger de distribuição, as releases estáveis e os assets dos feeds vigentes.
  Confira os feeds e os instaladores estáveis novamente após a limpeza.
- Consulte [distribuição e CI](docs/distribuicao-e-ci.md) antes de alterar workflows,
  assinatura, identidade, versões ou atualização dos aplicativos. Use o mecanismo
  existente de sincronização de versão e preserve códigos Android monotônicos.

## Verificações antes de concluir e enviar commits

**Execute as verificações pertinentes às alterações antes de declarar a
implementação pronta e enviar os commits.** A matriz completa não é obrigatória
em toda iteração; selecione verificações que provem os contratos afetados.

| Alteração | Verificação esperada |
| --- | --- |
| Interface compartilhada | Testes da interface, typecheck e build dos hosts afetados; contratos dos consumidores. |
| Comportamento visual | Expectativas e testes visuais relacionados, incluindo versão e identidade quando afetadas. |
| Backend | Testes das camadas afetadas e integrações pertinentes. |
| Modelo EF | Migration, compatibilidade e atualização em banco descartável. |
| Rust | Testes portáveis e validações nativas possíveis na plataforma disponível. |
| Kotlin/Android | Testes Android disponíveis no ambiente e contratos JNI/R8 quando afetados. |
| Capability | Catálogo com nomes/versões e consumidores de todas as plataformas. |
| Contrato compartilhado | Atualização e testes dos consumidores correspondentes. |
| CI/distribuição | Sintaxe, seletor, gates, versionamento e controles de assinatura afetados. |

Comandos de entrada existentes:

```bash
npm test --prefix apps/aegis-node
npm run build --prefix apps/aegis-node
npm test --prefix frontend/aegis-pwa
npm run build --prefix frontend/aegis-pwa
npm run test:rust --prefix apps/aegis-node
npm run test:release --prefix apps/aegis-node
dotnet test backend/Aegis.sln
```

O diretório e serviço `aegis-pwa` conservam o nome histórico por compatibilidade
operacional; abrigam o gateway estático de downloads, retorno OAuth, proxy da API
e a transição do antigo service worker, não um terceiro cliente de chat. Para
alterações nessa transição, exercite também os testes de página e migração do
worker descritos em [desenvolvimento e testes](docs/testes.md).

Consulte a documentação do componente para os testes específicos e seus requisitos.
Se uma verificação não puder ser executada no ambiente disponível, informe a
limitação; nunca declare que passou. Mocks, navegador e emuladores não comprovam
funcionamento físico em Windows ou Android.

## Infraestrutura e dados

- O servidor da Aegis só é acessível pela VPN privada do proprietário. Android,
  Windows e Fedora usam WireGuard no aparelho ou uma rota site-to-site. Valide
  os fluxos contra a instalação privada com a VPN em funcionamento. Preserve a
  topologia e a exposição atuais. O aplicativo usa a rota normal do sistema
  operacional e deve funcionar também quando o túnel é mantido pelo roteador.

Não introduza uma instalação permanente completa da Aegis no computador do
proprietário apenas para desenvolver. Compilações, testes unitários e bancos
descartáveis da infraestrutura de desenvolvimento continuam permitidos.

Aplicativos em desenvolvimento podem utilizar a infraestrutura privada existente
mediante autorização e respeitando as configurações atuais. Não exija outra
implantação permanente do backend, PostgreSQL, Qdrant, Neo4j ou Firebase.
Nunca execute testes destrutivos contra dados de produção.

Migrations compatíveis estão incluídas na autorização de `publish-dev`, após
identificação exata, revisão vinculada ao hash, testes descartáveis e backup
restaurado e verificado. Sem migrations pendentes, não execute backup, ensaio de
restauração ou migrador apenas para publicar código. Migration desconhecida,
destrutiva, incompatível ou sem recuperação comprovada exige autorização
específica; nunca contorne o bloqueio.
Consulte [operação privada](docs/operacao-privada.md). Preserve configurações,
PostgreSQL, Qdrant, Neo4j, FCM, Data Protection e identidades. Nunca remova volumes,
resete banco nem execute Down como rollback automático. Não rode migrations no
startup de Production nem testes destrutivos nos dados pessoais.

## Prompts e textos gerados

A Aegis é uma assistente ágil: cada palavra a mais é lida na tela e falada em voz alta.
Todo texto enviado a um modelo (prompt de sistema, instrução, descrição de ferramenta) e
todo texto montado pelo código para o proprietário segue estas regras:

- Peça o resultado mais curto que resolve: uma frase por assunto, com o fato novo primeiro.
  Declare o limite no próprio prompt. Texto livre sem limite é defeito.
- Em avisos proativos, faça o modelo decidir antes se vale a pena falar: o proprietário já
  sabe disso? O que ele perde se não for avisado agora? É um estado passageiro que o próximo
  evento resolve? Sem ganho claro para ele, silêncio.
- Junte itens do mesmo tipo em uma frase que cita só o que muda entre eles. Nunca gere uma
  frase por item nem um cabeçalho seguido de lista.
- Não conte ocorrências ("4 atualizações") nem remeta a outra tela ("os detalhes estão na
  conversa"): diga o que aconteceu.
- Não peça cortesia, introdução, encerramento, repetição do pedido nem explicação do que é
  óbvio para aquele tipo de mensagem. Prazo, valor e ressalva entram só quando mudam o que
  o proprietário faz.
- O que é falado obedece ao mesmo limite do que é escrito. Links, códigos e rótulos de botão
  ficam fora da fala.
- Ao criar ou alterar um prompt, inclua testes com vários itens parecidos e com uma
  informação que o proprietário já conhece. Veja [Sentinels](docs/v0.10.0/sentinels.md).

## Relatório de conclusão

Informe o que implementou, verificações executadas e seus resultados, o que não
conseguiu validar, riscos e limitações conhecidos, commits criados, se houve push
e se executou alguma ação de distribuição ou deploy. Distinga evidência local,
CI, emulação e homologação física; não declare aprovação de checks pendentes ou
falhando.
