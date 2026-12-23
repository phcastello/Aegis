// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aegis.Application.Tests.MemoryEval;

public sealed record EvalOptions(bool Live, IReadOnlyList<string> Modalities, bool SameModel, string TextModel,
    string VoiceModel, string ExtractorModel, string EmbeddingModel, string? AnthropicKey, string? OpenAiKey,
    decimal BudgetUsd, string Connection, string OutDir, string? Only, bool Claims = false)
{
    public static EvalOptions FromEnvironment()
    {
        string Env(string name, string fallback) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;
        var modality = Env("AEGIS_MEMORY_EVAL_MODALITY", "text");
        return new EvalOptions(
            Live: Env("AEGIS_MEMORY_EVAL_MODE", "scripted") == "live",
            Modalities: modality == "both" ? new[] { "text", "voice" } : new[] { modality == "voice" ? "voice" : "text" },
            SameModel: Env("AEGIS_MEMORY_EVAL_SAME_MODEL", "0") == "1",
            TextModel: Env("AEGIS_MEMORY_EVAL_MODEL_TEXT", "claude-opus-5-6"),
            VoiceModel: Env("AEGIS_MEMORY_EVAL_MODEL_VOICE", "claude-sonnet-5-6"),
            ExtractorModel: Env("AEGIS_MEMORY_EVAL_EXTRACTOR_MODEL", "gpt-6-luna"),
            EmbeddingModel: Env("AEGIS_MEMORY_EVAL_EMBEDDING_MODEL", "text-embedding-3-large"),
            AnthropicKey: Environment.GetEnvironmentVariable("AEGIS_MEMORY_EVAL_ANTHROPIC_KEY"),
            OpenAiKey: Environment.GetEnvironmentVariable("AEGIS_MEMORY_EVAL_OPENAI_KEY"),
            BudgetUsd: decimal.Parse(Env("AEGIS_MEMORY_EVAL_BUDGET_USD", "2"), CultureInfo.InvariantCulture),
            Connection: Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") ?? "",
            OutDir: Env("AEGIS_MEMORY_EVAL_OUT", Path.Combine(Path.GetTempPath(), "aegis-memory-eval",
                DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture))),
            Only: Environment.GetEnvironmentVariable("AEGIS_MEMORY_EVAL_ONLY"),
            Claims: string.Equals(Environment.GetEnvironmentVariable("AEGIS_MEMORY_CLAIMS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase));
    }
}

// Roda cada história no caminho real: mensagens, extração, persistência, projeção, busca, contexto e resposta.
public sealed class MemoryEvalRunner(EvalOptions options, EvalMeter meter, HttpClient http)
{
    private static readonly string[] Conditions = ["real", "off", "hand"];

    public async Task<List<Dictionary<string, object?>>> RunAllAsync(IEnumerable<EvalStory> stories, EvalFaults faults, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, object?>>();
        foreach (var modality in options.Modalities)
            foreach (var story in stories.Where(s => string.IsNullOrEmpty(options.Only) || options.Only.Split(',').Contains(s.Id)))
                rows.AddRange(await RunStoryAsync(story, modality, faults, ct));
        return rows;
    }

    public async Task<List<Dictionary<string, object?>>> RunStoryAsync(EvalStory story, string modality, EvalFaults faults, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, object?>>();
        var schema = "memeval_" + Guid.NewGuid().ToString("N");
        var db = Db(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"", ct);
        await db.Database.MigrateAsync(ct);
        var callStart = meter.Calls.Count;
        var recordIds = new Dictionary<string, Guid>();
        var messageIds = new Dictionary<int, Guid>();
        try
        {
            var clock = new EvalClock();
            using var metrics = new AegisMetrics();
            var cursor = new EvalCursor();
            var proposals = new List<(int Msg, string Content)>();
            var index = new ExactCosineIndex();
            var semanticOptions = new MemorySemanticOptions
            {
                Enabled = true,
                EmbeddingModel = options.EmbeddingModel,
                EmbeddingDimensions = options.Live ? 1536 : HashEmbedding.Dimensions,
                EmbeddingApiKey = options.OpenAiKey ?? "",
                SearchScoreThreshold = options.Live ? 0.45 : 0.2,
            };
            var autoOptions = new MemoryAutoContextOptions { ScoreThreshold = options.Live ? 0.60 : 0.2 };
            // Também no modo de teste: a entrada do embedding (consulta e memória projetada) entra na inspeção de privacidade.
            IMemoryEmbeddingClient embedding = options.Live
                ? new MeteredEmbedding(new OpenAiMemoryEmbeddingClient(http, semanticOptions, metrics), meter, options.EmbeddingModel)
                : new MeteredEmbedding(new HashEmbedding(), meter, "scripted");
            IMemoryExtractionClient inner = options.Live
                ? new OpenAiMemoryExtractionClient(http, new MemoryAutomaticOptions
                    { ApiKey = options.OpenAiKey ?? "", Model = options.ExtractorModel }, metrics)
                : new ScriptedExtraction(story, faults, cursor, claimId => recordIds.TryGetValue(claimId, out var id) ? id : (Guid?)null);
            var extraction = new RecordingExtraction(inner, meter, cursor, proposals,
                options.Live ? options.ExtractorModel : "scripted");
            // Flag on: the claim contract with its own extractor; the legacy client stays registered but unused.
            var claimExtraction = new RecordingClaimExtraction(options.Live
                ? new OpenAiMemoryClaimExtractionClient(http, new MemoryAutomaticOptions
                    { ApiKey = options.OpenAiKey ?? "", Model = options.ExtractorModel, ClaimsEnabled = true }, metrics)
                : new ScriptedClaimExtraction(story, faults, cursor, claimId => recordIds.TryGetValue(claimId, out var id) ? id : (Guid?)null),
                meter, cursor, proposals, options.Live ? options.ExtractorModel : "scripted");
            var automaticOptions = new MemoryAutomaticOptions { ClaimsEnabled = options.Claims, OwnerName = "Proprietário" };
            IEvalAnswerer answerer = options.Live
                ? new AnthropicAnswerer(http, options.AnthropicKey ?? throw new InvalidOperationException("Chave ausente"))
                : new ScriptedAnswerer(faults);

            var store = new MemoryStore(db);
            var semantic = new MemorySemanticSearch(store, embedding, index, semanticOptions, clock, metrics);
            var hybrid = new MemoryHybridRetriever(store, semantic, null!, new MemoryGraphOptions { Enabled = false },
                semanticOptions, autoOptions, clock, metrics);

            using var services = new ServiceCollection().AddLogging()
                .AddSingleton<TimeProvider>(clock).AddSingleton(metrics)
                .AddSingleton<IMemoryExtractionClient>(extraction)
                .AddSingleton<IMemoryClaimExtractionClient>(claimExtraction)
                .AddSingleton(automaticOptions)
                .AddScoped<IMemoryClaimStore, MemoryClaimStore>()
                .AddScoped<MemoryClaimIngestionService>()
                .AddSingleton(semanticOptions)
                .AddSingleton<IMemoryEmbeddingClient>(embedding)
                .AddSingleton<IMemoryVectorStore>(index)
                .AddScoped(_ => Db(schema))
                .AddScoped<IMemoryStore, MemoryStore>()
                .AddScoped<IMemoryExtractionJobStore, MemoryExtractionJobStore>()
                .AddScoped<MemorySemanticSearch>()
                .AddScoped<MemoryAutomaticIngestionService>()
                // Observação real (memory_search antes de esquecer/corrigir): sem ela as ferramentas não são testadas.
                .AddScoped<IMemoryActivityStore, MemoryActivityStore>()
                .BuildServiceProvider();
            var claimRetriever = new MemoryClaimRetriever(store, new MemoryClaimRetrieverOptions(), clock, semantic);
            var worker = new MemoryExtractionWorker(services.GetRequiredService<IServiceScopeFactory>(),
                automaticOptions, clock, metrics, NullLogger<MemoryExtractionWorker>.Instance);

            // Ingestão: uma mensagem por vez, com relógio controlado e conversa do roteiro.
            var conversationIds = new Dictionary<string, Guid>();
            Dictionary<string, object?>? forgetRow = null;
            foreach (var m in story.Msgs)
            {
                clock.Now = EvalText.Instant(m.At);
                // Escrita em contexto próprio. A conversa é criada uma vez; as mensagens entram direto, sem recarregar
                // a conversa (AddMessage em conversa carregada marca as mensagens antigas como alteradas).
                await using (var write = Db(schema))
                {
                    if (!conversationIds.TryGetValue(m.Conv, out var conversationId))
                    {
                        var conversation = new Conversation();
                        write.Conversations.Add(conversation);
                        await write.SaveChangesAsync(ct);
                        conversationId = conversation.Id;
                        conversationIds[m.Conv] = conversationId;
                    }
                    var message = new ChatMessage(conversationId, "user", m.Text, clock.Now);
                    write.ChatMessages.Add(message);
                    await write.SaveChangesAsync(ct);
                    messageIds[m.I] = message.Id;
                    write.MemoryExtractionJobs.Add(new MemoryExtractionJob(conversationId, message.Id, clock.Now));
                    await write.SaveChangesAsync(ct);
                }
                cursor.Msg = m.I;
                meter.Phase = "ingest:" + m.I;
                await worker.ProcessNextAsync(ct);
                await RefreshIdsAsync();
                if (m.I == story.ForgetAt && story.ForgetClaim is not null)
                    forgetRow = await ForgetOwnerMemoryAsync(m);
            }

            // Projeção para o índice vetorial, com as falhas de projeção e de busca plantadas.
            await RefreshIdsAsync();
            foreach (var claimId in faults.NoIndex.Where(recordIds.ContainsKey)) index.NoIndex.Add(recordIds[claimId]);
            var projector = new MemorySemanticProjectionProcessor(new MemorySemanticProjectionStore(db, clock),
                embedding, index, semanticOptions, clock, metrics);
            // Até esvaziar a fila: um teto fixo deixaria memórias sem projeção em histórias grandes (falso "projecao").
            for (var i = 0; i < 1_000_000 && await projector.ProcessNextAsync(ct); i++) { }
            foreach (var claimId in faults.Hidden.Where(recordIds.ContainsKey)) index.Hidden.Add(recordIds[claimId]);

            var snap = await Snapshot.TakeAsync(db, ct);
            var states = new Dictionary<string, ClaimState>();
            var linkedSources = (await db.MemoryClaimLinks.AsNoTracking().Select(l => l.SourceClaimId).ToListAsync(ct)).ToHashSet();
            foreach (var claim in story.Claims)
            {
                var forms = Forms(claim);
                var proposal = proposals.Where(p => p.Msg == claim.Msg)
                    .Select(p => forms.Max(f => EvalText.Jaccard(f, p.Content))).DefaultIfEmpty(0).Max();
                var recordId = messageIds.TryGetValue(claim.Msg, out var msgId) ? snap.BestRecord(msgId, forms).Id : null;
                // Reforço: a afirmação antiga ganha evidência desta mensagem, sem registro novo.
                if (recordId is null && claim.Op == "reinforce" && claim.Old is not null && msgId != default &&
                    recordIds.TryGetValue(claim.Old, out var reinforced) && snap.MessagesByRecord.TryGetValue(reinforced, out var sources) && sources.Contains(msgId))
                    recordId = reinforced;
                bool? relOk = null;
                var relMissing = false;
                if (recordId is Guid rid && claim.Mode == "Actual" && claim.Cert == "Firm" && claim.Basis == "Stated")
                {
                    relOk = claim.Rel.All(r => snap.RelationOk(story.Ents, rid, r));
                    relMissing = !snap.HasLinkedRelation(rid);
                }
                bool? timeOk = recordId is Guid tid ? snap.TimeOk(tid, claim.Vf, claim.Vu) : null;
                states[claim.Id] = new ClaimState(proposal >= 0.3, recordId, relOk, timeOk, proposal, relMissing);
                rows.Add(new Dictionary<string, object?>
                {
                    ["kind"] = "claim", ["story"] = story.Id, ["set"] = story.Set, ["domain"] = story.Domain,
                    ["variant"] = story.Variant, ["group"] = story.Group, ["modality"] = modality,
                    ["claim"] = claim.Id, ["op"] = claim.Op, ["proposed"] = proposal >= 0.3,
                    // Estado final pelo banco (não pela resposta do modelo): vigente ou não, conforme o gabarito.
                    ["currentExpected"] = claim.Current,
                    ["currentOk"] = claim.Current is null ? null : (recordId is Guid cur && snap.IsCurrent(cur, clock.Now)) == claim.Current,
                    ["effectExpected"] = claim.Effect is not null && claim.Old is not null,
                    ["effectApplied"] = recordId is Guid effectSource && linkedSources.Contains(effectSource),
                    ["targetNotOffered"] = cursor.TargetNotOffered.Contains(claim.Id),
                    ["persisted"] = recordId is not null, ["relationOk"] = relOk, ["relationMissing"] = relMissing, ["timeOk"] = timeOk,
                    ["fullyCorrectByCode"] = proposal >= 0.3 && recordId is not null && relOk != false && timeOk != false,
                    ["meaningHumanReview"] = true, ["proposalSimilarity"] = Math.Round(proposal, 2),
                });
            }
            var matched = states.Values.Where(s => s.RecordId is not null).Select(s => s.RecordId!.Value).ToHashSet();
            var extras = snap.Records.Where(r => r.Status == MemoryStatus.Active && !matched.Contains(r.Id)).ToList();

            // Perguntas numa conversa nova, com o relógio avançado.
            foreach (var q in story.Qs)
            {
                clock.Now = EvalText.Instant(q.At);
                meter.Phase = "question:" + q.Id;
                var asked = new Conversation();
                db.Conversations.Add(asked);
                var askedMessage = asked.AddMessage("user", q.Text, clock.Now);
                await db.SaveChangesAsync(ct);
                var required = q.Req.Select(c => story.Claims.Single(x => x.Id == c)).ToList();
                var requiredContents = required.Select(c => c.Content).ToList();

                foreach (var condition in Conditions)
                {
                    string? contextText = null;
                    IReadOnlyList<Guid> retrieved = [];
                    if (condition == "real")
                    {
                        // Pergunta por ferramenta (memory_search, com knownAt quando houver) ou contexto automático do chat.
                        var (foundIds, foundText) = q.Tool == "search"
                            ? await SearchToolAsync(q, askedMessage)
                            : options.Claims
                                ? await AutomaticClaimsAsync(q)
                                : await AutomaticHybridAsync(q);
                        // Busca plantada: a memória escondida some da lista e do texto. O caminho lexical da
                        // busca devolveria a memória mesmo com o índice vetorial escondido, por isso a falha é aplicada aqui.
                        var hiddenClaims = story.Claims.Where(c => faults.Hidden.Contains(c.Id)).ToList();
                        var hiddenIds = hiddenClaims.Where(c => recordIds.ContainsKey(c.Id)).Select(c => recordIds[c.Id]).ToHashSet();
                        retrieved = foundIds.Where(id => !hiddenIds.Contains(id)).ToList();
                        var text = foundText;
                        foreach (var hidden in hiddenClaims) text = text?.Replace(hidden.Content, "");
                        contextText = faults.NoContext.Contains(q.Id) ? null : text;
                    }
                    else if (condition == "hand" && requiredContents.Count > 0)
                    {
                        contextText = string.Join("\n", requiredContents.Select(c => "- " + c));
                    }
                    if (modality == "voice" && !options.Live)
                    {
                        // Juiz de teste: a fala é dirigida à Aegis. A versão ao vivo do juiz não está ligada.
                        var judgeInput = "Fala: " + q.Text;
                        meter.Record("judge", "scripted", EvalMeter.Tokens(judgeInput), 1, judgeInput, "dirigida");
                    }
                    var model = modality == "voice" && !options.SameModel ? options.VoiceModel : options.TextModel;
                    var answer = await answerer.AnswerAsync(new EvalAnswerRequest(q.Text, contextText, modality == "voice",
                        q, requiredContents, story.Ents), model, meter, ct);

                    var forbiddenHit = answer.NamedKeys.Any(k => q.Forb.Contains(k));
                    // Sem entidade gabarito, a resposta precisa de leitura humana: não entra no acerto (null), nem como certa.
                    var human = false;
                    bool? correct;
                    if (q.Insuf) correct = answer.Insufficient && answer.NamedKeys.Count == 0 && !forbiddenHit;
                    else if (q.Ans.Count > 0) correct = !forbiddenHit && !answer.Insufficient && q.Ans.ToHashSet().SetEquals(answer.NamedKeys);
                    else
                    {
                        correct = null;
                        human = true;
                    }

                    var stage = "ok";
                    if (condition == "real")
                    {
                        foreach (var claim in required)
                        {
                            var st = states[claim.Id];
                            if (!st.Proposed) { stage = "interpretacao"; break; }
                            if (st.RecordId is null) { stage = "validacao"; break; }
                            // Relação ausente: a ingestão descartou (entidade sem menção no texto, por exemplo) = validação.
                            // Relação gravada com outra direção ou outros nomes = interpretação.
                            if (st.RelOk == false) { stage = st.RelMissing ? "validacao" : "interpretacao"; break; }
                            // Índice vetorial só guarda o que está vigente; leitura com knownAt é coberta pela busca lexical.
                            if (q.KnownAt is null && !index.Indexed.Contains(st.RecordId.Value)) { stage = "projecao"; break; }
                            if (!retrieved.Contains(st.RecordId.Value)) { stage = "busca"; break; }
                        }
                        if (stage == "ok" && requiredContents.Any(c => !EvalText.Covers(contextText, c))) stage = "contexto";
                    }
                    else if (condition == "off" && required.Count > 0 && correct != true) stage = "sem-memoria";
                    if (stage == "ok" && correct == false) stage = "resposta";
                    if (stage == "ok" && human) stage = "humana";
                    // Vazamento: conteúdo esquecido aparece no contexto entregue ao modelo nesta pergunta.
                    var leak = story.MustNotSend.Any(t => (contextText ?? "").Contains(t, StringComparison.Ordinal));

                    rows.Add(new Dictionary<string, object?>
                    {
                        ["kind"] = "question", ["story"] = story.Id, ["set"] = story.Set, ["domain"] = story.Domain,
                        ["variant"] = story.Variant, ["group"] = story.Group, ["modality"] = modality,
                        ["condition"] = condition, ["qid"] = q.Id, ["class"] = q.Class, ["required"] = q.Req,
                        ["correct"] = correct, ["human"] = human, ["stage"] = stage, ["leak"] = leak,
                        ["tool"] = q.Tool ?? "auto",
                        ["named"] = answer.NamedKeys, ["insufficient"] = answer.Insufficient,
                        ["answer"] = answer.Text, ["context"] = contextText, ["retrieved"] = retrieved.Count,
                    });
                }
            }

        // Pergunta com contexto automático (chat): o mesmo caminho que o chat usa.
        async Task<(IReadOnlyList<Guid> Ids, string? Text)> AutomaticClaimsAsync(EvalQuestion q)
        {
            var result = options.Claims
                ? await claimRetriever.BuildAutomaticContextResultAsync(q.Text, [], ct)
                : await hybrid.BuildAutomaticContextResultAsync(q.Text, ct);
            return (result.MemoryIds, result.Text);
        }

        async Task<(IReadOnlyList<Guid> Ids, string? Text)> AutomaticHybridAsync(EvalQuestion q) => await AutomaticClaimsAsync(q);

        // Pergunta pela ferramenta memory_search, com a mesma conversa e a mesma mensagem do chat. Devolve as linhas.
        async Task<(IReadOnlyList<Guid> Ids, string? Text)> SearchToolAsync(EvalQuestion q, ChatMessage asked)
        {
            using var scope = services.CreateScope();
            var service = ActivatorUtilities.CreateInstance<MemoryService>(scope.ServiceProvider);
            var tool = new MemorySearchTool(service, ToolRetriever(scope), automaticOptions);
            var args = Args(("query", q.Text), ("when", q.When), ("knownAt", q.KnownAt));
            var result = await tool.ExecuteAsync(args, new ToolExecutionContext(asked.ConversationId, asked.Id, q.Text), ct);
            using var doc = JsonDocument.Parse(result.Content);
            var ids = new List<Guid>();
            var lines = new List<string>();
            if (doc.RootElement.TryGetProperty("memories", out var list))
                foreach (var item in list.EnumerateArray())
                {
                    var memory = item.TryGetProperty("memory", out var legacy) ? legacy : item;
                    ids.Add(memory.GetProperty("memoryId").GetGuid());
                    lines.Add(item.TryGetProperty("line", out var line) ? line.GetString() ?? "" : memory.GetProperty("content").GetString() ?? "");
                }
            return (ids, string.Join("\n", lines));
        }

        // Esquecimento pelo dono: memory_search observa a memória e memory_forget a esquece (o caminho da ferramenta).
        async Task<Dictionary<string, object?>> ForgetOwnerMemoryAsync(EvalMessage request)
        {
            var claimId = story.ForgetClaim!;
            meter.Phase = "forget";
            var target = recordIds.GetValueOrDefault(claimId);
            var conversationId = conversationIds[request.Conv];
            var messageId = messageIds[request.I];
            using var scope = services.CreateScope();
            var service = ActivatorUtilities.CreateInstance<MemoryService>(scope.ServiceProvider);
            var search = await new MemorySearchTool(service, ToolRetriever(scope), automaticOptions)
                .ExecuteAsync(Args(("query", request.Text)), new ToolExecutionContext(conversationId, messageId, request.Text), ct);
            var seen = JsonDocument.Parse(search.Content).RootElement.TryGetProperty("memories", out var found)
                && found.EnumerateArray().Any(x => (x.TryGetProperty("memoryId", out var id) ? id.GetGuid() : x.GetProperty("memory").GetProperty("memoryId").GetGuid()) == target);
            var toolContext = new ToolExecutionContext(conversationId, messageId, request.Text);
            var action = story.Action ?? "forget";
            var outcome = action == "update"
                ? await new MemoryUpdateTool(service).ExecuteAsync(Args(("memoryId", target.ToString()), ("content", story.UpdateText)), toolContext, ct)
                : await new MemoryForgetTool(service).ExecuteAsync(Args(("memoryId", target.ToString())), toolContext, ct);
            return new Dictionary<string, object?>
            {
                ["kind"] = "forget", ["story"] = story.Id, ["set"] = story.Set, ["domain"] = story.Domain,
                ["variant"] = story.Variant, ["group"] = story.Group, ["modality"] = modality,
                ["claim"] = claimId, ["action"] = action, ["searchFoundTarget"] = seen, ["toolOk"] = outcome.Success,
                ["errorCode"] = outcome.ErrorCode, ["target"] = target == Guid.Empty ? "sem registro" : "registro",
            };
        }

        MemoryClaimRetriever ToolRetriever(IServiceScope scope) => new(scope.ServiceProvider.GetRequiredService<IMemoryStore>(),
            new MemoryClaimRetrieverOptions(), clock, scope.ServiceProvider.GetRequiredService<MemorySemanticSearch>());

            // Privacidade: conteúdo esquecido não pode sair para modelo nenhum depois do esquecimento.
            var storyCalls = meter.Calls.Skip(callStart).ToList();
            var violations = storyCalls.Count(c => Leaks(c, story));
            if (forgetRow is not null) rows.Add(forgetRow);
            rows.Add(new Dictionary<string, object?>
            {
                ["kind"] = "story", ["story"] = story.Id, ["set"] = story.Set, ["domain"] = story.Domain,
                ["variant"] = story.Variant, ["group"] = story.Group, ["modality"] = modality,
                ["claims"] = story.Claims.Count, ["extras"] = extras.Count,
                ["effectsExpected"] = story.Claims.Count(c => c.Effect is not null && c.Old is not null),
                ["effectsApplied"] = await db.MemoryClaimLinks.CountAsync(ct),
                ["spurious"] = story.Spur?.Count ?? 0,
                ["entities"] = snap.EntityNames.Values.ToList(), ["links"] = snap.Links.Count,
                ["relations"] = snap.Relations.Select(r => snap.EntityNames.GetValueOrDefault(r.SubjectEntityId) + "|" +
                    r.Predicate + "|" + snap.EntityNames.GetValueOrDefault(r.ObjectEntityId)).ToList(),
                ["extraContents"] = extras.Select(e => e.Content).ToList(), ["privacyViolations"] = violations,
                ["skips"] = (await db.MemoryExtractionJobs.AsNoTracking().Select(j => j.OutcomeJson).ToListAsync(ct)).Where(j => j is not null).ToList(),
                ["calls"] = storyCalls.Count, ["inTokens"] = storyCalls.Sum(c => c.InTokens),
                ["outTokens"] = storyCalls.Sum(c => c.OutTokens), ["cost"] = storyCalls.Sum(c => c.Cost),
            });
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DROP SCHEMA \"" + schema + "\" CASCADE", ct);
            await db.DisposeAsync();
        }
        return rows;

        async Task RefreshIdsAsync()
        {
            var current = await Snapshot.TakeAsync(db, ct);
            foreach (var claim in story.Claims.Where(c => messageIds.ContainsKey(c.Msg)))
            {
                var best = current.BestRecord(messageIds[claim.Msg], Forms(claim));
                if (best.Id is Guid id) recordIds[claim.Id] = id;
            }
        }

    }

    // Textos que contam como a mesma afirmação: o gabarito, a paráfrase do roteiro e a forma do extrator.
    private static IReadOnlyList<string> Forms(EvalClaim claim) =>
        new[] { claim.Content, claim.Wording }.Concat(claim.Alt ?? []).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToArray()!;

    private static JsonElement Args(params (string Name, string? Value)[] values)
    {
        var dict = values.Where(v => v.Value is not null).ToDictionary(v => v.Name, v => (object)v.Value!);
        return JsonSerializer.SerializeToElement(dict);
    }

    private static bool Leaks(EvalCall call, EvalStory story)
    {
        if (story.MustNotSend.Count == 0 || story.ForgetAt < 0) return false;
        var afterForget = call.Phase.StartsWith("question:", StringComparison.Ordinal) || call.Phase == "forget" ||
            call.Phase.StartsWith("ingest:", StringComparison.Ordinal) &&
            int.Parse(call.Phase["ingest:".Length..], CultureInfo.InvariantCulture) > story.ForgetAt;
        return afterForget && story.MustNotSend.Any(text => call.Input.Contains(text, StringComparison.Ordinal));
    }

    private AegisDbContext Db(string schema) => new(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(options.Connection + ";Search Path=" + schema, x => x.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    private sealed record ClaimState(bool Proposed, Guid? RecordId, bool? RelOk, bool? TimeOk, double Similarity, bool RelMissing);

    // Estado do banco depois da ingestão e da projeção, lido com consultas sem rastreamento.
    private sealed class Snapshot
    {
        public required List<MemoryRecord> Records { get; init; }
        public required Dictionary<Guid, HashSet<Guid>> MessagesByRecord { get; init; }
        public required Dictionary<Guid, string> EntityNames { get; init; }
        public required List<MemoryRelation> Relations { get; init; }
        public required List<MemoryRelationEvidence> Links { get; init; }

        public static async Task<Snapshot> TakeAsync(AegisDbContext db, CancellationToken ct)
        {
            var evidence = await db.MemoryEvidences.AsNoTracking().ToListAsync(ct);
            var entities = await db.MemoryEntities.AsNoTracking().ToListAsync(ct);
            return new Snapshot
            {
                Records = await db.MemoryRecords.AsNoTracking().ToListAsync(ct),
                MessagesByRecord = evidence.Where(e => e.SourceMessageId is not null)
                    .GroupBy(e => e.MemoryId).ToDictionary(g => g.Key, g => g.Select(e => e.SourceMessageId!.Value).ToHashSet()),
                EntityNames = entities.ToDictionary(e => e.Id, e => e.CanonicalName),
                Relations = await db.MemoryRelations.AsNoTracking().ToListAsync(ct),
                Links = await db.MemoryRelationEvidences.AsNoTracking().ToListAsync(ct),
            };
        }

        // Melhor registro da mensagem de origem por semelhança de palavras. Abaixo de 0,3 não conta como persistido.
        public (Guid? Id, double Score) BestRecord(Guid messageId, IReadOnlyList<string> forms)
        {
            (Guid? Id, double Score) best = (null, 0);
            foreach (var record in Records)
            {
                if (!MessagesByRecord.TryGetValue(record.Id, out var messages) || !messages.Contains(messageId)) continue;
                var score = forms.Max(f => EvalText.Jaccard(f, record.Content));
                if (score > best.Score) best = (record.Id, score);
            }
            return best.Score >= 0.3 ? best : (null, best.Score);
        }

        // Relação ligada ao registro com a mesma ordem de sujeito e objeto, nomes comparados sem caixa.
        public bool RelationOk(Dictionary<string, string> ents, Guid recordId, List<string> rel)
        {
            var linked = Links.Where(l => l.MemoryId == recordId).Select(l => l.RelationId).ToHashSet();
            var subject = ents[rel[0]];
            var obj = ents[rel[2]];
            return Relations.Any(r => linked.Contains(r.Id) &&
                string.Equals(EntityNames.GetValueOrDefault(r.SubjectEntityId), subject, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(EntityNames.GetValueOrDefault(r.ObjectEntityId), obj, StringComparison.OrdinalIgnoreCase));
        }

        public bool HasLinkedRelation(Guid recordId) => Links.Any(l => l.MemoryId == recordId);

        // Vigente: ativa e sem fim de validade já passado. Encerrada, substituída ou esquecida não é vigente.
        public bool IsCurrent(Guid recordId, DateTimeOffset now)
        {
            var record = Records.Single(r => r.Id == recordId);
            return record.Status == MemoryStatus.Active && (record.ValidUntil is null || record.ValidUntil > now);
        }

        // Validade confere só quando o gabarito informa a data. Diferença de até um minuto é aceita.
        public bool? TimeOk(Guid recordId, string? vf, string? vu)
        {
            if (vf is null && vu is null) return null;
            var record = Records.Single(r => r.Id == recordId);
            var ok = true;
            if (vf is not null) ok &= record.ValidFrom is not null && Math.Abs((record.ValidFrom.Value - EvalText.Instant(vf)).TotalMinutes) < 1;
            if (vu is not null) ok &= record.ValidUntil is not null && Math.Abs((record.ValidUntil.Value - EvalText.Instant(vu)).TotalMinutes) < 1;
            return ok;
        }
    }
}

public static class EvalResults
{
    public static void Write(string dir, IEnumerable<Dictionary<string, object?>> rows, IEnumerable<EvalCall> calls)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, "results.jsonl"), rows.Select(r => JsonSerializer.Serialize(r)));
        File.WriteAllLines(Path.Combine(dir, "calls.jsonl"), calls.Select(c => JsonSerializer.Serialize(c)));
    }
}
