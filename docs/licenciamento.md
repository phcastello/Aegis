<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

# Licenciamento da Aegis

Decisão do titular (2027-01-01), válida a partir da v0.10.0: **todos os direitos reservados**. O código é público somente para leitura e nenhuma licença é concedida. Copiar, modificar, distribuir, usar comercialmente ou vender exige autorização prévia e por escrito. O texto, em português e inglês, está em [`LICENSE`](../LICENSE). A licença aberta anterior e seus termos adicionais saíram da árvore atual; continuam no histórico do Git, e quem baixou uma versão antiga mantém os direitos dessa cópia.

Esta página é um registro técnico, não parecer jurídico.

## O que vale hoje

- O que não é nosso mantém a licença do titular: [`NOTICE.md`](../NOTICE.md) delimita o que é próprio e o que é de terceiros, e [`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md) lista cada biblioteca dos instaladores, com a licença e o texto. Ambos aparecem em Configurações → Sobre, que também traz `LICENSE` e [`AUTHORS.md`](../AUTHORS.md).
- Cada arquivo nosso tem uma linha: `Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.` Arquivos novos seguem o mesmo padrão. Ficam sem ela as migrations do EF já publicadas (`scripts/publish_dev.py` fixa o SHA-256 delas), arquivos gerados e texto de terceiros.
- Manifestos: `"license": "UNLICENSED"` nos `package.json`; `publish = false` e nenhum campo `license` nos `Cargo.toml`; o pacote RPM declara `LicenseRef-Proprietary` e o `copyright` em `tauri.conf.json`.
- Quem contribuir precisa de um acordo escrito antes.

## Inventário do que a Aegis distribui (2027-01-01)

Nada do que é ligado aos nossos programas é GPL. No Fedora, GTK, WebKitGTK e GStreamer (LGPL) são usados por ligação dinâmica: vêm do sistema e não são copiados para o RPM. Programas GPL só existem ao lado, como processos separados.

| Onde | Origem e evidência | Licenças |
| --- | --- | --- |
| Crates Rust (Windows 328, Fedora 424, Android 312) | `cargo metadata --locked` por destino, `scripts/licenses/collect.py` | MIT, Apache-2.0, BSD, ISC, Zlib, Unicode-3.0, CDLA-Permissive-2.0 e 5 crates MPL-2.0 (`cssparser`, `cssparser-macros`, `dtoa-short`, `option-ext`, `selectors`; copyleft só dos próprios arquivos, e o código-fonte deles está nos crates públicos) |
| Pacotes npm de produção | `package-lock.json` dos três pacotes, `collect.py` | MIT, ISC, BSD, Apache-2.0, Python-2.0 (`argparse`), `(MPL-2.0 OR Apache-2.0)` (DOMPurify) |
| Android (Gradle, 140 artefatos) | `gradlew :app:dependencies`, `scripts/licenses/gradle_licenses.py` | Apache-2.0 (AndroidX, Material, OkHttp, Okio, Kotlin, kotlinx, Jackson, Guava, JetBrains), MIT (ONNX Runtime). Play Services, Firebase e Data Transport: termos próprios do Google, usados como biblioteca |
| Android nativo (mãos livres) | avisos em `assets/licenses/` do APK | TensorFlow Lite Micro, FlatBuffers, gemmlowp, ruy, Abseil (Apache-2.0); KissFFT, libfvad, WebRTC audio processing (BSD-3-Clause); OkHttp Public Suffix List (MPL-2.0) |
| Fedora e Windows | `tauri.*.conf.json`, `src-tauri/licenses/` | ONNX Runtime (MIT), Sonora/WebRTC (BSD-3-Clause). No Fedora, GTK, WebKitGTK, AppIndicator, polkit e GStreamer (LGPL) são pacotes do sistema instalados pelo `dnf` e ligados dinamicamente, sem cópia nossa no RPM. No Windows, o WebView2 é do sistema |
| Backend (NuGet) | `*.csproj` | Google.Apis.Auth e Neo4j.Driver (Apache-2.0), Npgsql (PostgreSQL), Humanizer, Swashbuckle, EF Core e Microsoft.Extensions (MIT) |
| Imagem do backend | `backend/Dockerfile` | `ffmpeg`, `poppler-utils`, `libvips-tools` e `util-linux` (GPL/LGPL do Debian) são executados como programas separados (`Process`), nunca ligados. Só o servidor do titular roda essa imagem; ela não é distribuída |
| Motor de scripts | `backend/script-runtime/libraries.lock`, `build.sh` | CPython (PSF), wasmtime (Apache-2.0 com exceção LLVM), zlib, WASI SDK; `openpyxl`, `et_xmlfile`, `pypng` (MIT), `defusedxml` (PSF), `pypdf` (BSD-3-Clause) |
| Imagens de terceiros (Compose) | `docker-compose.yml` | PostgreSQL, Qdrant (Apache-2.0), Neo4j Community (GPL-3.0, serviço separado acessado pela rede), nginx |

Resultado: nenhuma incompatibilidade. Onde verificar de novo: quem trocar uma biblioteca ou imagem deve rodar os dois scripts de `scripts/licenses/` e regenerar `THIRD-PARTY-NOTICES.md` com `scripts/licenses/notices.py`.

Não verificado: as licenças do Android e do NuGet foram classificadas pelo publicador, porque o cache do Gradle não tem os POMs e o `dotnet` não existe nesta máquina; os pacotes do sistema das imagens Docker não foram listados com `dpkg`. Nenhum deles é GPL/LGPL ligado, mas a conferência formal ficou para o primeiro ambiente com rede.

## Fontes

- [Termos de Serviço do GitHub, D.5](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service): quem torna um repositório público permite que outros o vejam e façam fork dentro do GitHub.
- [choosealicense.com, "No license"](https://choosealicense.com/no-permission/): sem licença, ninguém mais pode copiar, distribuir ou modificar.
