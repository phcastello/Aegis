# Documentação da Aegis

O [README principal](../README.md) apresenta a linha atual do projeto. Esta
documentação reúne os contratos e limites das funcionalidades, os registros de
verificação e os procedimentos de distribuição da API, do gateway estático e
dos aplicativos nativos.

- [Desenvolvimento nativo](../apps/aegis-node/README.md): requisitos e comandos atuais.
- [Desenvolvimento e testes](testes.md): suítes, execução e limites das evidências.
- [Licenciamento](licenciamento.md): todos os direitos reservados, avisos de terceiros e inventário do que a Aegis distribui.
- [Provedores de IA](provedores-ia.md) explica como configurar modelos, chaves e fallback.
- [Operação privada](operacao-privada.md): Compose, migrations, backup e recuperação.
- [Notas da v0.10.0](v0.10.0/notas-da-versao.md), [roteiro e lista de lançamento](v0.10.0/roadmap.md) e [aplicativo Fedora](v0.10.0/fedora.md).
- [Lembretes e tarefas (v0.11.0)](v0.11.0/lembretes-e-tarefas.md): Feito, Vi e tarefa sem horário; o desenho da etapa e o que cada entrega faz.
- [Viagem (v0.11.0)](v0.11.0/viagem.md): roteiro e avisos a partir dos e-mails, pela conversa; entrega V1, só servidor.
- [Configurações reorganizadas (v0.10.0)](v0.10.0/configuracoes.md): seções, grupos, lugares das funções e verificação.
- [Latência da voz de ponta a ponta (v0.10.0)](v0.10.0/latencia-ponta-a-ponta.md): onde o tempo vai, o que dá para cortar para a resposta começar em até 3 s e as decisões pendentes.
- [Memória por afirmações (v0.10.0)](v0.10.0/memoria.md): dados, aprendizado, busca, voz, esquecimento e volta.
- [Implementação v0.7.2 para revisão](v0.7.2-implementation.md): UX, ativação geográfica, mensagens proativas e validação pendente.
- [Manutenção pós-v0.7.1](manutencao-pos-v0.7.1.md): checkpoints, resultados e pendências.
- [Captura de áudio](audio-maintenance-validation.md), [Web Push legado](web-push-legado.md)
  e [distribuição/CI](distribuicao-e-ci.md): comportamento implementado e evidências.
- [Cliente de modelo](reducao-cliente-modelo.md) e [dependências](reducao-dependencias.md):
  remoções seletivas e consumidores preservados.
- [Configuração de FCM Android](android-fcm-setup.md): entrega nativa, distinta do Web Push antigo.
- Notas de lançamento: [v0.7.0](v0.7.0-release-notes.md), [v0.7.1](v0.7.1-release-notes.md),
  [v0.7.2](v0.7.2-release-notes.md), [v0.8.0](v0.8.0-release-notes.md) e [v0.10.0](v0.10.0/notas-da-versao.md).

O [registro integrado da v0.7.0](v0.7.0-completion.md), seus documentos Stage 01–07,
os relatórios de verificação e o [README anterior](arquivo/README-ate-v0.7.1.md)
são fontes históricas. Os caminhos dos Stages foram preservados porque scripts de
publicação e relatórios podem referenciá-los. As previews retiradas têm fonte em
commits preservados; seus binários não estão mais disponíveis. As versões estáveis
continuam nos links oficiais do README.
