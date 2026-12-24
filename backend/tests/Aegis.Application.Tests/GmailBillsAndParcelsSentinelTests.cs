// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Google;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Email;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Synthetic e-mails and a fake model only. The worker tests need the disposable test database (PostgresFact).
public sealed class GmailBillsAndParcelsSentinelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private const string BillText = "Sua fatura da Luz Elétrica está disponível: valor 123.45, vencimento 2027-01-15.";
    private const string BillQuote = "vencimento 2027-01-15";
    private const string ParcelText = "Seu pedido da Loja Azul com rastreio BR123456789 atualizou o status.";
    private const string ParcelQuote = "rastreio BR123456789";
    private const string GmailUrl = "https://mail.google.com/mail/#all/test";
    private const string BeforeGeneralGmail = "20261130013109_AddSentinelInfrastructure";

    [Fact]
    public async Task NewBillGetsAnAmountDueDateAndOfferFromCodeWithOneModelCall()
    {
        var model = new TestModel(Bill(BillQuote));
        var decision = await new SentinelEvaluator(model).AssessGeneralAsync(Mail(BillText), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("bill", decision.Structured);
        Assert.Equal("Conta de Luz Elétrica de R$ 123,45 vence em 15/01. Quer que eu crie um lembrete?", decision.Summary);
        Assert.DoesNotContain("Resumo que o código não usa", decision.Summary);
        Assert.Equal(decision.FactKey, decision.MaterialKey);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task TheSameBillInAnotherThreadWithOtherWordingKeepsItsKey()
    {
        var first = await new SentinelEvaluator(new TestModel(Bill(BillQuote)))
            .AssessGeneralAsync(Mail(BillText, thread: "t1", id: "m1"), [], Now, default);
        var second = await new SentinelEvaluator(new TestModel(Bill(BillQuote, issuer: "LUZ  elétrica")))
            .AssessGeneralAsync(Mail("Lembrete: " + BillText, thread: "t2", id: "m2"), [], Now, default);

        Assert.Equal(first.FactKey, second.FactKey);
        Assert.StartsWith("conta-", first.FactKey);
    }

    [Theory]
    [InlineData("ENEL", "Enel SP")]
    [InlineData("Enel", "  ENEL S.A. ")]
    [InlineData("Companhia Sabesp", "SABESP")]
    public async Task OneIssuerWrittenDifferentlyWithSameAmountAndDateKeepsOneKey(string issuer, string other)
    {
        var first = await new SentinelEvaluator(new TestModel(Bill(BillQuote, issuer: issuer)))
            .AssessGeneralAsync(Mail(BillText, thread: "t1", id: "m1"), [], Now, default);
        var second = await new SentinelEvaluator(new TestModel(Bill(BillQuote, issuer: other)))
            .AssessGeneralAsync(Mail(BillText, thread: "t2", id: "m2"), [], Now, default);

        Assert.Equal(first.FactKey, second.FactKey);
    }

    // Negative case: different issuers with the same amount and due date are two bills, both notified.
    [Theory]
    [InlineData("ENEL", "Sabesp")]
    [InlineData("Banco do Brasil", "Banco Bradesco")]
    public async Task DifferentIssuersWithSameAmountAndDateKeepDistinctKeys(string issuer, string other)
    {
        var first = await new SentinelEvaluator(new TestModel(Bill(BillQuote, issuer: issuer)))
            .AssessGeneralAsync(Mail(BillText, thread: "t1", id: "m1"), [], Now, default);
        var second = await new SentinelEvaluator(new TestModel(Bill(BillQuote, issuer: other)))
            .AssessGeneralAsync(Mail(BillText, thread: "t2", id: "m2"), [], Now, default);

        Assert.Equal("notify", first.Outcome);
        Assert.Equal("notify", second.Outcome);
        Assert.NotEqual(first.FactKey, second.FactKey);
    }

    [Theory]
    [InlineData("shipped", "unknown", "status-shipped", "Loja Azul: pedido enviado")]
    [InlineData("out_for_delivery", "unknown", "status-out_for_delivery", "Loja Azul: saiu para entrega")]
    [InlineData("delivered", "completed", "status-delivered", "Loja Azul: entregue")]
    public async Task ParcelStatusUsesAFixedTextAndAHashedKeyWithoutTheCode(string status, string completion, string material,
        string summary)
    {
        var decision = await new SentinelEvaluator(new TestModel(Parcel(status))).AssessGeneralAsync(Mail(ParcelText), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("parcel", decision.Structured);
        Assert.Equal(summary, decision.Summary);
        Assert.Equal(material, decision.MaterialKey);
        Assert.Equal(completion, decision.Completion);
        Assert.DoesNotContain("BR123456789", decision.FactKey);
        Assert.DoesNotContain("BR123456789", decision.Summary);
    }

    [Theory]
    [InlineData("1,234,5")]
    [InlineData("1.234")]
    [InlineData("R$ 123,45")]
    [InlineData("1.2.3,4")]
    [InlineData("usd")]
    public async Task InvalidBillFieldsFallBackToTheOrdinaryNoticeWithTheModelSummary(string field)
    {
        var currency = field == "usd" ? "usd" : "BRL";
        var amount = field == "usd" ? "123.45" : field;
        var decision = await new SentinelEvaluator(new TestModel(Bill(BillQuote, amount: amount, currency: currency,
                summary: "Conta de luz com valor ilegível, vence em 15/01.")))
            .AssessGeneralAsync(Mail(BillText), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Equal("material_change", decision.Reason);
        Assert.Null(decision.Structured);
        Assert.Equal("Conta de luz com valor ilegível, vence em 15/01.", decision.Summary);
    }

    [Theory]
    [InlineData("1.234,56")]
    [InlineData("1234,56")]
    [InlineData("1,234.56")]
    [InlineData("1234.56")]
    public async Task UnambiguousAmountFormatsParse(string amount)
    {
        var decision = await new SentinelEvaluator(new TestModel(Bill(BillQuote, amount: amount)))
            .AssessGeneralAsync(Mail(BillText), [], Now, default);

        Assert.Equal("bill", decision.Structured);
        Assert.Equal("Conta de Luz Elétrica de R$ 1.234,56 vence em 15/01. Quer que eu crie um lembrete?", decision.Summary);
    }

    [Fact]
    public async Task UsdBillShowsTheCurrencyCodeAndItsOwnKey()
    {
        var brl = await new SentinelEvaluator(new TestModel(Bill(BillQuote, amount: "12.00")))
            .AssessGeneralAsync(Mail(BillText), [], Now, default);
        var usd = await new SentinelEvaluator(new TestModel(Bill(BillQuote, amount: "12.00", currency: "USD")))
            .AssessGeneralAsync(Mail(BillText), [], Now, default);

        Assert.Equal("bill", usd.Structured);
        Assert.Equal("Conta de Luz Elétrica de USD 12,00 vence em 15/01. Quer que eu crie um lembrete?", usd.Summary);
        Assert.DoesNotContain("R$", usd.Summary);
        Assert.NotEqual(brl.FactKey, usd.FactKey);
    }

    [Fact]
    public async Task BillOutsideTheGeneralSentinelIsIgnoredAsStructuredData()
    {
        var decision = await new SentinelEvaluator(new TestModel(Bill(BillQuote)))
            .AssessAsync("Avise sobre o boleto.", Mail(BillText), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Null(decision.Structured);
    }

    [Fact]
    public async Task SilentBillStaysSilentEvenWhenFieldsArePresent()
    {
        var decision = await new SentinelEvaluator(new TestModel(Bill(BillQuote, outcome: "silent")))
            .AssessGeneralAsync(Mail(BillText), [], Now, default);

        Assert.Equal("silent", decision.Outcome);
        Assert.Null(decision.Structured);
    }

    [Fact]
    public async Task BillLinkedOnlyByPersonalContextFallsBackToTheOrdinaryNotice()
    {
        var decision = await new SentinelEvaluator(new TestModel(Bill(BillQuote, impact: "personal_context", contextItem: 1)),
                new TestContext(new SentinelContextItem("recent", "Pago a luz todo mês.")))
            .AssessGeneralAsync(Mail(BillText), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Null(decision.Structured);
        Assert.Equal("Resumo que o código não usa.", decision.Summary);
    }

    [Fact]
    public async Task ParcelWithoutTrackingCodeOrOrderReferenceFallsBackToTheModelSummary()
    {
        var decision = await new SentinelEvaluator(new TestModel(Parcel("out_for_delivery", tracking: null, order: null,
                summary: "Encomenda da Loja Azul saiu para entrega.")))
            .AssessGeneralAsync(Mail(ParcelText), [], Now, default);

        Assert.Equal("notify", decision.Outcome);
        Assert.Null(decision.Structured);
        Assert.Equal("Encomenda da Loja Azul saiu para entrega.", decision.Summary);
    }

    [Fact]
    public async Task ParcelWithOrderReferenceOnlyIsKeyedByMerchantAndOrder()
    {
        var first = await new SentinelEvaluator(new TestModel(Parcel("shipped", tracking: null, order: "PED-42")))
            .AssessGeneralAsync(Mail(ParcelText), [], Now, default);
        var second = await new SentinelEvaluator(new TestModel(Parcel("delivered", tracking: null, order: "ped-42")))
            .AssessGeneralAsync(Mail(ParcelText, thread: "t9"), [], Now, default);

        Assert.Equal("parcel", first.Structured);
        Assert.Equal(first.FactKey, second.FactKey);
    }

    [Fact]
    public async Task EveryStructuredDecisionCostsExactlyOneModelCall()
    {
        var model = new TestModel(Parcel("shipped"));
        await new SentinelEvaluator(model).AssessGeneralAsync(Mail(ParcelText), [], Now, default);

        Assert.Equal(1, model.Calls);
    }

    [NodePostgresTests.PostgresFact]
    public Task BillFromTwoThreadsNotifiesOnceAndCreatesNoReminder() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            await ConnectGmailAsync(create, clock);
            await EnableAsync(create, source, clock);

            model.Enqueue(Bill(BillQuote));
            source.OnRead("initial", "bill-1", Observation("bill-1", "t1", clock, BillText));
            Assert.True(await RunAsync(create, source, evaluator, clock));
            clock.Advance(TimeSpan.FromMinutes(5));
            model.Enqueue(Bill(BillQuote));
            source.OnRead("bill-1", "bill-2", Observation("bill-2", "t2", clock, BillText));
            Assert.True(await RunAsync(create, source, evaluator, clock));

            await using var db = create();
            Assert.Equal(2, model.Requests.Count);
            Assert.Equal(1, await db.ChatMessages.CountAsync(m => m.Content.Contains("Quer que eu crie um lembrete?")));
            Assert.Empty(await db.Reminders.ToArrayAsync());
            Assert.Equal(new[] { "notified:material_change", "silent:duplicate_material" },
                await db.SentinelDecisions.OrderBy(d => d.ObservedAt).Select(d => d.Outcome + ":" + d.Reason).ToArrayAsync());
        }, BeforeGeneralGmail);

    [NodePostgresTests.PostgresFact]
    public Task ParcelNotifiesOnChangeOncePerStatusAndClosesAtDelivery() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var evaluator = new SentinelEvaluator(model);
            await ConnectGmailAsync(create, clock);
            await EnableAsync(create, source, clock);

            var steps = new[] { ("shipped", "t1"), ("out_for_delivery", "t1"), ("out_for_delivery", "t2"), ("delivered", "t3"),
                ("problem", "t3") };
            var cursor = "initial";
            for (var i = 0; i < steps.Length; i++)
            {
                var (status, thread) = steps[i];
                var next = $"parcel-{i}";
                model.Enqueue(Parcel(status));
                source.OnRead(cursor, next, Observation($"parcel-{i}", thread, clock, ParcelText));
                Assert.True(await RunAsync(create, source, evaluator, clock));
                cursor = next;
                clock.Advance(TimeSpan.FromMinutes(5));
            }

            await using var db = create();
            Assert.Equal(steps.Length, model.Requests.Count);
            Assert.Equal(new[] { "notified:material_change", "notified:material_change", "silent:duplicate_material",
                "notified:material_change", "silent:tracking_closed" },
                await db.SentinelDecisions.OrderBy(d => d.ObservedAt).Select(d => d.Outcome + ":" + d.Reason).ToArrayAsync());
        }, BeforeGeneralGmail);

    [NodePostgresTests.PostgresFact]
    public Task MutedSenderNeverReachesTheModel() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            await ConnectGmailAsync(create, clock);
            await EnableAsync(create, source, clock);
            await using (var rules = create())
            {
                await new GmailSenderRuleStore(rules).MuteAsync("loja@example.test");
                await rules.SaveChangesAsync();
            }

            source.OnRead("initial", "muted", Observation("muted-1", "t1", clock, ParcelText, sender: "loja@example.test"));
            await RunAsync(create, source, new SentinelEvaluator(model), clock);

            Assert.Empty(model.Requests);
            await using var db = create();
            Assert.Empty(await db.SentinelDecisions.Where(d => d.Outcome == "notified").ToArrayAsync());
        }, BeforeGeneralGmail);

    [NodePostgresTests.PostgresFact]
    public Task AmountsAndTrackingCodesNeverReachTheLogs() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new TestClock();
            var source = new ScriptedGmail();
            var model = new TestModel();
            var logs = new LineLogger<SentinelProcessor>();
            await ConnectGmailAsync(create, clock);
            await EnableAsync(create, source, clock);

            model.Enqueue(Bill(BillQuote));
            source.OnRead("initial", "b", Observation("bill-1", "t1", clock, BillText));
            Assert.True(await RunAsync(create, source, new SentinelEvaluator(model), clock, logs));
            clock.Advance(TimeSpan.FromMinutes(5));
            model.Enqueue(Parcel("shipped"));
            source.OnRead("b", "p", Observation("parcel-1", "t2", clock, ParcelText));
            Assert.True(await RunAsync(create, source, new SentinelEvaluator(model), clock, logs));

            Assert.DoesNotContain(logs.Lines, l => l.Contains("123") || l.Contains("BR123456789") || l.Contains("Luz") ||
                l.Contains("Loja") || l.Contains("example.test"));
        }, BeforeGeneralGmail);

    private static string Bill(string quote, string issuer = "Luz Elétrica", string amount = "123.45", string currency = "BRL",
        string impact = "direct_action", string outcome = "notify", int? contextItem = null,
        string summary = "Resumo que o código não usa.") => JsonSerializer.Serialize(new
        {
            outcome,
            reason = "material_change",
            factKey = "conta-luz",
            materialKey = "conta-luz",
            completion = (string?)null,
            summary,
            quote = outcome == "notify" ? quote : null,
            impactBasis = impact,
            contextItem,
            bill = new { issuer, amount, currency, dueDate = "2027-01-15", kind = "boleto" },
            parcel = (object?)null,
        });

    private static string Parcel(string status, string? tracking = "BR123456789", string? order = null,
        string summary = "Resumo que o código não usa.") => JsonSerializer.Serialize(new
    {
        outcome = "notify",
        reason = "material_change",
        factKey = "entrega-azul",
        materialKey = "entrega-azul",
        completion = (string?)null,
        summary,
        quote = ParcelQuote,
        impactBasis = "direct_action",
        contextItem = (int?)null,
        bill = (object?)null,
        parcel = new { merchant = "Loja Azul", carrier = (string?)null, trackingCode = tracking, orderRef = order, status },
    });

    private static SentinelObservation Mail(string body, string thread = "t1", string id = "m1") =>
        new(id, thread, Now, "Aviso", "contas@example.test", body, false, GmailUrl);

    private static SentinelObservation Observation(string id, string thread, TestClock clock, string text,
        string sender = "contas@example.test") =>
        new(id, thread, clock.GetUtcNow(), "Aviso", sender, text, false, GmailUrl);

    private static SentinelService Service(AegisDbContext db, ScriptedGmail source, TestClock clock) =>
        new(db, new ReminderInterventionStore(db, clock), [source], clock);

    private static async Task ConnectGmailAsync(Func<AegisDbContext> create, TestClock clock)
    {
        // WithDatabase stops at BeforeGeneralGmail; the Sentinel tables of later migrations come from here.
        await using (var upgrade = create()) await upgrade.Database.MigrateAsync();
        await using var db = create();
        db.EmailAccountConnections.Add(new EmailAccountConnection(EmailAccountConnection.GmailProvider, "owner@example.test",
            "fixture-access", "fixture-refresh", clock.GetUtcNow().AddHours(1), GoogleScopes.Gmail));
        await db.SaveChangesAsync();
    }

    private static async Task EnableAsync(Func<AegisDbContext> create, ScriptedGmail source, TestClock clock)
    {
        await using var db = create();
        await Service(db, source, clock).EnableGeneralGmailAsync(default);
    }

    private static async Task<bool> RunAsync(Func<AegisDbContext> create, ScriptedGmail source, ISentinelEvaluator evaluator,
        TestClock clock, LineLogger<SentinelProcessor>? log = null)
    {
        await using var db = create();
        return await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [source], evaluator, clock, log: log)
            .ProcessNextAsync(default);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = Now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class ScriptedGmail : ISentinelSource
    {
        private readonly Dictionary<string, SentinelSourceBatch> batches = new(StringComparer.Ordinal);
        public string Kind => "gmail";
        public SentinelSourceBatch Baseline { get; set; } = new("initial", []);

        public void OnRead(string from, string to, params SentinelObservation[] observations) =>
            batches.Add(from, new(to, observations));

        public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
            Task.FromResult(cursor is null ? Baseline : batches[cursor]);

        public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) => Task.FromResult<SentinelObservation?>(null);
    }

    private sealed class TestModel(string? response = null) : IAegisModelClient
    {
        private readonly Queue<string> responses = new();
        public List<ModelToolRequest> Requests { get; } = [];
        public int Calls => Requests.Count;
        public ModelToolRequest? Request => Requests.LastOrDefault();

        public void Enqueue(string value) => responses.Enqueue(value);

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var text = responses.Count > 0 ? responses.Dequeue() : response!;
            return Task.FromResult(new ModelToolResponse(text, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TestContext(params SentinelContextItem[] items) : ISentinelPersonalContext
    {
        public Task<IReadOnlyList<SentinelContextItem>> ReadAsync(SentinelObservation observation, DateTimeOffset now,
            CancellationToken ct, bool memoryOnly = false) => Task.FromResult<IReadOnlyList<SentinelContextItem>>(items);
    }
}
