// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Prompts;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class SentinelGeneralEvaluationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private const string MailText = "A avaliação de cálculo vetorial passou para quarta às 20h.";
    private const string UserStatement = "Estou cursando cálculo vetorial neste semestre.";

    [Theory]
    [InlineData("Recebido, obrigado.", false, "routine_reply")]
    [InlineData("A avaliação mudou.", true, "read_state")]
    public async Task GeneralNoiseSkipsBothPersonalContextAndModel(string body, bool readOnly, string reason)
    {
        var model = new TestModel("");
        var context = new TestContext();
        var evaluator = new SentinelEvaluator(model, context);

        var decision = await evaluator.AssessGeneralAsync(Mail(body, readOnly), [], Now, default);

        Assert.Equal("silent", decision.Outcome);
        Assert.Equal(reason, decision.Reason);
        Assert.Equal(0, context.Reads);
        Assert.Null(model.Request);
    }

    [Fact]
    public async Task GeneralAlertUsesAnExistingContextReferenceAndRedactsBothInputs()
    {
        var model = new TestModel(Alert("personal_context", 1));
        var evaluator = new SentinelEvaluator(model, new TestContext(new SentinelContextItem("recent_user_statement", UserStatement)));

        var decision = await evaluator.AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("material_change", decision.Reason);
        Assert.Equal(MailText, decision.Summary);
        Assert.False(decision.IsUrgent);
        var request = Assert.IsType<ModelToolRequest>(model.Request);
        Assert.Empty(request.Tools);
        Assert.Equal(1, request.MaxIterations);
        var message = request.Request.InputItems![1].GetProperty("content").GetString()!;
        using var evidence = JsonDocument.Parse(message);
        var item = Assert.Single(evidence.RootElement.GetProperty("personalContext").EnumerateArray());
        Assert.Equal(1, item.GetProperty("number").GetInt32());
        Assert.Equal(UserStatement, item.GetProperty("text").GetString());
        var audit = JsonSerializer.Serialize(request.Request.AuditInputItems);
        Assert.Contains("sentinel_evidence_redacted", audit);
        Assert.DoesNotContain("vetorial", audit);
    }

    [Theory]
    [InlineData(null, null, "silent", "not_relevant")]
    [InlineData("personal_context", 2, "silent", "not_relevant")]
    [InlineData("direct_action", null, "notify", "material_change")]
    public async Task GeneralClassifierRequiresDirectImpactOrAnAvailableContextReference(string? basis, int? reference,
        string outcome, string reason)
    {
        var model = new TestModel(Alert(basis, reference));
        var evaluator = new SentinelEvaluator(model, new TestContext(new SentinelContextItem("valid_memory", UserStatement)));

        var decision = await evaluator.AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal(outcome, decision.Outcome);
        Assert.Equal(reason, decision.Reason);
    }

    [Fact]
    public async Task ContextualAlertStillRequiresALiteralQuoteFromTheCurrentEmail()
    {
        var model = new TestModel(Alert("personal_context", 1, UserStatement));
        var evaluator = new SentinelEvaluator(model, new TestContext(new SentinelContextItem("valid_memory", UserStatement)));

        var decision = await evaluator.AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal("silent", decision.Outcome);
        Assert.Equal("unverified_evidence", decision.Reason);
    }

    [Fact]
    public async Task DirectPersonalImpactDoesNotRequireAlreadyKnowingTheSubject()
    {
        var model = new TestModel(Alert("direct_action", null));
        var evaluator = new SentinelEvaluator(model);

        var decision = await evaluator.AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        var message = model.Request!.Request.InputItems![1].GetProperty("content").GetString()!;
        using var evidence = JsonDocument.Parse(message);
        Assert.Empty(evidence.RootElement.GetProperty("personalContext").EnumerateArray());
    }

    [Theory]
    [InlineData("imminent_deadline", "Confirme o recebimento até 09h15.", "2026-11-30T09:15:00-03:00", true)]
    [InlineData("imminent_deadline", "Confirme o recebimento até 09h15.", "2026-11-30T23:15:00Z", false)]
    [InlineData("imminent_deadline", "Confirme o recebimento até 09h15.", null, false)]
    [InlineData("immediate_risk", "O cartão está sendo usado sem autorização. Bloqueie agora.", null, true)]
    [InlineData("immediate_risk", "URGENTE", null, false)]
    [InlineData("immediate_risk", "O cartão deve ser bloqueado agora.", null, false)]
    public async Task ImmediateDeliveryRequiresCurrentEmailEvidenceAndAValidDeadlineWhenApplicable(
        string kind, string urgencyQuote, string? actionBy, bool isUrgent)
    {
        const string body = "URGENTE. Confirme o recebimento até 09h15. O cartão está sendo usado sem autorização. Bloqueie agora.";
        var model = new TestModel(Alert("direct_action", null, body, kind, urgencyQuote, actionBy));
        var evaluator = new SentinelEvaluator(model);

        var decision = await evaluator.AssessGeneralAsync(Mail(body), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal(isUrgent, decision.IsUrgent);
    }

    private const string SecurityRisk = "Versões antigas do TeamViewer podem permitir acesso não autorizado.";
    private static SentinelObservation SecurityMail() => Mail(
        $"{SecurityRisk} Atualize o aplicativo se ele estiver instalado.") with
    {
        Subject = "Boletim crítico de segurança do TeamViewer",
        Sender = "TeamViewer <alerts@teamviewer.example>",
    };

    [Fact]
    public async Task CriticalVendorAdvisoryWithUnknownUseGetsAConditionalDigestNotice()
    {
        var model = new TestModel(SecurityAlert("TeamViewer", SecurityRisk, urgencyKind: "immediate_risk"));
        var evaluator = new SentinelEvaluator(model);

        var decision = await evaluator.AssessGeneralAsync(SecurityMail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("security_precaution", decision.Reason);
        Assert.StartsWith("Confira se este aviso sobre TeamViewer se aplica a você.", decision.Summary);
        Assert.Contains("se estiver instalado", decision.Summary);
        Assert.False(decision.IsUrgent);
        var policy = model.Request!.Request.InputItems![0].GetProperty("content").GetString();
        Assert.Contains("Distinga uso atual, uso passado", policy);
        Assert.Contains("Silencie quando o contexto excluir claramente toda a exposição descrita", policy);
    }

    [Theory]
    [InlineData(null, SecurityRisk, "notify", null, "unverified_evidence")]
    [InlineData("Outro serviço", SecurityRisk, "notify", null, "unverified_evidence")]
    [InlineData("TeamViewer", "TeamViewer", "notify", null, "unverified_evidence")]
    [InlineData("TeamViewer", "O programa não foi instalado.", "notify", null, "unverified_evidence")]
    [InlineData("TeamViewer", SecurityRisk, "defer", null, "not_relevant")]
    [InlineData("TeamViewer", SecurityRisk, "notify", 1, "not_relevant")]
    public async Task SecurityPrecautionRequiresTheNamedServiceAndEvidenceFromTheCurrentMail(
        string? service, string quote, string outcome, int? reference, string reason)
    {
        var evaluator = new SentinelEvaluator(new TestModel(SecurityAlert(service, quote, outcome, reference)));

        var decision = await evaluator.AssessGeneralAsync(SecurityMail(), [], Now, default);

        Assert.Equal("silent", decision.Outcome);
        Assert.Equal(reason, decision.Reason);
    }

    [Theory]
    [InlineData("Foi registrada uma cobrança de R$ 600,00 pela renovação anual do Duolingo.", false)]
    [InlineData("Sua conta teve um acesso não autorizado. Revise a atividade agora.", true)]
    public async Task ActualChargeAndPersonalAccountIncidentKeepTheirDirectNotice(string body, bool urgent)
    {
        var model = new TestModel(Alert("direct_action", null, body,
            urgencyKind: urgent ? "immediate_risk" : null, urgencyQuote: urgent ? body : null, summary: body));
        var evaluator = new SentinelEvaluator(model);

        var decision = await evaluator.AssessGeneralAsync(Mail(body), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("material_change", decision.Reason);
        Assert.Equal(body, decision.Summary);
        Assert.Equal(urgent, decision.IsUrgent);
    }

    private const string PendingPayment = "O pagamento do seu ingresso do The Town está pendente.";
    private static readonly object KnownTransient = new { knows = true, transient = true, loss = (string?)null };

    [Fact]
    public async Task PolicyStatesTheBrevityLimitInBothModesAndTheThreeQuestionsInGeneralMode()
    {
        var model = new TestModel(Alert("direct_action", null));
        var evaluator = new SentinelEvaluator(model);

        await evaluator.AssessGeneralAsync(Mail(), [], Now, default);
        var general = model.Request!.Request.InputItems![0].GetProperty("content").GetString()!;
        await evaluator.AssessAsync("Acompanhe os prazos de cálculo.", Mail(), [], Now, default);
        var specific = model.Request!.Request.InputItems![0].GetProperty("content").GetString()!;

        Assert.All(new[] { general, specific }, policy =>
        {
            Assert.Contains("uma única frase curta", policy);
            Assert.Contains("Não explique o que é óbvio", policy);
            Assert.Contains("Prazo, valor ou ressalva entram só quando mudam", policy);
            Assert.DoesNotContain("A entrada traz recheck", policy);
        });
        Assert.Contains("PRIMEIRA chave do JSON, no objeto check", general);
        Assert.All(new[] { "knows:", "transient:", "loss:", "nunca conta como sabido", "reutilize a factKey dele",
                "costuma chegar em minutos", "inscrição recebida e processamento iniciado confirmam o que ele fez", "nunca só o estado" },
            text => Assert.Contains(text, general));
        Assert.DoesNotContain("objeto check", specific);
    }

    [Theory]
    [InlineData(true, null, "silent", "already_known")]
    [InlineData(true, " ", "silent", "already_known")]
    [InlineData(true, "perde o desconto se não pagar hoje", "notify", "material_change")]
    [InlineData(false, null, "notify", "material_change")]
    public async Task SelfCheckSilencesOnlyWhatTheUserAlreadyKnowsAndLosesNothingBy(bool knows, string? loss,
        string outcome, string reason)
    {
        var model = new TestModel(Alert("direct_action", null, check: new { knows, transient = false, loss }));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal(outcome, decision.Outcome);
        Assert.Equal(reason, decision.Reason);
        Assert.Equal("calculo-vetorial", decision.FactKey);
    }

    [Fact]
    public async Task AccountSecurityEventThatIsNotKnownStillNotifies()
    {
        const string body = "Detectamos um novo acesso à sua conta em um aparelho desconhecido.";
        var model = new TestModel(Alert("direct_action", null, body, summary: body,
            check: new { knows = false, transient = false, loss = "conta exposta" }));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(body), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal(body, decision.Summary);
    }

    [Fact]
    public async Task ANoticeWithoutTheCheckObjectIsKept()
    {
        var model = new TestModel(JsonSerializer.Serialize(new
        {
            outcome = "notify", reason = "material_change", factKey = "calculo-vetorial", materialKey = "avaliacao-quarta-20h",
            summary = MailText, quote = MailText, impactBasis = "direct_action",
        }));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal(MailText, decision.Summary);
    }

    [Fact]
    public async Task TransientStateWaitsThirtyMinutesForTheFollowUpInsteadOfNotifying()
    {
        var model = new TestModel(Alert("direct_action", null, PendingPayment, summary: PendingPayment, check: KnownTransient));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(PendingPayment), [], Now, default);

        Assert.Equal("deferred", decision.Outcome);
        Assert.Equal("awaiting_follow_up", decision.Reason);
        Assert.Equal(Now.AddMinutes(30), decision.RecheckAt);
        Assert.Equal(Now.AddHours(6), decision.ExpiresAt);
        Assert.Equal("calculo-vetorial", decision.FactKey);
        Assert.Equal("avaliacao-quarta-20h", decision.MaterialKey);
        Assert.Null(decision.Summary);
        using var input = JsonDocument.Parse(model.Request!.Request.InputItems![1].GetProperty("content").GetString()!);
        Assert.False(input.RootElement.TryGetProperty("recheck", out _));
        // The thread tells the model which entries of the history belong to another conversation.
        Assert.Equal("class", input.RootElement.GetProperty("observation").GetProperty("threadKey").GetString());
    }

    [Fact]
    public async Task TransientStateWithProvenUrgencyNotifiesAtOnce()
    {
        const string body = "O cartão está sendo usado sem autorização. Bloqueie agora.";
        var model = new TestModel(Alert("direct_action", null, body, "immediate_risk", body, summary: body, check: KnownTransient));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(body), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.True(decision.IsUrgent);
    }

    [Fact]
    public async Task RecheckAfterTheWaitIsMarkedForTheModelAndIsNotDeferredOrSilencedAgain()
    {
        var model = new TestModel(Alert("direct_action", null, PendingPayment, summary: PendingPayment, check: KnownTransient));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(PendingPayment), [], Now, default, waitedMinutes: 30);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal(PendingPayment, decision.Summary);
        Assert.Null(decision.RecheckAt);
        var items = model.Request!.Request.InputItems!;
        var policy = items[0].GetProperty("content").GetString()!;
        Assert.All(new[] { "A entrada traz recheck", "sem nova espera", "responda só \"notify\" ou \"silent\"",
            "normalmente leva mais que waitedMinutes" }, text => Assert.Contains(text, policy));
        using var input = JsonDocument.Parse(items[1].GetProperty("content").GetString()!);
        Assert.Equal(30, input.RootElement.GetProperty("recheck").GetProperty("waitedMinutes").GetInt32());
    }

    [Theory]
    [InlineData(null, "deferred", "fresh_evidence_needed")]
    [InlineData(30, "silent", "invalid_recheck_window")]
    public async Task ASecondWaitIsNotAcceptedOnTheRecheckAfterTheWait(int? waitedMinutes, string outcome, string reason)
    {
        var model = new TestModel(JsonSerializer.Serialize(new
        {
            outcome = "defer", reason = "fresh_evidence_needed", factKey = "calculo-vetorial", materialKey = "avaliacao-quarta-20h",
            recheckAt = Now.AddHours(1).ToString("O"), expiresAt = Now.AddHours(3).ToString("O"), impactBasis = "direct_action",
        }));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(PendingPayment), [], Now, default, waitedMinutes);

        Assert.Equal(outcome, decision.Outcome);
        Assert.Equal(reason, decision.Reason);
    }

    [Fact]
    public async Task ACheckOfTheWrongTypeIsIgnoredAndTheNoticeIsKept()
    {
        object[] checks = ["sim", new { knows = "sim", transient = true, loss = (string?)null },
            new { knows = true, transient = false, loss = 0 }];
        foreach (var check in checks)
        {
            var decision = await new SentinelEvaluator(new TestModel(Alert("direct_action", null, check: check)))
                .AssessGeneralAsync(Mail(), [], Now, default);

            Assert.Equal("notify", decision.Outcome);
            Assert.Equal(MailText, decision.Summary);
        }
    }

    [Fact]
    public async Task AnExtraAnswerInTheCheckDoesNotDiscardTheOtherThree()
    {
        var model = new TestModel(Alert("direct_action", null,
            check: new { knows = true, transient = false, loss = (string?)null, why = "ele acabou de comprar" }));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(), [], Now, default);

        Assert.Equal("silent", decision.Outcome);
        Assert.Equal("already_known", decision.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VendorSecurityBulletinSkipsTheSelfCheck(bool transient)
    {
        var model = new TestModel(SecurityAlert("TeamViewer", SecurityRisk,
            check: new { knows = true, transient, loss = (string?)null }));

        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(SecurityMail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("security_precaution", decision.Reason);
        Assert.Null(decision.RecheckAt);
    }

    [Fact]
    public async Task SpecificSentinelIgnoresTheCheckObject()
    {
        var model = new TestModel(Alert(null, null, check: KnownTransient));

        var decision = await new SentinelEvaluator(model).AssessAsync("Acompanhe os prazos de cálculo.", Mail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Null(decision.RecheckAt);
    }

    [Fact]
    public async Task SpecificSentinelReadsOnlyTheCommonMemoryOfThePersonalContext()
    {
        var model = new TestModel(Alert(null, null));
        var context = new TestContext(new SentinelContextItem("recent_user_statement", UserStatement),
            new SentinelContextItem("common_memory", "Memória de teste."));
        var evaluator = new SentinelEvaluator(model, context);

        var decision = await evaluator.AssessAsync("Acompanhe os prazos de cálculo.", Mail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal(1, context.Reads);
        var input = model.Request!.Request.InputItems![1].GetProperty("content").GetString();
        Assert.Contains("common_memory", input);
        Assert.DoesNotContain("recent_user_statement", input);
    }

    [Fact]
    public async Task LocalContextSelectsCurrentMemoriesAndRelatedPersonalActivity()
    {
        var options = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(options);
        var recent = new Conversation();
        recent.AddMessage("user", UserStatement, Now.AddDays(-2));
        recent.AddMessage("assistant", "Texto do assistente sobre cálculo vetorial.", Now.AddDays(-2));
        recent.AddMessage("user", "Mensagem sem relação sobre compras.", Now.AddDays(-1));
        recent.AddMessage("user", "Texto antigo sobre cálculo vetorial.", Now.AddDays(-40));
        db.Conversations.Add(recent);
        db.MemoryRecords.AddRange(
            new MemoryRecord("Tenho uma avaliação de cálculo vetorial neste mês.", Now.AddDays(-3), Now.AddDays(5), Now),
            new MemoryRecord("Outra avaliação de cálculo vetorial do semestre passado.", Now.AddDays(-180), Now.AddDays(-1), Now),
            new MemoryRecord("Uma anotação sobre compras e férias.", null, null, Now));
        db.Reminders.Add(new Reminder("Preparar a avaliação de cálculo vetorial.", Now.AddDays(5), "America/Sao_Paulo", null, Now));
        await db.SaveChangesAsync();
        var provider = new SentinelPersonalContext(db, new TestInstructions(), new MemoryStore(db), new MemoryAutoContextOptions());

        var personal = await provider.ReadAsync(Mail(), Now, default);

        Assert.Contains(personal, item => item.Source == "owner_instructions");
        Assert.Contains(personal, item => item.Source == "valid_memory" && item.Text.StartsWith("Tenho uma avaliação"));
        Assert.Contains(personal, item => item.Source == "recent_user_statement" && item.Text == UserStatement);
        Assert.Contains(personal, item => item.Source == "scheduled_reminder" && item.At == Now.AddDays(5));
        Assert.DoesNotContain(personal, item => item.Text.Contains("compras") || item.Text.Contains("assistente") ||
            item.Text.Contains("antigo") || item.Text.Contains("semestre passado"));
    }

    [Theory]
    [InlineData("TeamViewer <avisos@updates.teamviewer.com>", true, true)]
    [InlineData("TeamViewer <avisos@example.com>", true, false)]
    [InlineData("TeamViewer <avisos@updates.teamviewer.com>", false, false)]
    public async Task ExactSubjectAndDomainTermRecoversUsageHistoryWhenBroadLookupMisses(
        string sender, bool memoryEnabled, bool expectMemories)
    {
        var options = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(options);
        const string olderUse = "Usei TeamViewer durante o trabalho remoto.";
        const string currentNonUse = "Parei de usar TeamViewer desde que aposentei o notebook.";
        db.MemoryRecords.AddRange(
            new MemoryRecord(olderUse, null, null, Now.AddMonths(-2)),
            new MemoryRecord(currentNonUse, Now.AddDays(-2), null, Now.AddDays(-1)),
            new MemoryRecord("Outra anotação vencida sobre TeamViewer.", Now.AddMonths(-5), Now.AddMonths(-4), Now.AddMonths(-5)));
        await db.SaveChangesAsync();
        var provider = new SentinelPersonalContext(db, new TestInstructions(), new MemoryStore(db),
            new MemoryAutoContextOptions { Enabled = memoryEnabled });
        var observation = Mail() with {
            Subject = "TeamViewer: Alerta crítico de segurança", Sender = sender,
            Text = "Uma vulnerabilidade crítica exige atualizar para a versão mais recente."
        };

        var personal = await provider.ReadAsync(observation, Now, default);

        var entries = personal.Where(item => item.Source == "valid_memory").ToArray();
        if (!expectMemories)
        {
            Assert.Empty(entries);
            return;
        }
        Assert.Collection(entries,
            item => { Assert.Equal(currentNonUse, item.Text); Assert.Equal(Now.AddDays(-2), item.At); },
            item => { Assert.Equal(olderUse, item.Text); Assert.Equal(Now.AddMonths(-2), item.At); });
    }

    private static SentinelObservation Mail(string body = MailText, bool readOnly = false) =>
        new("gmail:test", "class", Now, "Avaliação de cálculo vetorial", "Turma", body, false,
            "https://mail.google.com/mail/#all/test", readOnly);

    private static string Alert(string? basis, int? reference, string quote = MailText,
        string? urgencyKind = null, string? urgencyQuote = null, string? actionBy = null, string summary = MailText,
        object? check = null) =>
        JsonSerializer.Serialize(new
        {
            check,
            outcome = "notify",
            reason = "material_change",
            factKey = "calculo-vetorial",
            materialKey = "avaliacao-quarta-20h",
            completion = "pending",
            summary,
            quote,
            recheckAt = (string?)null,
            expiresAt = (string?)null,
            impactBasis = basis,
            contextItem = reference,
            urgencyKind,
            urgencyQuote,
            actionBy
        });

    private static string SecurityAlert(string? service, string quote, string outcome = "notify",
        int? reference = null, string? urgencyKind = null, object? check = null) => JsonSerializer.Serialize(new
        {
            check,
            outcome,
            reason = "material_change",
            factKey = "boletim-seguranca-produto",
            materialKey = "edicao-2026-11-30",
            summary = "O boletim relata risco de acesso indevido. Atualize o app se estiver instalado.",
            quote,
            impactBasis = "security_precaution",
            contextItem = reference,
            affectedService = service,
            urgencyKind,
            urgencyQuote = quote,
        });

    private sealed class TestModel(string response) : IAegisModelClient
    {
        public ModelToolRequest? Request { get; private set; }
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ModelToolResponse(response, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }
        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TestContext(params SentinelContextItem[] items) : ISentinelPersonalContext
    {
        public int Reads { get; private set; }
        public Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now,
            CancellationToken ct, bool memoryOnly = false)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<SentinelContextItem>>(memoryOnly ? items.Where(x => x.Source == "common_memory").ToArray() : items);
        }
    }

    private sealed class TestInstructions : IOwnerInstructions
    {
        public Task<InstructionSettings> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new InstructionSettings("Dê prioridade aos compromissos que mudam.", Guid.Empty));
        public Task<InstructionSettings?> UpdateAsync(string text, Guid expectedRevision, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
