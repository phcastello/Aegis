# Licenciamento da Aegis — proposta e verificação

Data: 11 de novembro de 2026 (análise da proposta, commit `7f3c3ec`).
Atualização: 17 de dezembro de 2026, para a versão 0.10.0. As decisões do
titular estão na seção Resultado. O restante deste documento é o registro da
análise de novembro sobre a base `8607dc0`, salvo onde está marcado como atualizado.
Base examinada: [`8607dc009b20fda001f69b43e506b18bbfa837be`](https://github.com/phcastello/Aegis/commit/8607dc009b20fda001f69b43e506b18bbfa837be),
branch `main` de `phcastello/Aegis`.

## Resultado

Proposta: GNU AGPL versão 3 exclusivamente, com preservação de atribuição
razoável de Pedro Hasson Castello como criador original, conforme a seção 7(b).
`LICENSE` contém o texto oficial integral; `ADDITIONAL_TERMS.md` contém a
condição separada; `AUTHORS.md` registra a autoria e `NOTICE.md` delimita o
material próprio e de terceiros. O README explica os direitos e as obrigações.

Decisões do titular (17/12/2026), aplicadas na versão 0.10.0:

- licença `AGPL-3.0-only` (não `or-later`);
- termo de atribuição da seção 7(b) mantido em `ADDITIONAL_TERMS.md`, com o nome
  "Pedro Hasson Castello" nos avisos legais;
- permissão adicional da seção 7 para Google Play Services e Firebase, em
  `ADDITIONAL_TERMS.md`, seção 5. Com ela, a distribuição Android não fica adiada
  por causa dessas bibliotecas;
- desenhos e animações Ruri criados pelo próprio titular, cobertos pela licença do projeto.

Continuam pendentes antes de uma nova distribuição: o inventário das licenças dos
artefatos finais, as dependências transitivas Android/Firebase/Play Services, e
a revisão jurídica da cláusula de atribuição e da permissão da seção 5. A análise
é técnica, não parecer jurídico; revisão de advogado recomendada antes do lançamento.

## Repositório, licença anterior e autoria

O repositório encontrado é [`phcastello/Aegis`](https://github.com/phcastello/Aegis),
distinto de `phcastello/aegis-tts`. A conta conectada é `phcastello`, proprietária
do repositório, com permissões de administração e escrita. O pedido autoriza
a preparação da mudança em branch própria e PR, sem autorizar merge ou release.
Registro histórico: essa autorização era específica daquele pedido de novembro e
não vale para a versão 0.10.0.

Na base não há `LICENSE`/`COPYING` geral, `AUTHORS` ou termo geral de licença no
README. A busca dos nomes de arquivos de licença no histórico alcançável
localizou as licenças da biblioteca vendorizada, não uma licença geral anterior.
A publicidade do código no GitHub não substitui uma licença de software.

Os 412 commits alcançáveis da base têm dois nomes de autoria (`phcastello` e
`Pedro Castello`), com o mesmo e-mail. Não foram encontrados trailers
`Co-authored-by` ou `Signed-off-by` nesse histórico. O primeiro commit é
`76aa3f2`, de 4 de junho de 2026. Isso é evidência de autoria registrada,
não prova conclusiva da cadeia de titularidade. O nome completo do criador
foi fornecido pelo proprietário no pedido.

Material copiado, contribuições externas sem registro, contratos com
empregadores e direitos sobre imagens não podem ser afastados por uma consulta
ao Git. Se existirem outros titulares, obtenha a autorização necessária antes
de licenciar seu material. A proposta não revoga licenças eventualmente
concedidas fora deste histórico nem torna retroativamente obrigatórios os
termos de versões posteriores.

## Dependências e possíveis impedimentos

| Grupo examinado | Evidência e resultado |
| --- | --- |
| npm | Quatro lockfiles, 697 entradas de pacotes, contando repetições entre hosts e ferramentas. Predominam MIT, ISC, Apache-2.0 e BSD. Há também BlueOak-1.0.0, Python-2.0 e `caniuse-lite` sob CC-BY-4.0 (dados de ferramenta de build). O pacote compartilhado local não é uma dependência externa sem licença. |
| DOMPurify | Declara `(MPL-2.0 OR Apache-2.0)` no lockfile compartilhado. A alternativa Apache-2.0 permite a combinação, preservando seus avisos. |
| Rust | `cargo metadata --locked --format-version 1` resolveu 553 pacotes, incluindo o projeto local, para a árvore de metadados de todas as plataformas. Predominam licenças permissivas. Isso não equivale à lista efetivamente vinculada em um instalador. |
| MPL-2.0 em Rust | `cssparser`, `cssparser-macros`, `dtoa-short`, `option-ext` e `selectors` declaram MPL-2.0. Verificar, nas fontes efetivamente distribuídas, elegibilidade às licenças secundárias, avisos e acesso ao código conforme a MPL, sem presumir que o rótulo do manifesto resolve todas as condições. |
| Alternativas LGPL em Rust | As versões 5.3.0 e 6.0.0 de `r-efi` oferecem `MIT OR Apache-2.0 OR LGPL-2.1-or-later`. Não é necessário selecionar LGPL quando se cumpre uma alternativa permissiva válida. |
| NuGet | Foram identificadas 17 combinações diretas de nome/versão nos projetos, incluindo testes. Metadados oficiais dos 15 pins fixos declaram MIT, Apache-2.0 ou PostgreSQL. Duas referências `Microsoft.Extensions.*` usam `8.*`; não houve restore .NET para fixar essas versões nem examinar transitivas. |
| Biblioteca vendorizada | `android-native-keyring-store` 1.0.0 é MIT OU Apache-2.0. Os dois arquivos de licença, avisos e registro `AEGIS-PATCH.md` permanecem intactos; a atribuição à Aegis não lhes é aplicada. |
| Android | O Gradle inclui `com.google.android.gms:play-services-location:21.3.0` e `com.google.firebase:firebase-messaging` (BoM `firebase-bom` 34.19.0), além de AndroidX e Material, em `apps/aegis-node/src-tauri/gen/android/app/build.gradle.kts`. Coberto pela permissão adicional da seção 5 de `ADDITIONAL_TERMS.md`; as dependências transitivas ainda não foram inventariadas. |
| Infraestrutura e APIs | PostgreSQL, Qdrant, Neo4j Community e serviços externos são componentes separados no arranjo examinado. Comunicação por rede não os relicencia. Mapas, dados, modelos e APIs conservam seus termos. Este exame não decide a natureza de toda possível combinação futura. |
| Recursos visuais | Atualizado: o titular declarou em 17/12/2026 que os desenhos e animações Ruri foram criados por ele. |

### Android: permissão adicional (atualizado em 17/12/2026)

Antes, a combinação com Google Play Services e Firebase estava em aberto. Agora
`ADDITIONAL_TERMS.md`, seção 5, concede a permissão adicional da seção 7 da AGPLv3
para combinar a Aegis com essas bibliotecas (ou versões modificadas delas) e
distribuir o resultado. Não é exigido o código-fonte dessas bibliotecas, mas o
código-fonte correspondente das partes da Aegis continua obrigatório. A permissão
não concede direitos sobre o SDK em si, que mantém seus próprios termos.

Não verificado nesta atualização: as dependências transitivas de Play Services e
Firebase e seus termos do Android SDK. Se um termo delas impedir a distribuição, a
permissão da Aegis não o supre.

### Inventário e avisos dos artefatos

As declarações de licença dos manifestos são evidência inicial, não certificação
de compatibilidade. Conferir as licenças e os arquivos de aviso das versões
efetivamente incluídas, recursos nativos, transitivas Android/NuGet e condições
das licenças de dados. Reunir os textos e créditos necessários para cada
instalador e imagem distribuída. O inventário CSV entregue com a análise
identifica o alcance de cada entrada; não é um SBOM completo de binários.

## Verificação da atribuição e das interfaces

| Disposição | Aplicação nesta proposta |
| --- | --- |
| Seção 0: Avisos Legais Apropriados | Configurações → Sobre apresenta, antes dos quatro textos expansíveis: criação original e copyright de Pedro Hasson Castello, direito de usar, modificar e redistribuir sob AGPL-3.0-only, aviso SEM GARANTIA com remissão às seções 15 a 17, e link "Código-fonte do projeto" para o repositório. |
| Seção 5(d) | Atualizado: o aviso aparece em Configurações → Sobre do host nativo (Android e Windows), `apps/aegis-node/src/App.vue`, pelo componente `packages/aegis-client/src/components/LegalNotices.vue`. A PWA não tem tela Sobre nesta versão; a exceção da seção 5(d) para interfaces sem avisos é preservada. |
| Seção 7(b) | Apenas identificação razoável da pessoa que criou o material original. Aceita tradução, adaptação, consolidação e delimitação da contribuição; não força atribuição falsa de alterações. |
| Seção 7: aviso nas fontes | Cabeçalho SPDX em arquivos de implementação próprios, com remissão a `ADDITIONAL_TERMS.md` (commit separado). Migrações, arquivos gerados, `vendor/` e `gen/` ficam sem cabeçalho. |
| Seção 7: permissão Google/Firebase | `ADDITIONAL_TERMS.md`, seção 5. |
| Seções 7 e 10: limites | Sem logotipo, link promocional, banner permanente, pagamento, restrição comercial ou necessidade de aprovação. Forks podem reorganizar os créditos e renomear o produto. Não se impede a remoção de restrições incompatíveis. |
| Seção 13 | A seção Sobre oferece acesso ao repositório do projeto. Na publicação de uma versão modificada, oferecer de forma proeminente o Código-Fonte Correspondente exato aos usuários remotos; um link genérico ao upstream não basta para um fork diferente. |

Os quatro textos legais (LICENSE, ADDITIONAL_TERMS.md, AUTHORS.md e NOTICE.md) são
importados no componente Vue e ficam incluídos no JavaScript do aplicativo, para
leitura sem rede após o carregamento. A PWA não importa o componente, então seu
build não muda. O link "Código-fonte do projeto" usa o navegador do sistema no
host nativo, pelo `openClientLink`. Não foram alterados contratos de API, identidade
de versão, atualizadores ou lógica funcional.

O restante da disponibilização de Código-Fonte Correspondente, instruções de
instalação quando exigíveis e avisos de terceiros deve acompanhar cada futura
distribuição, inclusive imagens de backend. Esta proposta não modifica o
processo de release nem declara os binários anteriores conformes.

## -only e -or-later

`AGPL-3.0-only` escolhe apenas a versão 3. `AGPL-3.0-or-later` daria a cada
destinatário a opção de usar também versões futuras publicadas pela FSF. A
escolha aqui é **-only**, conforme solicitado, explicitada nos avisos fora da
licença. O modelo “or any later version” no apêndice oficial permanece intacto;
não é a declaração de licença deste programa. Não há promessa de migrar
automaticamente para versões futuras.

## Verificações da proposta de novembro (não valem para o HEAD atual)

Estas verificações referem-se ao commit `7f3c3ec` sobre a base `8607dc0`. Não se repetem
aqui; a verificação da versão 0.10.0 está no relatório da entrega.

- Build e typecheck dos dois hosts: aprovados (`npm run build` em
  `apps/aegis-node` e `frontend/aegis-pwa`).
- Testes existentes: 145/145 no host nativo e 85/85 na PWA, sem falhas.
- Teste de navegador da identidade existente ampliado para os avisos legais:
  30 cenários aprovados em Chrome, com os dois hosts reais, IPC/API simulados,
  larguras 320/360/412/800/1100 e fontes 100%/200%. Verificou crédito acessível,
  ausência de garantia, redistribuição, texto integral dos quatro arquivos
  disponível sem rede, abertura do navegador nativo e recuperação de falha.
  A importação de Vite no teste foi ajustada para aceitar caminhos Windows.
- Conferência visual das capturas de web estreita e host Windows largo:
  crédito legível, sem sobreposição ou rolagem horizontal nos avisos.
- Comparação com a base: após retirar somente os comentários de aviso e
  normalizar os finais de linha do checkout, os corpos de 395 arquivos são
  idênticos. As outras duas fontes originais são as entradas `App.vue`, que
  passam a incluir o componente legal. O componente novo é compartilhado.
- `LICENSE` idêntico byte a byte ao download oficial; vendor inalterado;
  `git diff --check` aprovado.

O Docker não pôde ser construído porque o serviço Docker local está desligado;
o ajuste de contexto foi revisado nos arquivos. Não foram executados testes
.NET/Rust/Android para alterações que acrescentam somente comentários nessas
linguagens, nem validação física de Android ou Windows/WebView2. Nenhum
instalador foi construído, assinado ou publicado nesta tarefa.

## Pendências antes da distribuição

- Inventário de licenças e avisos dos artefatos finais (APK, Windows e imagens de backend).
- Dependências transitivas de Google Play Services e Firebase, e termos do Android SDK.
- Revisão jurídica da cláusula de atribuição (seção 7(b)) e da permissão da seção 5.
- Dependências Rust em MPL-2.0 e demais itens da tabela de dependências acima.
- Validação física em Android e Windows/WebView2 e build Docker, não executados nesta versão.

## Fontes normativas consultadas

- [AGPLv3 oficial](https://www.gnu.org/licenses/agpl-3.0.html): seções 0, 2,
  4–7, 10, 13–17. Texto obtido de
  <https://www.gnu.org/licenses/agpl-3.0.txt>, com SHA-256
  `0d96a4ff68ad6d4b6f1f30f713b18d5184912ba8dd389f86aa7710db079abcb0`.
- [FSF: avisos legais e atribuição razoável, 27/01/2026](https://www.fsf.org/blogs/community/gpl-compliant-legal-notices-author-attributions):
  orientação sobre localização flexível, limites dos créditos e risco de
  atribuição inexata.
- [Mozilla: MPL 2.0 FAQ, Q14](https://www.mozilla.org/en-US/MPL/2.0/FAQ/#q14-may-i-combine-mpl-licensed-code-and-lgpl-licensed-code-in-the-same-executable-program):
  condições de combinação com licenças secundárias.
- [POM de Play Services Location 21.3.0](https://dl.google.com/dl/android/maven2/com/google/android/gms/play-services-location/21.3.0/play-services-location-21.3.0.pom)
  e [termos do Android SDK](https://developer.android.com/studio/terms.html).
- [Google: avisos de bibliotecas abertas no Android](https://developers.google.com/android/guides/opensource).
- Metadados oficiais NuGet (`api.nuget.org/v3-flatcontainer`), lockfiles npm e
  metadados dos crates fixados em `Cargo.lock`.

Esta é uma análise técnica de preparação de licenciamento, não uma decisão
judicial sobre titularidade ou compatibilidade. A cláusula adicional e a
solução para os SDKs Android podem merecer revisão jurídica antes da publicação.
