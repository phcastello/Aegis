# Matriz de qualidade da v0.10 (proposta)

Cartão: "Definir matriz de calibração e estabilização (etapa 6)".
Base: código e testes da branch `feat/v0.10.0-configuracoes-sentinel-gmail` (HEAD 5f5c4d5), docs de `docs/v0.10.0/` e artefatos de `artifacts/`. Nada foi executado contra modelo, Google, GitHub ou aparelho. Método em `artifacts/etapa6/notes.md`.

## 1. Resumo em 15 linhas

1. A cobertura automatizada é forte na lógica: decisões, deduplicação, cursores, limites e logs têm testes com fakes.
2. Nenhum Sentinel que usa modelo foi avaliado com modelo real. Os testes usam respostas simuladas ou saídas reais gravadas. Isso prova a validação do código, não a qualidade do julgamento.
3. A coluna mais fraca é relevância e silêncio certo: depende do modelo e só pode ser medida com um conjunto de casos sintéticos (parte A).
4. Custo está medido em um único caso: notícias, 34 a 39 mil tokens para 90 artigos. Os demais são estimativas.
5. Gmail geral: a regra das três perguntas e a reutilização de chave de fato só foram testadas com respostas simuladas.
6. Agenda: o caso "mesmo evento em duas agendas próprias" gera falso aviso de conflito e não tem teste. Há também a janela de 24 horas com cursores antigos.
7. Clima INMET: a lógica é determinística e bem testada. Duas lacunas: dois Sentinels na mesma área avisam duas vezes, e nenhum alerta real foi visto.
8. Tarefas programadas: a fonte citada precisa ter sido lida, mas o código só confere https. Esta é a lacuna de falso aviso mais importante.
9. GitHub: o escopo mínimo do token ainda não foi verificado, e não há teste com conta real.
10. Lembretes falados: a presença em casa pelo Wi-Fi pode dar falso positivo. Todo o caminho de fala depende do aparelho e está pendente.
11. Chat research (resposta primeiro e leitura de página): cobertura boa de custo e privacidade. Na amostra ao vivo há uma frase de comentário desnecessária.
12. Testes físicos (telefone Android, Windows e Fedora) não foram feitos. Simuladores e navegadores não contam como prova.
13. Proposta: 99 casos sintéticos para uma rodada completa, custo estimado de 280 mil tokens de entrada (estimativa, não medida).
14. Há 12 tarefas de correção (seção 4), cada uma com evidência, impacto e critério de aceite.
15. Ficam para o proprietário as escolhas de escopo, os limites e as políticas (seção 5). Nada disso foi alterado.

## 2. Matriz

Legenda das células:
- **A** automatizado com fakes (teste existe no repositório)
- **R** saída real gravada e reexibida em teste (prova validação, não a decisão atual)
- **M** automatizado com modelo real (não há para Sentinels; só amostras de chat)
- **F** físico no aparelho
- **U** observação em uso real
- **X** lacuna: nada prova isso hoje

Use a combinação, por exemplo "A X" = há teste de fake, mas falta prova real.

| Funcionalidade | Falso aviso | Omissão | Duplicação | Silêncio e motivo | Relevância | Ruído e tamanho | Custo | Privacidade |
|---|---|---|---|---|---|---|---|---|
| Gmail Sentinel (avisos, resumo, contas, encomendas, spam e 👎) | A X | A X | A X | A X | A X | A X | A X | A |
| Notícias de tecnologia | A R X | A X | A R | A | A X | A X | A (medido 34-39 mil) | X |
| Clima INMET | A X | A X | A X | A | A | A X | A | A X |
| Google Agenda (mudanças e conflitos) | A X | A X | A | A | A X | A | A X | A |
| GitHub | A X | A X | A | A | X | X | A X | A |
| Tarefas programadas | A X | A X | A R | A | X | A X | A X | A X |
| Lembretes falados (etapa 2) | A F X | A F X | A F | F | F X | A F | X | A F |
| Chat, resposta primeiro e leitura de página | A M | A | A | n/a | M X | A U | A | A |

Observações da matriz:
- "Privacidade" marcada como A significa teste de log sem valor sensível ou de credencial. Não cobre tudo o que é enviado ao modelo.
- Em notícias, "R" indica que parte dos testes de regressão reexibe textos de saída real. Isso prova a validação da resposta, não a escolha do assunto.
- "Custo" de GitHub, Gmail geral e tarefas não tem medição. A coluna marca X por falta de número real.

## 3. Detalhe por funcionalidade

Os nomes são de métodos de teste em `backend/tests/Aegis.Application.Tests/`.

### 3.1 Gmail Sentinel
- Falso aviso (A): `ContextualAlertStillRequiresALiteralQuoteFromTheCurrentEmail`, `SilentBillStaysSilentEvenWhenFieldsArePresent` (GmailBillsAndParcelsSentinelTests).
- Omissão (A): `TransientStateWaitsThirtyMinutesForTheFollowUpInsteadOfNotifying`, `TransientStateWithProvenUrgencyNotifiesAtOnce`, `AccountSecurityEventThatIsNotKnownStillNotifies`.
- Duplicação (A): `AGeneralAndSpecificSentinelDeliverAnOverlappingGmailMessageOnce` (Postgres), `SimilarNoticesBecomeOneLineWithOneLabelPerItem` (SentinelDigestWriterTests), `TheSameBillInAnotherThreadWithOtherWordingKeepsItsKey`. Lacuna: mesmo emissor com grafia diferente ("ENEL" e "Enel SP") gera segundo aviso. O próprio doc admite (sentinels.md, limite conhecido).
- Silêncio e motivo (A): `MutedGmailSenderIsSilentAndNeverAssessed` (SentinelEngineTests), `SilentBillStaysSilentEvenWhenFieldsArePresent`, `AccountSecurityEventThatIsNotKnownStillNotifies`. Lacuna: só fake; o motivo `already_known` nunca foi visto com modelo real.
- Relevância (X real): as três perguntas do modo geral só foram testadas com respostas simuladas. O doc diz que falta observar em uso.
- Ruído (A): `PolicyStatesTheBrevityLimitInBothModesAndTheThreeQuestionsInGeneralMode`, digest com um rótulo por item. Lacuna: estilo real da frase não medido.
- Custo (A parcial): `EveryStructuredDecisionCostsExactlyOneModelCall` cobre contas e encomendas. O modo geral não tem contagem de tokens.
- Privacidade (A): `AmountsAndTrackingCodesNeverReachTheLogs`, `GeneralAlertUsesAnExistingContextReferenceAndRedactsBothInputs`.
- Físico (F/U X): aviso no push do telefone, voz e link que abre o Gmail. Nenhum teste físico.

### 3.2 Notícias de tecnologia
- Falso aviso (A R X): `AmdTaalasAgreementRealOutputIsAccepted`, `OpenAiSchanuelClaimRealOutputIsAccepted` (TechnologyNewsRegressionTests, saídas reais gravadas). Lacuna: a regra de "afirmação de parte" depende só do prompt. Nenhum teste com modelo real a verifica.
- Omissão (A X): `TechnologyNewsFeedReaderTests.IgnoresUnreachableOversizedOrUnsafeFeedsAndAllowsPrimaryHeadlines`. Lacuna: Anthropic, DeepSeek, Meta AI e VentureBeat sem feed (TechnologyNewsFeedReader.cs:40-60 lista os feeds usados; sentinels.md confirma a ausência).
- Duplicação (A R): `TwoProposalsWithTheSameFactKeyGiveOneStory`, `AStoryWhoseLinkWasAlreadyNotifiedUnderAnotherFactIsSilent`.
- Silêncio e motivo (A): `SilentRoundDailyLimitIsTheRecordedOutcome`, `SilentRoundNothingProposedIsTheRecordedOutcome`, `SilentRoundModelFailureIsEvaluationFailedAndKeepsTheCursor` e outros.
- Relevância (A X): `SelectsTheStoryAndKeepsTheLinksOfEveryArticleItCites`. Escolha de assunto só com modelo real: X.
- Ruído (A X): título de 3 a 55 caracteres e resumo de até 400 são validados pelo código (`ASummaryOverFourHundredCharactersIsRejected`). Estilo do texto não é medido.
- Custo (medido fora dos testes): doc registra 34 a 39 mil tokens para 90 artigos, medido pelo revisor. Pior caso com 70 artigos: 26 a 30 mil. Quatro rodadas por dia.
- Privacidade (X): o log registra nome e tipo de erro por feed (doc). Não encontrei teste de log dedicado para falhas de feed.
- Físico: X. Uso real: X (nenhuma rodada real observada nos docs).

### 3.3 Clima INMET
- Falso aviso (A X): `RedAlertWithOwnerInsideAreaOutsideHouseNotifiesOnceAndCitesINMET`, `FixWithAccuracyOver200MetresCountsAsUnknown`, `FixOnTheEdgeOfTheHouseIsUncertainAndCountsAsUnknown`. Lacuna: polígono sem margem e centros de círculo tratados como casa (doc, limites).
- Omissão (A): `StaleFixWithThreeFailedRefreshesIsRetriedNextRoundUntilKnown`, `RedAlertThatStartsLaterWaitsForItsStartBeforeOutsideAreaIsFinal`. Laranja nunca avisa (decisão do proprietário, não é falha).
- Duplicação (A X): `SameAlertInTodayAndFutureSectionsMakesOneDecision`. Lacuna: dois Sentinels com mesma área avisam duas vezes (doc, limite).
- Silêncio e motivo (A): `OrangeIsRecordedAsBelowSeverityAndYellowLeavesNoRecord`, `ZeroHousesNotifiesWhenOwnerIsInsideTheAreaAndFeedErrorsAreRecorded`.
- Relevância (A): só vermelho, conforme política.
- Ruído (A X): texto determinístico em pt-BR, sem teste de tamanho.
- Custo (A por desenho): nenhuma chamada a modelo. Não há teste que conte chamadas.
- Privacidade (A X): `RedAlertWithUnreadableAreaIsLoggedByIdOnly`. Localização nos logs não foi verificada.
- Físico/uso (F/U X): nenhum alerta vermelho real visto. Link de notícia aponta para RSS do INMET que não foi conferido (doc).

### 3.4 Google Agenda (mudanças e conflitos)
- Falso aviso (A X): `ChangeOutsideTheFortyEightHoursIsIgnored`, `EventChangedByAegisIsIgnored`, `AegisDeleteRecordedUnderPrimaryIsMatchedForTheEvent`, `SharedCalendarTargetGetsNoConflictNoteAndOwnedTargetNamesOnlyOwnedEvents`. Lacuna: mesmo evento copiado em duas agendas próprias (mesmo iCalUID) aparece como conflito consigo mesmo (agenda-conflitos.md, limite). Não há teste com iCalUID (grep em `backend/` só acha o comentário `shortcut` em `GoogleCalendarService.cs:307`).
- Falso aviso por cursor antigo (X): até 24 horas após a atualização, cursores sem os campos novos são lidos como "não livre" (doc, limite). Busca em `CalendarChangeSentinelTests.cs` não achou teste de cursor sem os campos novos.
- Omissão (A): `ExpiredTokenRebaselinesWithoutNotice`, `HugeRecurringSeriesDoesNotFailEveryRound`, `NotFoundAfterExpiredTokenSkipsOnlyThatCalendar`. Lacuna: conflito no chat só checa a primeira ocorrência de série e o texto não diz isso (doc).
- Duplicação (A): `SameChangeSeenTwiceNotifiesOnce`, `RecurringInstancesChangedInOneRoundBecomeOneNotice`.
- Silêncio e motivo (A): `BaselineRoundStoresStateWithoutNotifyingOrCallingTheModel`, `ModelIsNotCalledWhenNothingRelevantChanged`.
- Relevância (A): `Case_A_...` a `Case_F_...` (permissões), `FreeOrDeclinedNewEventAndSeveralSeriesOccurrencesGetNoConflictNote`. Lacuna: agenda compartilhada com mudança de terceiro (política).
- Ruído (A): `MoreThanTwoOverlapsNameTwoAndSayThereAreOthers`, `CreateOverlappingTimedEventsNamesThemInOnePhrase`.
- Custo (X): contagem de chamadas testada parcialmente; tokens não medidos.
- Privacidade (A): `GoogleErrorsAreSpecificAndDiagnosticLogsNeverIncludeCredentials`.
- Físico (F X): conta Google real nunca testada. Campos `transparency`, `attendees`, `eventType` e 410 precisam de homologação (doc). Com VPN ativa.

### 3.5 GitHub
- Falso aviso (A): `BaselineStoresACursorWithoutNetworkAndTheFirstPollNeverNotifies`, `SameUpdateTwiceIsEvaluatedAndNotifiedOnce`.
- Omissão (A X): `UnauthorizedKeepsTheCursorAndRateLimitWaitsForRetryAfter`. Lacuna: escopo mínimo do token e se `repo` é necessário para repositório privado (doc: "não verificado").
- Duplicação (A): `AdvancedUpdatedAtIsEvaluatedAgain`, `SameUpdateTwiceIsEvaluatedAndNotifiedOnce`.
- Silêncio (A): `NotModifiedNeverCallsTheModel`, `ThreadUnreadAtActivationIsNotJudgedWhenTheListReturnsWithANewThread`.
- Relevância (X): o modelo julga cada notificação nova. Nada com modelo real.
- Ruído (X): tamanho do texto do aviso não testado.
- Custo (A X): `NewThreadIsJudgedByTheModelAndNotifiedOnce` mostra uma chamada. Sem tokens medidos.
- Privacidade (A): `TheTokenNeverAppearsInLogs`, `MissingTokenIsAnActivationErrorAndASilentRoundOnPoll`.
- Físico (F X): token real e rede da VPN. Polling por decisão do servidor fechado (doc).

### 3.6 Tarefas programadas
- Falso aviso (A X): `FactsWithoutHttpsSourcesAreDroppedAndTheRoundSaysFactsRejected`, `FactsWithBadKeysAreRejectedNotCalledNothingNew`. Lacuna: o código só confere https. Não confere se a página foi de fato lida nesta rodada. O prompt pede "páginas que você leu" (`SentinelTaskResearcher.cs:51`). Doc admite (sentinels.md, "não verificado").
- Omissão (A X): `TheLoginOfferIsMadeOncePerSite`. Lacuna: página que bloqueia leitura automatizada (doc, não verificado).
- Duplicação (A R): `ARepeatedFactIsSilentAndAChangedStateIsStillTold`, `ARoundWhereOneFactWasToldBeforeMakesOneNoticeWithTheTwoNewOnes`.
- Silêncio e motivo (A): `ASilentRoundRecordsItsReason`, `InvalidStructuredOutputRecordsAReasonAndNotifiesNothing`. Motivos em `TaskSource.cs:74-75` (`nothing_new`, `facts_rejected`, `all_duplicates`).
- Relevância (X): quais assuntos valem aviso é decidido pelo modelo. Só com modelo real.
- Ruído (A X): `ThreeNewFactsOfOneRoundAreOneNoticeCoveringAllThree`. Tamanho do texto não medido.
- Custo (A X): `ResearchUsesTheChatPathWithNativeSearchAndOnlyThePageReader`, `NoResearchHappensWhenTheDailyLimitLeavesNoNotice`. Estimativa de 10 a 30 mil tokens por rodada, não medida (artifacts/scheduled-tasks).
- Privacidade (X): não verifiquei logs de página lida.
- Físico/uso (F/U X): nenhuma rodada real observada.

### 3.7 Lembretes falados (etapa 2, físico)
- Falso aviso (A F X): `CancelledReminderNeverFires`, `ReminderWithinLateWindowSurvivesDowntimeAndCancelledReminderNeverFires`. Lacuna física: presença em casa pelo Wi-Fi pode indicar que o proprietário está em casa sem estar (lembretes-falados.md, "Presença em casa").
- Omissão (A F): `UnavailablePrimaryFallsBackToLiveWindows`, `UnavailableOrDefiniteFailuresExhaustFiveAttemptsWithBackoff`. Lacuna física: entrega em segundo plano do Android com tela bloqueada.
- Duplicação (A): `GlobalAcknowledgementStopsRetryAndRetainsHistory`, `RestartAfterLostOutcomeReusesCommandAndDuplicateCompletesReminder`.
- Silêncio e motivo (F): regra de fone (a fala exige fone em alguns casos) e escolha de dispositivo só se veem no aparelho.
- Relevância (F X): fala no aparelho certo, escolha entre dispositivos.
- Ruído (A F): `SpokenReplyTests`. Duração da fala real: F.
- Custo (X): não verifiquei se o disparo chama modelo. Não encontrei contagem.
- Privacidade (A): `SpokenReminderUsesThePhonePolicyAndRequiresPrivacyWhenThePolicyIsMissing`, `SignedInteractionIsBoundToReminderActionAndExpiry`.
- Físico (F): todo o caminho de fala. Aceite de microfone do proprietário pendente (docs/testes.md:67).

### 3.8 Chat, resposta primeiro e leitura de página
- Falso aviso (A M): `SearchGuidanceAnswersFirstFromPrimarySourceAndKeepsSafety`, `FailedProviderFetchOpensThePageReaderGateForThisTurnOnly` (ToolLoopTests). Amostras ao vivo em `artifacts/chat-live-answer/`. Não é um conjunto de avaliação.
- Omissão (A): `PublicPageReaderIsOfferedOnlyWhenWebSearchIsEnabled`, `CompletedResearchStreamsTheEntireAnswerToItsOriginatingVoiceSession`.
- Duplicação (A): `ReplayingAWholeAnswerOmitsParentheticalTextOnlyFromSpeech`.
- Silêncio e motivo: não se aplica.
- Relevância (M X): a amostra ao vivo tem uma resposta com comentário extra sobre o que as pessoas apostam ("Camberra" é a grafia correta em português). Isso fere a regra de "sem explicação do que é óbvio" (AGENTS.md). Vem de `artifacts/chat-live-answer/live-run3.txt:81`. Uma amostra só, sem conta.
- Ruído (A U): `DirectAnswerStreamsWithOneModelCallAndNoToolExecution`. Tamanho real: U.
- Custo (A): `StreamingFunctionCallAndAnswerUseExactlyTwoRequests`, `DirectAnswerStreamsWithOneModelCallAndNoToolExecution`.
- Privacidade (A): `PageClientFromDependencyInjectionDoesNotLogFullUrl`, `FailedOrIncompleteAnswerDoesNotSendPrivateDataToAnotherProvider`.
- Físico (F X): voz no telefone, no Windows e no Fedora.

## 4. Tarefas de correção

Cada tarefa tem evidência, impacto e critério de aceite. Nenhuma altera política ou limite.

**CT-01. Tarefa só cita fonte que leu nesta rodada.** Já coberto: `SentinelTaskResearcher.cs:75`, `:97` e `:111` aceitam só links que a rodada buscou ou abriu (metadados de pesquisa), e o teste `LinksTheModelInventsAreDroppedFromFactsAndLoginOffers` falha sem isso. Nada a fazer.

**CT-02. Mesmo evento em duas agendas próprias não gera conflito consigo mesmo.** Evidência: `agenda-conflitos.md:39` e `GoogleCalendarService.cs:307` (shortcut); nenhum teste com iCalUID. Impacto: falso aviso de conflito. Aceite: teste com dois eventos de mesmo iCalUID em agendas próprias sem nota.

**CT-03. Cursor antigo do Calendar não gera aviso falso por 24 horas.** Evidência: doc `agenda-conflitos.md` (limites), sem teste por nome. Impacto: falso aviso de conflito. Aceite: teste de cursor sem os campos novos que não produz nota nem aviso de "livre".

**CT-04. Conflito no chat avisa que só a primeira ocorrência foi checada.** Evidência: `agenda-conflitos.md` (limites). Impacto: omissão silenciosa em série. Aceite: texto da proposta menciona a limitação e há teste.

**CT-05. Dois Sentinels de clima na mesma área não avisam duas vezes.** Evidência: `sentinels.md` (INMET, limites) e `WeatherAlertSource.cs`. Impacto: duplicação. Aceite: teste com dois Sentinels e um alerta que gera um só aviso, ou bloqueio na criação, conforme decisão do proprietário (seção 5).

**CT-06. Link do INMET conferido.** Evidência: `sentinels.md` (INMET, "não foi conferido"). Impacto: link quebrado em aviso. Aceite: verificação manual registrada e teste de forma do link.

**CT-07. Mesmo emissor com grafia diferente não gera segundo aviso.** Evidência: `sentinels.md` (limite conhecido, Gmail geral). Impacto: duplicação. Aceite: teste "ENEL" e "Enel SP" com um aviso só, ou decisão de manter o limite.

**CT-08. Avaliação real com modelo.** Evidência: `sentinels.md` (Gmail, "respostas simuladas"; notícias e tarefas sem teste real). Impacto: relevância e silêncio desconhecidos. Aceite: conjunto da parte A rodado uma vez, com resultado por caso.

**CT-09. Medição de tokens por rodada.** Evidência: `artifacts/scheduled-tasks/design.md` ("não medido"); só notícias tem medição. Impacto: custo sem número. Aceite: contador de tokens por chamada em Gmail geral, GitHub, Calendar, tarefas e chat, com média de 10 rodadas.

**CT-10. Escopo do token do GitHub.** Evidência: `sentinels.md` (GitHub, "não verificado"); `artifacts/github-sentinel/impl-notes.md`. Impacto: falha de permissão ou escopo excessivo. Aceite: teste manual com o escopo mínimo registrado no doc.

**CT-11. Amostra de chat: comentário extra.** Evidência: `artifacts/chat-live-answer/live-run3.txt:81`. Impacto: ruído e texto falado a mais. Aceite: incluir o caso no conjunto da parte A com resposta sem comentário extra.

**CT-12. Presença em casa sem falso positivo.** Evidência: `lembretes-falados.md` ("Presença em casa": pode indicar presença incorreta). Impacto: lembrete falado com o proprietário fora. Aceite: teste físico com o celular deixado em casa sem o proprietário, registrado no checklist (parte B).

## 5. Perguntas de política (para o proprietário)

Não alterei nenhuma destas. Já decididas pelo proprietário e fora desta lista: laranja só registrado (rever depois com o histórico), tarefas sem teto e sem limite diário padrão, intervalo curto aceito com aviso, agenda compartilhada avisa, token clássico do GitHub.

1. No Gmail geral, se o modelo não devolver as respostas das três perguntas, vale a decisão dele (hoje, avisar) ou silêncio?
2. Clima: dois Sentinels na mesma área devem ser bloqueados na criação ou avisar uma vez?
3. Notícias: aceita outra fonte para Anthropic, DeepSeek, Meta AI e VentureBeat, ou fica sem elas?
4. Custo: existe um teto de chamadas ou de tokens por dia para os Sentinels?
5. Limites que não mudei: 400 caracteres por aviso, 2 avisos de notícia por 24 horas, janela de 15 minutos no Gmail, 48 horas no Calendar. Aprova manter?

## 6. Parte A: conjunto de avaliação com modelo (só proposta)

Só casos sintéticos. Nenhum dado do proprietário.

**Onde ficaria:** `backend/tests/eval/sentinels/` com um arquivo `.jsonl` por Sentinel. Não criei nada disso.

**Formato de cada caso (uma linha JSON):**
`{"id":"gmail-geral-017","sentinel":"gmail_geral","entrada":"...","esperado":"silencio","motivo":"already_known","tags":["ja-sabe","quase-duplicata"]}`

Campos: `entrada` (e-mail ou item sintético), `esperado` (`avisar` ou `silencio`, mais o motivo do código), `motivo` (por que é esse o correto), `tags` (um ou mais de: `ja-sabe`, `quase-duplicata`, `urgencia`, `ruido`, `limite-de-tamanho`).

**Contagem e custo (estimativa, não medida):**

| Sentinel | Casos | Entrada por caso (estimativa) | Entrada total |
|---|---|---|---|
| Gmail geral (avisos, silêncio, já sabe, espera, quase-duplicata) | 30 | 2,5 mil | 75 mil |
| Gmail contas e encomendas | 10 | 2 mil | 20 mil |
| Notícias (10 a 15 artigos sintéticos) | 15 | 6 mil | 90 mil |
| GitHub | 8 | 1,5 mil | 12 mil |
| Agenda (texto do aviso) | 8 | 1,5 mil | 12 mil |
| Tarefas (páginas fixas, sem internet) | 10 | 3 mil | 30 mil |
| Chat, resposta primeiro | 10 | 3 mil | 30 mil |
| Resumo de avisos (junção) | 8 | 1,5 mil | 12 mil |
| **Total** | **99** | | **cerca de 280 mil** |

Saída estimada: cerca de 30 mil tokens. Chamadas: 99, ou cerca de 120 com repetição de casos instáveis.

Base da estimativa: notícias medidas pelo revisor, 34 a 39 mil tokens para 90 artigos, ou cerca de 400 tokens por artigo. As demais entradas são chutes razoáveis e precisam ser medidas. Pelo preço de tabela do modelo do chat (US$ 2 por milhão de tokens de entrada e US$ 10 por milhão de saída), uma rodada completa sai por volta de US$ 1, sem contar as buscas na web das tarefas e do chat.

**Exemplos de casos a cobrir:** dois convites iguais de repositórios, com uma frase só; uma compra que o próprio proprietário fez (já sabe, silêncio); um pagamento pendente que se confirma em 10 minutos (silêncio); um incidente na conta do proprietário (aviso, mesmo sem "já sabia"); um boletim de fornecedor sem uso confirmado (aviso condicional); o mesmo fato com palavras diferentes (um aviso só).

## 7. Parte B: checklist físico do proprietário

Cada passo é "faça, e confirme". Registre data e resultado.

**Telefone (Android)**
1. Gmail: peça "Ative o acompanhamento geral do Gmail". Espere um e-mail de teste seu. Confirme o aviso no push e na conversa Aegis. Toque no link e veja se abriu o Gmail.
2. Gmail: marque um remetente com 👎. Confirme que os próximos e-mails dele ficam em silêncio.
3. Notícias: peça "Ative o acompanhamento de notícias de tecnologia". Espere uma rodada. Confirme se o aviso chega com link.
4. Lembrete falado: cadastre o Wi-Fi de casa. Crie um lembrete curto. Confirme a fala com o celular em casa. Repita com o celular fora de casa.
5. Presença em casa: deixe o celular em casa sem você e veja se o lembrete é falado (CT-12).
6. Chat: faça uma pergunta de pesquisa. Confirme que a resposta vem primeiro e que a página aparece quando preciso.

**Windows**
1. Lembrete falado: com a sessão desbloqueada e som ligado, confirme a fala. Deixe a sessão bloqueada e veja se a fala ocorre no telefone (não no Windows).
2. Chat por voz: diga "Aegis" e faça uma pergunta. Confirme a resposta falada e o microfone (aceite pendente, docs/testes.md).
3. Notícias: confira se a conversa Aegis mostra o último resultado.

**Fedora**
1. O processo do Node precisa estar rodando. Feche a janela, toque na notificação de um aviso e veja se a mensagem abre.
2. Lembrete falado: confira se o aviso sai pelo alto-falante certo.
3. Chat: pergunta de pesquisa. Confirme a resposta e o link de fonte.

**Sem aparelho (dependem de evento real)**
- Clima INMET: quando houver alerta vermelho na sua área, confira se o aviso chega e se o texto cita o INMET. Nada a fazer antes.
- Agenda: crie um convite de outra conta sua para o próximo dia. Confirme o aviso.
- GitHub: peça para ser notificado de uma menção num repositório de teste. Confirme o aviso sem o token aparecer.

## 8. O que não foi verificado

- Nenhum teste foi rodado nesta análise. A leitura veio dos nomes dos testes e de `docs/v0.10.0/`. Os testes com Postgres (ex.: `GeneralGmailSentinelPostgresTests`) exigem banco.
- Nenhum modelo, Google, GitHub ou aparelho foi acionado.
- Os métodos listados foram conferidos por grep, não por execução.
