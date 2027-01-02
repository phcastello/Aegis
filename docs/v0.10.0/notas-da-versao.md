<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

# Aegis v0.10.0: Glad You Didn’t Ask

Texto final, pronto para a release. A data de publicação e o link dos instaladores entram na hora de publicar (veja a [lista de lançamento](roadmap.md#lista-de-lançamento)). O que foi visto em aparelho e o que não foi está nas seções abaixo.

Formato: [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/). Comparado com a v0.9.0 (2026-11-29). Cobre tudo até `0.10.0-unstable.51` (2027-01-01, fonte `5ebf2a86`).

## Em resumo

A Aegis passa a avisar por iniciativa própria e com mais critério, lembra de forma mais fiel, fala lembretes no celular, mostra quanto gasta de IA, ganha a versão para Fedora e passa a declarar todos os direitos reservados: o código é público só para leitura.

## Comprovado em uso

"Em uso" quer dizer que roda no servidor do proprietário desde as versões de teste. Só o que está escrito como confirmado foi visto funcionando por ele.

### Adicionado

- **Sentinels** (avisos automáticos): Gmail com resumo que diz o que aconteceu, contas a pagar e encomendas, notificações do GitHub, mudanças na agenda das próximas 48 horas, notícias de fontes oficiais com motivo do silêncio, alerta vermelho do INMET só quando ele está perto de casa. Os avisos do dia ficam agrupados na conversa.
- **Memória nova**, por afirmações com data: guarda planos como planos, corrige quem, o quê e quando, e não traz de volta uma leitura já corrigida. A memória antiga foi importada. Há também um **mapa da memória** com grupos, legendas e datas.
- **Câmera, fotos e arquivos** no botão **+** do celular. A câmera foi confirmada funcionando na `unstable.45`; o menu, no celular dele.
- **Editar e reenviar uma mensagem**, e guardar o rascunho por conversa.
- **Escolha do modelo de resposta** na barra de mensagem e troca de provedor quando falta crédito, com uma linha discreta avisando.
- **Configurações reorganizadas**: grupos, ícones e textos de ajuda dobráveis.
- **Resposta em segundo plano**: a resposta digitada continua no servidor mesmo se a conexão cair.
- **Licença**: todos os direitos reservados, sem licença concedida; autoria e avisos de terceiros em Configurações → Sobre.

### Alterado

- Por voz, só uma palavra reconhecida interrompe a Aegis, para que ruído não a cale. Teste com fala sobre ruído: 80 de 80 acertos; com a TV ligada e no celular, a interrupção ainda precisa de prova (veja abaixo).
- A pesquisa por voz para em 20 segundos, diz o que achou e oferece pesquisar mais a fundo. Fala longa do proprietário vai até 2 minutos.

### Corrigido

- **Detector no Windows e no Fedora**: ele vem do servidor do proprietário ao ligar a escuta, sem importar arquivo à mão. O arquivo não fica no repositório, nos instaladores nem na release. Importar o arquivo continua possível.
- **Tela "Dados locais"** (Áudio e voz, Windows e Fedora): sumiu o título solto, com uma borda estranha, quando não há coleta local.
- Vários casos de silêncio no modo mãos livres (fala longa cortada, pedido perdido, resposta que nunca termina).
- Arquivos perdidos quando várias ferramentas de uma resposta publicavam ao mesmo tempo.
- Avisos retidos que se perdiam, e tela pausada que prometia avisos que não viriam.

## Adicionado, mas ainda não visto em uso

- **Uso de IA** (Configurações): cada chamada a um modelo deixa uma linha sem texto (finalidade, provedor, modelo, tokens, buscas, resultado). A tela mostra o gasto estimado, só para modelos de preço conhecido ([provedores](../provedores-ia.md)). Entrou na `unstable.51`; ainda não foi vista em uso.
- **Gravar chamadas** (Configurações → Áudio e voz, celular, Windows e Fedora): grava chamadas guiadas de "Aegis" e outras falas para treinar de novo a palavra de ativação. Nada começa sozinho e nada é enviado sem ele ([detalhe](hands-free-gravar-chamadas.md)). Entrou na `unstable.51`; ainda não foi vista em uso.
- **Iniciativa própria** com lugar fixo na rotina, memória revisitada em até 14 dias e, nas configurações, a cobertura da memória, os assuntos investigados e quando olha de novo ([proatividade](proatividade.md)). Entrou depois da `unstable.50`; ainda não foi vista em uso.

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
- Todos os direitos reservados, por decisão do proprietário: o código é público só para leitura, e usar, copiar ou distribuir exige permissão por escrito. Não houve revisão jurídica. Detalhes em [licenciamento](../licenciamento.md).
- O que entrou depois da `unstable.50` passou em testes automáticos e simulados, sem chamada paga ao vivo.

## Para quem vai atualizar

O servidor recebe migrações compatíveis de banco (memória, lições, regras de remetente do Gmail, tarefas agendadas, modelo do chat). A publicação exige backup restaurado e verificado, como em qualquer migração ([operação privada](../operacao-privada.md)).

## O detector de ativação vem do seu servidor

- Ao ligar "Escutar Aegis" num aparelho pareado que ainda não tem o detector, a Aegis baixa o arquivo do seu servidor (`GET /api/nodes/wake-model`), confere a assinatura fixada no aplicativo e instala. Só então a escuta liga. Importar o arquivo à mão continua disponível.
- O arquivo fica em `model/aegis-open-v2.zip`, dentro da pasta da coleta de ativação do servidor (limite de 4 MiB). Ele nunca vai para o repositório, para os instaladores nem para as versões publicadas. Sem o arquivo, o servidor responde `wake_model_missing` e o aplicativo pede a importação.
- Sem internet, sem o arquivo no servidor ou com assinatura diferente: o aplicativo explica em uma frase, a escuta continua desligada e um detector já instalado não é tocado. Não há download em segundo plano.
