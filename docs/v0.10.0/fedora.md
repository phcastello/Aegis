# Fedora na v0.10.0 — Glad You Didn’t Ask

A etapa 0 prepara o cliente nativo para **Fedora x86_64**, com a interface
compartilhada dos Nodes. O workflow **Aegis Fedora Test RPM** compila um pacote
de teste sem assinatura no Fedora 42. A instalação e a inicialização são
testadas no Fedora 42 e 44. O canal oficial dos Nodes segue o
[fluxo de distribuição protegido](../publish-dev.md).

## Instalação e atualização

Baixe o RPM e o arquivo SHA-256 no [portal da Aegis](https://aegis.phcastello.com/).
No diretório com os dois arquivos, confira os bytes e instale o pacote:

```sh
sha256sum --check ./*.rpm.sha256
sudo dnf install ./Aegis-*.x86_64.rpm
```

Os artefatos da CI usam o nome `Aegis-Fedora-x86_64-test-<SHA>` e incluem
o checksum em `SHA256SUMS`.

Abra **Aegis** no menu do desktop. Para atualizar, feche o aplicativo e instale
o RPM do próximo build pelo mesmo procedimento. O campo `Release` dos RPMs da
CI acompanha o número e a tentativa da execução, permitindo que o gerenciador
de pacotes ordene os builds da mesma versão. A etapa 0 usa atualização manual.

Em uma sessão gráfica com D-Bus, o Node guarda a identidade no cofre do
desktop via Secret Service. O cofre precisa estar disponível e desbloqueado
para parear. Sem o cofre, o Node informa a falha e não grava credenciais em
arquivo comum. No aplicativo empacotado, a navegação interna fica restrita a
`tauri://localhost`, origem que já consta da lista CORS da API. A versão
empacotada usa HTTPS para acessar o backend. [Secret Service](https://specifications.freedesktop.org/secret-service/latest/).

## Palavra de ativação

Em **Configurações → Áudio e voz**, ative a escuta. Com o computador pareado, o
aplicativo baixa o detector privado **Stream Open v2** do seu servidor nessa hora
(veja [como o detector chega](detector-do-servidor.md)). Também dá para importar o
arquivo, o mesmo pacote do Windows. O RPM inclui a dependência de áudio. O
arquivo do modelo não vai no RPM e o aplicativo verifica seus bytes antes de usá-lo.

A detecção de **Aegis** usa a CPU local com o microfone padrão da sessão
PipeWire e o ONNX Runtime. Depois da detecção, o Node usa a autorização do dispositivo
pareado para disputar a ativação e processar o pedido. A reprodução do chat
pausa a escuta. O modo diagnóstico mostra a detecção local na interface sem
enviar um pedido. A escuta começa desativada e depende da
sessão gráfica e do processo da Aegis em execução.
[Captura e reprodução PipeWire](https://pipewire.pages.freedesktop.org/pipewire/page_man_pw-cat_1.html) · [ONNX Runtime 1.24.2](https://pypi.org/project/onnxruntime/1.24.2/).

## Compilar no Fedora

Em Fedora x86_64, com Node 24 e Rust 1.94.0, instale as dependências e execute
na raiz do repositório:

```sh
sudo dnf install gcc gcc-c++ make pkgconf-pkg-config openssl-devel \
  webkit2gtk4.1-devel libappindicator-gtk3-devel libxdo-devel librsvg2-devel \
  file rpm
npm ci --prefix packages/aegis-client
npm ci --prefix apps/aegis-node
bash .github/scripts/build-fedora-rpm.sh
```

O RPM e `SHA256SUMS` são gravados em `artifacts/fedora-rpm/`. O script mantém
as versões do checkout e usa as dependências Rust do lockfile. A imagem Fedora
da CI está fixada por digest. [Pré-requisitos Tauri](https://v2.tauri.app/start/prerequisites/#linux) · [Empacotamento RPM](https://v2.tauri.app/distribute/rpm/).

## Verificação e limites

- A CI confere o pacote e o checksum, instala o RPM, valida a entrada de menu
  e verifica as bibliotecas do executável. Em uma sessão gráfica isolada com
  Xvfb e D-Bus, inicia o executável instalado como usuário comum e exige que a
  janela da Aegis apareça com o processo ainda ativo.
- A primeira prévia podia abortar ao receber um evento de retomada antes de
  registrar o estado do Node. A inicialização do transporte acontece no
  `setup`, e a retomada usa o estado quando ele estiver disponível.
- A homologação gráfica deve cobrir pareamento e preservação do NodeId após
  reinício, conversa sincronizada, pesquisa com fontes, anexos, arquivos
  gerados pelo workspace, voz manual e notificações do desktop. Deve incluir
  uma atualização manual entre dois RPMs sem redefinir o perfil.
- A homologação da palavra de ativação usa o modelo privado, um microfone
  padrão e um dispositivo pareado. Primeiro verifique a detecção em modo
  diagnóstico. Depois desative o diagnóstico, diga **Aegis**, aguarde o sinal,
  faça um pedido e confirme a resposta pelo alto-falante. Confira também que
  desligar a escuta libera o microfone.
