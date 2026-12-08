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

    [Fact]
    public async Task SpecificSentinelKeepsItsExistingContractWithoutPersonalContext()
    {
        var model = new TestModel(Alert(null, null));
        var context = new TestContext(new SentinelContextItem("recent_user_statement", UserStatement));
        var evaluator = new SentinelEvaluator(model, context);

        var decision = await evaluator.AssessAsync("Acompanhe os prazos de cálculo.", Mail(), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal(0, context.Reads);
        var input = model.Request!.Request.InputItems![1].GetProperty("content").GetString();
        Assert.DoesNotContain("personalContext", input);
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

    private static SentinelObservation Mail(string body = MailText, bool readOnly = false) =>
        new("gmail:test", "class", Now, "Avaliação de cálculo vetorial", "Turma", body, false,
            "https://mail.google.com/mail/#all/test", readOnly);

    private static string Alert(string? basis, int? reference, string quote = MailText,
        string? urgencyKind = null, string? urgencyQuote = null, string? actionBy = null) =>
        JsonSerializer.Serialize(new
        {
            outcome = "notify",
            reason = "material_change",
            factKey = "calculo-vetorial",
            materialKey = "avaliacao-quarta-20h",
            completion = "pending",
            summary = MailText,
            quote,
            recheckAt = (string?)null,
            expiresAt = (string?)null,
            impactBasis = basis,
            contextItem = reference,
            urgencyKind,
            urgencyQuote,
            actionBy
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
            CancellationToken ct)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<SentinelContextItem>>(items);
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
