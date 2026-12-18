# Aegis v0.9.0 — Thinking Outside

Aegis é uma assistente pessoal desenvolvida para uso próprio, com foco em privacidade, controle e uma personalidade própria. Reúne conversa por texto e voz, memória, integrações com Google, lembretes e ações nos dispositivos pareados.

O backend e os dados são administrados pelo proprietário. Os modelos de linguagem são acessados por API; a Aegis não é uma IA inteiramente local nem um serviço público de cadastro.

**Versão estável.** [Notas da v0.9.0](https://github.com/phcastello/Aegis/releases/tag/v0.9.0)

## O que ela faz

- **Conversa:** respostas em streaming, histórico, transcrição de voz e reprodução por TTS.
- **Pesquisa web** com citações e trabalhos que podem continuar em segundo plano.
- **Anexos e Python** para ler documentos, imagens, planilhas e vídeos, cruzar dados e entregar arquivos na conversa.
- **Instruções personalizadas** para ajustar como a Aegis responde.
- **Hands-free:** ativação local por “Aegis” no Android e Windows, continuidade de conversa, interrupção por voz e coordenação para um Node responder à chamada.
- **Memória e integrações:** recuperação de informações pessoais e operações conversacionais com Gmail e Google Calendar.
- **Lembretes:** avisos únicos ou recorrentes, reconhecimento e adiamento, com entrega aos dispositivos elegíveis.
- **Lugares:** lembretes de chegada e saída no Android, considerando os locais cadastrados e o celular escolhido como fonte de localização.
- **Proatividade:** acompanhamento de falhas que exigem atenção, com comunicação relevante e correlação de incidentes para reduzir avisos redundantes.

Cada instalação nativa pareada é um **Node**: um dispositivo com identidade, permissões, capacidades e disponibilidade próprias.

## Plataformas

| Cliente | Disponível na versão estável |
| --- | --- |
| Android ARM64 | Chat, hands-free, notificações nativas, lembretes e monitoramento geográfico em segundo plano. |
| Windows x86_64 | Chat, hands-free, notificações nativas, gerenciamento dos dispositivos e execução na bandeja. |

O antigo chat Web/PWA deu lugar a uma página de downloads e retorno das autorizações Google na v0.8.0. A conversa é feita nos aplicativos nativos.

## Baixar e atualizar

| Plataforma | Instalador oficial |
| --- | --- |
| Android | [Aegis-Android-arm64.apk](https://github.com/phcastello/Aegis/releases/download/node-v0.9.0/Aegis-Android-arm64.apk) |
| Windows | [Aegis-Windows-x86_64-Setup.exe](https://github.com/phcastello/Aegis/releases/download/node-v0.9.0/Aegis-Windows-x86_64-Setup.exe) |

As assinaturas e os hashes acompanham os instaladores, configurados para o backend pessoal do projeto. [Distribuição nativa da v0.9.0](https://github.com/phcastello/Aegis/releases/tag/node-v0.9.0)

**Atualize por Configurações → Atualizações ou instale sobre a versão existente. Não desinstale para atualizar.** O Android solicita confirmação para instalar o APK. No Windows, o SmartScreen pode indicar editor desconhecido: a assinatura do updater é independente de um certificado comercial de editor.

## Primeiro uso

O chat pode ser usado sem pareamento. Para receber lembretes nativos, abra **Configurações → Dispositivos** e pareie a instalação com um código temporário gerado por outro Node ou pelo administrador do backend.

Para usar hands-free, pareie o Node, importe o modelo de ativação privado em **Configurações → Áudio e voz → Hands-free**, conceda a permissão de microfone e ative a escuta. No Android, selecione a Aegis também como assistente do sistema. O modelo privado não acompanha os instaladores e não precisa ser reimportado quando já válido.

Para lembretes geográficos, selecione o celular que fornece sua localização, conceda as permissões de localização precisa e em segundo plano e cadastre o lugar no mapa. Depois, crie a regra pela interface ou pelo chat:

> Quando eu sair da faculdade, me lembre de comprar leite.

A área real representa o lugar. Uma área de proximidade, aprovada separadamente, pode iniciar verificações temporárias: entrar nela não equivale a chegar ao destino. Uma regra salva precisa estar sincronizada com o celular para funcionar localmente.

## Arquitetura

| Diretório | Responsabilidade |
| --- | --- |
| `backend/` | API e serviços .NET para conversa, integrações, memória, pesquisa, análise de arquivos, lembretes e gerenciamento de Nodes. |
| `apps/aegis-node/` | Aplicativo Tauri 2 para Android e Windows, com Rust e integração nativa Android. |
| `packages/aegis-client/` | Interface Vue compartilhada pelos aplicativos Android e Windows. |
| `frontend/aegis-pwa/` | Gateway estático de downloads e retorno OAuth, proxy HTTP da API e transição do antigo service worker (nome de diretório legado). |
| `docs/` | Documentação técnica e registros dos lançamentos. |

PostgreSQL mantém o estado persistente; Qdrant e Neo4j dão suporte às projeções da memória. O TTS é um serviço separado. A configuração de provedores e credenciais pertence ao backend, não ao frontend.

## Privacidade e limites

O uso de APIs de modelos, transcrição, Google, mapas e notificações envolve serviços externos conforme a configuração e as funções utilizadas. Administrar o backend localmente não significa que todo processamento ocorra no próprio dispositivo.

A localização usa eventos geográficos e aquisições temporárias, não GPS permanentemente ativo. Permissões, precisão e restrições do Android podem afetar a detecção. Com o backend inacessível, regras previamente sincronizadas podem notificar localmente; os requisitos de localização do Android continuam valendo. Ações pendentes são reconciliadas ao recuperar conexão.

O comportamento de memória registrado na [issue #23](https://github.com/phcastello/Aegis/issues/23) permanece adiado. A referência experimental de mídia externa do Android continua na [issue #27](https://github.com/phcastello/Aegis/issues/27). As verificações de voz e execução em segundo plano têm os limites descritos nas [notas da v0.8.0](docs/v0.8.0-release-notes.md#limitações-conhecidas).

## Filosofia de desenvolvimento

Antes de projetar uma funcionalidade, estudamos como empresas ou projetos reconhecidos já resolveram o mesmo problema em uso real. Consultamos documentação, código ou estudos dos próprios responsáveis para entender o que funciona, em quais condições e com quais limitações. Na Aegis, registramos a escolha e verificamos se ela atende ao uso previsto na etapa atual do planejamento.

Preferimos soluções que continuem funcionando quando o proprietário trocar de aparelho ou acrescentar um Node. Quando uma plataforma oferece um recurso específico, a Aegis verifica se ele está disponível. Se houver uma alternativa compatível com o escopo da versão, ela pode atender os demais dispositivos. Um exemplo é a [escolha de qual Node responde à chamada de voz](docs/v0.8.0/windows-hands-free.md#sistemas-estudados).

## Desenvolvimento e documentação

O projeto é pessoal e usa configuração própria de infraestrutura. Revise [`.env.example`](.env.example), [`docker-compose.yml`](docker-compose.yml) e o [procedimento de operação privada](docs/operacao-privada.md), incluindo migrations, antes de executar uma instância. O [índice técnico](docs/README.md) reúne desenvolvimento, testes e histórico.

- [Cliente nativo: comandos de desenvolvimento e build](apps/aegis-node/README.md)
- [Histórico técnico da implementação](docs/v0.7.0-completion.md)

O [registro técnico da v0.7.2](docs/v0.7.2-implementation.md) preserva as etapas de desenvolvimento e suas evidências. Os relatos antigos ficam no [arquivo histórico](docs/arquivo/README-ate-v0.7.1.md).

## Histórico de versões estáveis

| Versão | Codinome | Principais mudanças |
| --- | --- | --- |
| [v0.9.0](https://github.com/phcastello/Aegis/releases/tag/v0.9.0) | Thinking Outside | Pesquisa web com fontes, anexos multimodais, análises em Python e instruções personalizadas. |
| [v0.8.0](docs/v0.8.0-release-notes.md) | I Miss the Peace and Quiet | Ativação por voz, continuidade da conversa e coordenação entre Nodes. |
| [v0.7.2](docs/v0.7.2-release-notes.md) | It's Not Stalking. It's a Feature. | Avisos proativos, conversas simultâneas e feed único de atualizações. |
| [v0.7.1](docs/v0.7.1-release-notes.md) | It's Not Stalking. It's a Feature. | Corrigiu a exibição do codinome na barra lateral e em Sobre. |
| [v0.7.0](docs/v0.7.0-release-notes.md) | It's Not Stalking. It's a Feature. | Apps Android e Windows, Nodes pareados, lembretes recorrentes e geográficos. |
| [v0.6.1](https://github.com/phcastello/Aegis/tree/v0.6.1) | Yeah, I know. | Conversas mais naturais, busca de memória no chat e recuperação de integrações. |
| [v0.6.0](https://github.com/phcastello/Aegis/tree/v0.6.0) | Yeah, I know. | Memória persistente com extração automática e recuperação híbrida. |
| [v0.5.1](https://github.com/phcastello/Aegis/tree/v0.5.1) | — | Criação de eventos recorrentes no Google Calendar. |
| [v0.5.0](https://github.com/phcastello/Aegis/tree/v0.5.0) | Knock Knock | Lembretes pontuais, notificações Web Push e confirmação de recebimento. |
| [v0.4.1](https://github.com/phcastello/Aegis/tree/v0.4.1) | Booked! | Polimento da interface e proatividade seletiva ao usar ferramentas. |
| [v0.4.0](https://github.com/phcastello/Aegis/tree/v0.4.0) | Booked! | Integração conversacional com o Google Calendar. |
| [v0.3.3](https://github.com/phcastello/Aegis/tree/v0.3.3) | Now We're Talking! | Interface redesenhada com visual mais limpo. |
| [v0.3.2](https://github.com/phcastello/Aegis/tree/v0.3.2) | Now We're Talking! | Uso de ferramentas, streaming e integração com Gmail mais confiáveis. |
| [v0.3.1](https://github.com/phcastello/Aegis/tree/v0.3.1) | Now We're Talking! | Entrada por voz com botão e melhorias nos controles de conversa. |
| [v0.3.0](https://github.com/phcastello/Aegis/tree/v0.3.0) | Now We're Talking! | Resposta falada, reprodução persistente e cancelamento de turnos. |
| [v0.2.1](https://github.com/phcastello/Aegis/tree/v0.2.1) | Inbox Familiar | Conexão ao Gmail, resumos de e-mails e organização da caixa de entrada. |
| [v0.2.0](https://github.com/phcastello/Aegis/tree/v0.2.0) | Neural Uplink | Adoção de modelos da OpenAI para interpretar e responder aos pedidos. |
| [v0.1.4](https://github.com/phcastello/Aegis/tree/v0.1.4) | Where Were We? | Histórico de conversas com títulos automáticos. |
| [v0.1.3](https://github.com/phcastello/Aegis/tree/v0.1.3) | Finally, It's Raining! | Respostas em streaming e suporte a Markdown. |
| [v0.1.2](https://github.com/phcastello/Aegis/tree/v0.1.2) | Bonk the Bot! | Avaliação das respostas da assistente. |
| [v0.1.1](https://github.com/phcastello/Aegis/tree/v0.1.1) | Finding My Voice | Ajustes de comportamento e tom da conversa. |
| [v0.1.0](https://github.com/phcastello/Aegis/tree/v0.1.0) | Hello, Aegis | Primeira versão funcional e acessível. |

## Licença e autoria

**Aegis — criada originalmente por Pedro Hasson Castello.**
Copyright (C) 2026 Pedro Hasson Castello, quanto às suas contribuições originais.

O código original da Aegis é disponibilizado sob a GNU Affero General Public
License **versão 3 exclusivamente** (`AGPL-3.0-only`), com os termos adicionais
de atribuição razoável da seção 7(b) nos arquivos que os indicam. Consulte
[`LICENSE`](LICENSE), [`ADDITIONAL_TERMS.md`](ADDITIONAL_TERMS.md),
[`AUTHORS.md`](AUTHORS.md) e [`NOTICE.md`](NOTICE.md). O texto da AGPLv3 em
`LICENSE` é integral e inalterado; os termos adicionais ficam separados.

É permitido usar, modificar e redistribuir o material licenciado, inclusive
comercialmente, cumprindo as condições aplicáveis. Forks que contenham esse
material devem preservar a atribuição correta à criação original nos avisos
legais, inclusive nos avisos das interfaces abrangidas pela AGPLv3. Uma seção
Sobre/Legal acessível é suficiente; a apresentação pode ser adaptada, sem
exigência de branding permanente na tela principal. Na aplicação original,
esses avisos estão em **Configurações → Sobre**.

`AGPL-3.0-only` autoriza exclusivamente a versão 3 da licença. A alternativa
`AGPL-3.0-or-later` permitiria ao destinatário optar também por versões futuras
publicadas pela FSF. Este projeto escolhe **-only**; o exemplo “or any later
version” no apêndice da licença é um modelo de aplicação, não a escolha feita
pelo projeto.

Ao distribuir, forneça o Código-Fonte Correspondente conforme as seções 4 a 6;
ao oferecer uma versão modificada para interação remota, observe também a
seção 13. Isso não exige enviar melhorias ao repositório original nem publicar
toda alteração de uso privado. Fornecido SEM GARANTIA, nos limites legais e
conforme as seções 15 a 17 da licença.

Dependências e outros materiais de terceiros conservam seus próprios termos.
**Há pendências antes de uma nova distribuição**, como o inventário dos artefatos
finais e a revisão jurídica; veja a [análise de licenciamento](docs/licenciamento.md).
A cláusula adicional de atribuição e a permissão da seção 5 para Google Play Services e
Firebase podem merecer revisão jurídica.
