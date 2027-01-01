<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

# Aegis v0.10.0: Glad You Didn’t Ask

Rascunho de 2026-12-31 para revisão do proprietário. Ainda não foi publicado. A data, o link dos instaladores e a linha "testado em aparelho" são preenchidos no dia do lançamento (veja a [lista de lançamento](roadmap.md#lista-de-lançamento)).

Formato: [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/). Comparado com a v0.9.0 (2026-11-29). Versão mais recente de teste: `0.10.0-unstable.50`.

## Em resumo

A Aegis passa a avisar por iniciativa própria e com mais critério, lembra de forma mais fiel, fala lembretes no celular, ganha a versão para Fedora e passa a ter a licença definida: todos os direitos reservados (código público só para leitura).

## Comprovado em uso

"Em uso" quer dizer que roda no servidor do proprietário desde as versões de teste. Só o que está escrito como confirmado foi visto funcionando por ele.

### Adicionado

- **Sentinels** (avisos automáticos): Gmail com resumo que diz o que aconteceu, contas a pagar e encomendas, notificações do GitHub, mudanças na agenda das próximas 48 horas, notícias de fontes oficiais com motivo do silêncio, alerta vermelho do INMET só quando ele está perto de casa. Os avisos do dia ficam agrupados na conversa.
- **Memória nova**, por afirmações com data: guarda planos como planos, corrige quem, o quê e quando, e não traz de volta uma leitura já corrigida. A memória antiga foi importada. Há também um **mapa da memória** com grupos, legendas e datas.
- **Câmera, fotos e arquivos** no botão **+** do celular. A câmera foi confirmada funcionando na `unstable.45`; o menu, no celular dele.
- **Editar e reenviar uma mensagem**, e guardar o rascunho por conversa.
- **Escolha do modelo de resposta** no cabeçalho do chat e troca de provedor quando falta crédito, com uma linha discreta avisando.
- **Configurações reorganizadas**: grupos, ícones e textos de ajuda dobráveis.
- **Resposta em segundo plano**: a resposta digitada continua no servidor mesmo se a conexão cair.
- **Licença**: todos os direitos reservados (código público somente para leitura, sem licença concedida), autoria e avisos de terceiros em Configurações → Sobre.

### Alterado

- Por voz, só uma palavra reconhecida interrompe a Aegis; ruído ou TV não a calam. Teste com fala sobre ruído: 80 de 80 acertos, mas no celular a interrupção ainda precisa de prova (veja abaixo).
- A pesquisa por voz para em 20 segundos, diz o que achou e oferece pesquisar mais a fundo. Fala longa do proprietário vai até 2 minutos.

### Corrigido

- Vários casos de silêncio no modo mãos livres (fala longa cortada, pedido perdido, resposta que nunca termina).
- Arquivos perdidos quando várias ferramentas de uma resposta publicavam ao mesmo tempo.

## Ainda precisa de teste em aparelho

Estes itens passaram nos testes automáticos e nos simulados, mas nenhum teste automático prova o aparelho de verdade.

- **Fedora**: o aplicativo e o RPM em um notebook físico (pareamento, palavra de ativação, atualização).
- **Lembretes falados**: o celular falando sozinho quando nenhum outro aparelho está em uso; fala com mídia tocando no Windows.
- **Proatividade contextual e investigativa**: aprender pelas conversas e pesquisar ao longo dos dias. Vem desligada por padrão.
- **Mãos livres**: chamar com música tocando; pausa com o volume no zero no celular, no Windows e no Fedora; interrupção por palavra no celular (o proprietário achou lenta em 2026-12-29; a correção foi publicada depois e não foi reavaliada) e com TV ligada.
- **Atualização do Android**: o instalador travou em atualizações de teste seguidas (`.44` para `.45`, `.46` para `.47`). A correção com "Tentar de novo" só será provada da `unstable.50` para a próxima.
- **Resposta em segundo plano** com o Android suspendendo a página; **editar mensagem** e **Enter no campo de mensagem** no aparelho.
- **Agenda com conta Google real**: os campos de conflito só foram testados com respostas simuladas.
- **Calibração dos avisos**: a avaliação com modelo deu 83 de 90 (mais 13 de 13 nos casos de lições e memória); falta a parte física da [matriz de qualidade](../propostas/matriz-qualidade-v0.10.md).

## Limites conhecidos

- WhatsApp não entra nesta versão.
- O inventário completo de licenças dos instaladores e a revisão jurídica da cláusula de atribuição continuam pendentes ([licenciamento](../licenciamento.md)).

## Para quem vai atualizar

O servidor recebe migrações compatíveis de banco (memória, lições, regras de remetente do Gmail, tarefas agendadas, modelo do chat). A publicação exige backup restaurado e verificado, como em qualquer migração ([operação privada](../operacao-privada.md)).
