# Fedora na v0.10.0 — Glad You Didn’t Ask

A etapa 0 prepara o cliente nativo para **Fedora 44 x86_64**, com a interface
compartilhada dos Nodes. O primeiro RPM é um artefato de teste sem assinatura,
disponibilizado pelo workflow **Aegis Fedora Test RPM**. O canal oficial dos
Nodes continua seguindo o [fluxo de distribuição protegido](../publish-dev.md).

## Instalação e atualização

Na execução do workflow para o commit que deseja testar, baixe e extraia o
artefato `Aegis-Fedora-x86_64-test-<SHA>`. No diretório extraído, confira os
bytes e instale o pacote:

```sh
sha256sum --check SHA256SUMS
sudo dnf install ./Aegis-*.x86_64.rpm
```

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

- A CI foi configurada para conferir o pacote e seu checksum, instalar em uma
  raiz Fedora vazia, validar a entrada de menu e verificar se todas as
  bibliotecas do executável estão disponíveis lá. Sintaxe Bash e YAML,
  regras de CI e o contrato simulado do script foram verificados localmente.
  [DNF5 installroot](https://dnf5.readthedocs.io/en/stable/misc/installroot.7.html).
- A homologação gráfica deve cobrir pareamento e preservação do NodeId após
  reinício, conversa sincronizada, pesquisa com fontes, anexos, arquivos
  gerados pelo workspace, voz manual e notificações do desktop. Deve incluir
  uma atualização manual entre dois RPMs sem redefinir o perfil.
- A primeira entrega tem como alvo voz manual e notificações com o Node em
  execução. Wake word, hands-free nativo, barge-in, execução local com o
  aplicativo fechado e atualização no feed precisam de validação ou
  implementação própria antes de contar como paridade. Os trabalhos executados
  pelo backend são independentes do processo local.
- Fedora 43 está fora da cobertura inicial. Ele usa glibc 2.42 e o ambiente de
  build Fedora 44 usa 2.43. A compatibilidade depende do binário produzido e
  precisa de instalação e execução nessa versão. [Fedora 43](https://packages.fedoraproject.org/pkgs/glibc/glibc/fedora-43-updates.html) · [Fedora 44](https://packages.fedoraproject.org/pkgs/glibc/glibc/fedora-44-updates.html).
