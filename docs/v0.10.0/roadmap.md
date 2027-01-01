# v0.10.0: Glad You Didn't Ask

Situação em 2027-01-01. Última versão de teste publicada: `0.10.0-unstable.50` (2026-12-30, commit `8d576a12`, Android, Windows e Fedora). A última estável é a v0.9.0 (2026-11-29). "Em uso" quer dizer publicado no servidor do proprietário; "homologado", testado por ele em aparelho físico. As notas da versão estão em [notas-da-versao.md](notas-da-versao.md).

| Etapa | O que é | Situação |
| --- | --- | --- |
| 0 | Aplicativo Fedora | Em uso: RPM assinado junto de cada versão de teste. Falta o teste no notebook físico |
| 1 | Sentinels (Gmail, histórico, conversa contínua) | Em uso |
| 2 | Lembretes falados | Corrigido: mostra por que não falou, tem teste na hora, e o celular fala quando nenhum outro aparelho está em uso. Falta homologar no aparelho |
| 3 | Proatividade contextual | Implementada: lições pela conversa e memória nas decisões de aviso. Falta homologar |
| 4 | Proatividade investigativa | Implementada: a iniciativa própria percorre a memória inteira ao longo dos dias, pesquisa só com pergunta pública e julga antes de avisar. Ligada pelo proprietário desde 2026-12-25; falta homologar |
| 5 | Novas fontes | Em uso: notícias (fontes oficiais), clima (alerta vermelho do INMET perto de casa), agenda, GitHub, contas, encomendas e tarefas. WhatsApp não bloqueia a versão |
| 6 | Calibração | Avaliação com modelo feita em 2026-12-24 (83 de 90, mais 13 de 13 nos casos de lições e memória). Falta a parte física da [matriz de qualidade](../propostas/matriz-qualidade-v0.10.md) |

Entraram durante o desenvolvimento e estão nas versões de teste: memória nova ([contrato](memoria.md)), [mapa da memória](mapa-da-memoria.md), [editar e reenviar mensagem](editar-mensagem.md), [imagens e câmera](imagens.md), [resposta em segundo plano](resposta-em-segundo-plano.md), seletor de modelo, troca de provedor, [configurações novas](configuracoes.md), mãos livres com interrupção só por palavra e pausa com o volume zerado, instalador do Android com nova tentativa, e a licença do projeto (todos os direitos reservados).

Ainda em aberto para depois da v0.10.0: full duplex, lista de compras, despensa, refeições e tarefas pessoais.

A versão estável depende da aprovação do proprietário. O detalhe da proatividade está em [proatividade.md](proatividade.md).

## Lista de lançamento

Nada abaixo foi feito. Marque cada item na hora. Os itens com **(proprietário)** não podem ser feitos por um agente. O procedimento oficial está em [distribuição e CI](../distribuicao-e-ci.md) e [publish-dev](../publish-dev.md). O ensaio da junção com a `main` está em `artifacts/release-rehearsal/relatorio.md`, fora do repositório.

### Antes

1. **(proprietário)** Confirmar o número 0.10.0 e o codinome "Glad You Didn’t Ask". Ambos já constam em `releaseIdentity.ts` e `package.json`; o `AGENTS.md` exige a confirmação dele.
2. **(proprietário)** Decidir a revisão jurídica da cláusula de atribuição, da permissão para Google Play Services e Firebase e dos avisos de terceiros dos instaladores (pendência em [licenciamento](../licenciamento.md)). Sem isso o lançamento não sai.
3. **(proprietário)** Homologar em aparelho o que falta: Fedora físico, lembretes falados, proatividade, mãos livres com música e volume zero, atualização do Android com "Tentar de novo" (`unstable.50` para a seguinte), agenda com conta Google real.
4. Integrar a `main` na branch de desenvolvimento (um commit novo da `main`, `ce49c13`; cinco arquivos em conflito, solução descrita no relatório do ensaio). Fazer por merge, nunca por rebase nem reescrevendo o histórico. Precisa de autorização do proprietário.
5. Rodar a suíte completa na branch integrada: `npm run check`, `npm test`, `npm run test:release` em `apps/aegis-node`, `npm test` do gateway, `dotnet test backend/Aegis.sln`, testes Android e Rust, `node scripts/check-docs.mjs`.
6. Rodar a homologação de release: `gh workflow run aegis-node-ci.yml --ref <branch> -f stage=release -f full_matrix=true`. Precisa do resultado **Aegis Release Acceptance result** verde.
7. Conferir a última vez: segredos e dados pessoais (relatório do agente), licenças, `notas-da-versao.md` com a data e o que foi testado em aparelho.

### No dia

8. **(proprietário)** Autorizar o PR para a `main` (o `AGENTS.md` proíbe abrir sem ordem) e o merge. A `main` é protegida: o check **Aegis Node CI result** precisa passar.
9. Com a versão já sincronizada em 0.10.0 (`npm run version:check` em `apps/aegis-node`), disparar a distribuição nativa estável pelo workflow da `main`, com a matriz completa: `gh workflow run aegis-native-preview.yml --repo phcastello/Aegis --ref main -f sha=<SHA-completo> -f branch=main -f version=0.10.0 -f kind=normal -f platform=both`. **(proprietário)** autoriza.
10. **(proprietário)** Autorizar a promoção dos mesmos bytes: `gh workflow run aegis-native-promote.yml --repo phcastello/Aegis --ref main -f run_id=<run> -f publish=true`.
11. Publicar a API e o gateway na versão estável no servidor privado com `publish-dev --plan` primeiro, conferindo os SHAs implantados e as migrations pendentes (backup restaurado e verificado antes de qualquer migration, veja [operação privada](../operacao-privada.md)).
12. Criar a release `v0.10.0` com o texto de `notas-da-versao.md`, no mesmo padrão das anteriores (`node-v0.10.0` com os instaladores e `v0.10.0` com as notas).

### Depois

13. Confirmar que os instaladores estão disponíveis e que os feeds recomendados apontam para a estável.
14. Excluir do GitHub as páginas e os assets das pré-releases `unstable`, inclusive sobras de linhas anteriores. Preservar tags Git, histórico, o ledger de distribuição, as releases estáveis e os assets dos feeds vigentes. Conferir os feeds e os instaladores de novo.
15. Atualizar este roadmap e o Trello com a situação final.

Prontas e ainda não publicadas em 2027-01-01: a tela "Uso de IA", a tela "Gravar chamadas" e os testes que faltavam. As escolhas do período estão no [registro de decisões](registro-de-decisoes.md).
