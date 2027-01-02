// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Application.Email;
using Aegis.Application.Nodes;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Application.Trips;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Aegis.Infrastructure.Trips;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 extra 1, delivery V1: the trip by chat. Names, codes and addresses are invented.
public sealed class TripTests
{
    private const string Airline = "Reserva ABC123 confirmada. Voo 123 de São Paulo (GRU, Terminal 3) para Lisboa (LIS). Partida: domingo, 10 de janeiro de 2027, 8h40. Chegada: 10 de janeiro de 2027, 22:10.";
    private const string Back = "Reserva ABC123. Voo 124 de Lisboa para São Paulo. Partida: quarta-feira, 13 de janeiro de 2027, 18h05. Chegada: 14 de janeiro, 01:20.";
    private const string Hotel = "Hotel Aurora, Rua das Flores 10, Lisboa. Confirmação H-77821. Entrada: 10/01/2027 a partir das 15:00. Saída: 13/01/2027 até 11:00.";

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.Parse("2027-01-02T12:00:00Z");
        public override DateTimeOffset GetUtcNow() => now;
        public void Set(string utc) => now = DateTimeOffset.Parse(utc);
    }
    private sealed class Mailbox : IEmailService
    {
        public Dictionary<string, EmailContentData> Mails { get; } = [];
        public void Add(string id, string from, string subject, string body, string receivedUtc) =>
            Mails[id] = new(id, "thread-" + id, from, null, null, subject, DateTimeOffset.Parse(receivedUtc), body, null, [], [], false, false, false);
        public Task<EmailContentData> ReadEmailAsync(string emailId, EmailBodyReadPurpose readPurpose = EmailBodyReadPurpose.Full, CancellationToken cancellationToken = default) =>
            Mails.TryGetValue(emailId, out var m) ? Task.FromResult(m) : throw new EmailProviderException("not_found", "no such mail");
        public Task<EmailSearchResultData> SearchEmailsAsync(string? query, int? limit = null, bool? includeRead = null, int? newerThanDays = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<EmailSummaryData>> ReadEmailMetadataBatchAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ThreadData> ReadThreadAsync(string threadId, EmailBodyReadPurpose readPurpose = EmailBodyReadPurpose.Full, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkReadAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkUnreadAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> StarAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> UnstarAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkImportantAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> MarkSpamAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EmailModificationResult> UnmarkImportantAsync(IReadOnlyList<string> emailIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
    private sealed class PdfShelf : IEmailAttachmentReader
    {
        public Dictionary<string, string> Texts { get; } = [];
        public Task<string> ReadPdfTextAsync(string emailId, string attachment, CancellationToken cancellationToken = default) =>
            Texts.TryGetValue(emailId + "/" + attachment, out var t) ? Task.FromResult(t) : throw new ArgumentException("Esse anexo não está nesse e-mail.");
    }
    private sealed class Fx : IDisposable
    {
        public Clock Clock { get; } = new();
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mailbox Mail { get; } = new();
        public PdfShelf Pdfs { get; } = new();
        public TripStore Store { get; }
        public TripService Service { get; }
        public Fx(bool device = true)
        {
            if (device)
            {
                var node = new AegisNode(Guid.NewGuid(), "fixture", NodePlatform.Windows, "0.7.0-unstable.11", 1, Clock.GetUtcNow());
                Db.Nodes.Add(node); Db.NodeCapabilities.Add(new(node.Id, "notification.show", 1)); Db.SaveChanges();
            }
            Store = new(Db, new ReminderStore(Db), Clock); Service = new(Store, Mail, Pdfs);
            Mail.Add("m1", "Companhia Aérea <reservas@airline.example>", "Sua reserva ABC123", Airline, "2026-12-28T15:00:00Z");
            Mail.Add("m2", "Hotel Aurora <booking@hotel.example>", "Confirmação", Hotel, "2026-12-29T15:00:00Z");
            Mail.Add("m3", "Companhia Aérea <reservas@airline.example>", "Sua reserva ABC123", Back, "2026-12-28T15:00:00Z");
        }
        public static TripItemArgs Flight(string start = "2027-01-10T08:40", string quote = "Partida: domingo, 10 de janeiro de 2027, 8h40", string? mail = "m1", string? code = "ABC123") =>
            new(Kind: "flight", Title: "São Paulo → Lisboa", Code: code, Start: start, StartZone: "America/Sao_Paulo", StartQuote: mail is null ? null : quote,
                End: "2027-01-10T22:10", EndZone: "Europe/Lisbon", EndQuote: mail is null ? null : "Chegada: 10 de janeiro de 2027, 22:10", EmailId: mail);
        public static TripItemArgs HotelItem() =>
            new(Kind: "lodging", Title: "Hotel Aurora", Place: "Rua das Flores 10", Code: "H-77821", Start: "2027-01-10T15:00", StartZone: "Europe/Lisbon",
                StartQuote: "Entrada: 10/01/2027 a partir das 15:00", End: "2027-01-13T11:00", EndZone: "Europe/Lisbon", EndQuote: "Saída: 13/01/2027 até 11:00", EmailId: "m2");
        public async Task<List<Reminder>> Notices() => (await Db.Reminders.OrderBy(r => r.DueAtUtc).ToListAsync());
        public void Dispose() => Db.Dispose();
    }
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private static string Saved(object result) => JsonSerializer.Serialize(result, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    // ---- TripMailCheck ----
    [Theory]
    [InlineData("Partida 8h40, dia 10 de janeiro", "2027-01-10T08:40", null)]
    [InlineData("10 Jan 2027 08:40", "2027-01-10T08:40", null)]
    [InlineData("January 10, 2027, 8:40 AM", "2027-01-10T08:40", null)]
    [InlineData("10 January, 8:40 PM", "2027-01-10T20:40", null)]
    [InlineData("10 de março às 15h", "2027-03-10T15:00", null)]
    [InlineData("2027-01-10 15:00", "2027-01-10T15:00", null)]
    [InlineData("13/01/2027 11:00", "2027-01-13T11:00", null)]
    [InlineData("10/01/2027 15:00", "2027-01-10T15:00", "dia e mês")]
    [InlineData("07/01 às 08:40", "2027-01-07T08:40", "dia e mês")]
    [InlineData("8 de janeiro, 10h", "2027-01-08T10:00", null)]
    public void TheQuoteProvesDayMonthAndHourInAnyWritingAndOnlyAmbiguousNumbersAskForAConfirmation(string quote, string start, string? check) =>
        Assert.Equal(check, TripMailCheck.Verify("Olá. " + quote + ". Obrigado.", null, null, null, start, quote, null, null));

    [Theory]
    [InlineData("10 de janeiro, 9h40", "2027-01-10T08:40")]
    [InlineData("11 de janeiro, 8h40", "2027-01-10T08:40")]
    [InlineData("10 de fevereiro, 8h40", "2027-01-10T08:40")]
    [InlineData("8 de janeiro, 10h", "2027-01-10T08:00")]
    [InlineData("partida às 8h40", "2027-01-10T08:40")]
    public void AWrongDayMonthOrHourIsRefused(string quote, string start) =>
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(quote, null, null, null, start, quote, null, null));

    [Fact]
    public void AQuoteThatIsNotInTheMailOrIsMissingIsRefusedEvenWhenItLooksRight()
    {
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(Airline, null, null, null, "2027-01-10T08:40", "Partida: 10 de janeiro de 2027, 8h40", null, null));
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(Airline, null, null, null, "2027-01-10T08:40", null, null, null));
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(Airline, null, null, null, "2027-01-10T08:40", new string('x', 301), null, null));
    }

    [Fact]
    public void CodePlaceAndFlightNumbersMustBeWrittenInTheMailIgnoringCaseAccentsAndSpaces()
    {
        Assert.Null(TripMailCheck.Verify(Airline, "abc 123", "sao paulo (gru, terminal 3)", "Voo 123", null, null, null, null));
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(Airline, "XYZ999", null, null, null, null, null, null));
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(Airline, null, "Aeroporto de Faro", null, null, null, null, null));
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(Airline, null, null, "Voo 999, assento 14C", null, null, null, null));
    }

    // ---- bus ticket in a PDF ----
    private const string BusPdf = "Passagem de ônibus. Localizador BUS4471. Viação Exemplo. Rodoviária de Lisboa, plataforma 12, poltrona 14. Saída: 9 de janeiro de 2027, 21:30. Chegada: 10 de janeiro de 2027, 06:15.";
    private static TripItemArgs Bus(string? attachment = "passagem.pdf", string? start = "2027-01-09T21:30") =>
        new(Kind: "ground", Title: "Lisboa → Porto", Code: "BUS4471", Place: "Rodoviária de Lisboa, plataforma 12", Details: "poltrona 14", Start: start, StartZone: "Europe/Lisbon",
            StartQuote: "Saída: 9 de janeiro de 2027, 21:30", EmailId: "m4", AttachmentId: attachment);
    private static Fx BusFx(bool device = true)
    {
        var f = new Fx(device);
        f.Mail.Add("m4", "Viação <vendas@bus.example>", "Sua passagem", "Segue a passagem em anexo.", "2027-01-02T10:00:00Z");
        f.Pdfs.Texts["m4/passagem.pdf"] = BusPdf; return f;
    }

    [Fact]
    public async Task ABusTicketThatIsOnlyInThePdfIsSavedAndItsFactsAreCheckedAgainstThePdf()
    {
        using var f = BusFx();
        var result = Saved(await f.Service.SaveAsync("Volta", [Bus()], default));
        Assert.Contains("\"saved\":true", result);
        var item = await f.Db.TripItems.SingleAsync();
        Assert.Equal("BUS4471", item.Code); Assert.Equal("m4", item.MailId); Assert.False(item.OwnerEdited);
        // The same facts without the PDF text are not in the mail body: refused.
        Assert.Contains("\"saved\":false", Saved(await f.Service.SaveAsync("Volta", [Bus(attachment: null) with { Code = "BUS4472" }], default)));
        Assert.Contains("\"saved\":false", Saved(await f.Service.SaveAsync("Volta", [Bus(start: "2027-01-09T21:45") with { StartQuote = "Saída: 9 de janeiro de 2027, 21:45" }], default)));
    }

    [Fact]
    public async Task APdfThatIsNotInThatMailOrAnAttachmentWithoutItsMailIsRefused()
    {
        using var f = BusFx();
        Assert.Contains("\"saved\":false", Saved(await f.Service.SaveAsync("Volta", [Bus(attachment: "outro.pdf")], default)));
        Assert.Contains("emailId", Saved(await f.Service.SaveAsync("Volta", [Bus() with { EmailId = null }], default)));
        Assert.Empty(await f.Db.TripItems.ToListAsync());
    }

    [Fact]
    public async Task TheBusWarnsTwoHoursBeforeAndInsistsAndTheEveningBefore()
    {
        using var f = BusFx();
        await f.Service.SaveAsync("Volta", [Bus()], default);
        var notices = await f.Notices();
        var go = Assert.Single(notices, n => n.Text.StartsWith("Hora de ir"));
        Assert.Equal(DateTimeOffset.Parse("2027-01-09T19:30:00Z"), go.DueAtUtc); // 21:30 in Lisbon (UTC+0) minus 2 h
        Assert.Equal("Hora de ir: trajeto Lisboa → Porto às 21h30.", go.Text);
        Assert.Contains(notices, n => n.DueAtUtc == DateTimeOffset.Parse("2027-01-08T18:00:00Z"));
        Assert.Equal(120, TripRules.DefaultLead("ground"));
    }

    // ---- the Trip screen route ----
    [Fact]
    public async Task TheScreenListsEveryItemWithWhatIsMissingAndDeletingOneCancelsItsNotices()
    {
        using var f = BusFx();
        await f.Service.SaveAsync("Volta", [Bus()], default);
        var controller = new TripsController(f.Service, f.Clock);
        var ok = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.List(default));
        var json = JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Contains("\"code\":\"BUS4471\"", json); Assert.Contains("\"startZone\":\"Europe/Lisbon\"", json); Assert.Contains("\"generatedAt\"", json);
        var id = (await f.Db.TripItems.SingleAsync()).Id;
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.Remove(id, default));
        Assert.Empty(await f.Db.TripItems.ToListAsync());
        Assert.All(await f.Notices(), n => Assert.Equal(ReminderStatus.Cancelled, n.Status));
    }

    // ---- notices ----
    private static TripItem Item(string kind, string start, string zone, string? end = null, string? endZone = null, int? lead = null)
    {
        var i = new TripItem(DateTimeOffset.Parse("2027-01-02T12:00:00Z")) { Trip = "T", Kind = kind, Title = "A → B", StartsLocal = start, StartZone = zone, EndsLocal = end, EndZone = endZone };
        i.LeadMinutes = lead ?? TripRules.DefaultLead(kind); return i;
    }
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2027-01-02T12:00:00Z");

    [Fact]
    public void AFlightJustAfterMidnightIsWarnedTheEveningBeforeNotAtTheSameHourTheDayBefore()
    {
        var plan = TripRules.Plan(Item("flight", "2027-01-10T00:30", "America/Sao_Paulo"), Now);
        var eve = Assert.Single(plan, n => n.Kind == "eve");
        Assert.Equal(DateTimeOffset.Parse("2027-01-09T21:00:00Z"), eve.Due); // 18:00 on the 9th in Sao Paulo
        Assert.Equal("Voo A → B amanhã às 0h30.", eve.Text);
        var go = Assert.Single(plan, n => n.Kind == "go");
        Assert.Equal(DateTimeOffset.Parse("2027-01-10T00:30:00Z"), go.Due); // three hours before 00:30 in Sao Paulo (03:30Z)
        Assert.Equal("Hora de ir: voo A → B às 0h30.", go.Text); Assert.True(go.Urgent); Assert.False(eve.Urgent);
        Assert.Equal(go.Due, eve.Until); Assert.Equal(DateTimeOffset.Parse("2027-01-10T03:30:00Z"), go.Until);
    }

    [Fact]
    public void ADepartureInLisbonIsScheduledInLisbonTimeWhateverTheServerZoneIs()
    {
        var plan = TripRules.Plan(Item("flight", "2027-01-10T08:40", "Europe/Lisbon"), Now);
        Assert.Equal(DateTimeOffset.Parse("2027-01-09T18:00:00Z"), plan.Single(n => n.Kind == "eve").Due);
        Assert.Equal(DateTimeOffset.Parse("2027-01-10T05:40:00Z"), plan.Single(n => n.Kind == "go").Due);
        Assert.All(plan, n => Assert.Equal("Europe/Lisbon", n.Zone));
    }

    [Fact]
    public void TheDaylightChangeInNewYorkMovesTheEveningAndTheGoNoticeByTheirOwnOffsets()
    {
        var plan = TripRules.Plan(Item("flight", "2027-03-14T08:00", "America/New_York"), Now);
        Assert.Equal(DateTimeOffset.Parse("2027-03-13T23:00:00Z"), plan.Single(n => n.Kind == "eve").Due); // 18:00 EST
        Assert.Equal(DateTimeOffset.Parse("2027-03-14T09:00:00Z"), plan.Single(n => n.Kind == "go").Due);  // 05:00 EDT
    }

    [Fact]
    public void LodgingWarnsBeforeCheckoutAndOtherKindsOnlyOneHourBeforeAndNothingWithoutAnHour()
    {
        var stay = TripRules.Plan(Item("lodging", "2027-01-10T15:00", "Europe/Lisbon", "2027-01-13T11:00", "Europe/Lisbon"), Now).Single();
        Assert.Equal("out", stay.Kind); Assert.Equal(DateTimeOffset.Parse("2027-01-13T09:00:00Z"), stay.Due); Assert.Equal("Saída do A → B até 11h.", stay.Text); Assert.False(stay.Urgent);
        var train = TripRules.Plan(Item("other", "2027-01-10T09:00", "Europe/Lisbon"), Now).Single();
        Assert.Equal("go", train.Kind); Assert.Equal(DateTimeOffset.Parse("2027-01-10T08:00:00Z"), train.Due);
        Assert.Empty(TripRules.Plan(Item("flight", "2027-01-10", "Europe/Lisbon"), Now));
        Assert.Empty(TripRules.Plan(Item("lodging", "2027-01-10", "Europe/Lisbon", "2027-01-13", null), Now));
    }

    [Fact]
    public void AfterTheDepartureNoNoticeIsPlannedAndItemsCanBeMissingOnlyWhatIsEmptyOrABareNight()
    {
        Assert.Empty(TripRules.Plan(Item("flight", "2027-01-10T08:40", "Europe/Lisbon"), DateTimeOffset.Parse("2027-01-10T08:41:00Z")));
        var leg1 = Item("flight", "2027-01-10T08:40", "America/Sao_Paulo", "2027-01-10T22:10", "Europe/Lisbon");
        var leg2 = Item("flight", "2027-01-13T18:05", "Europe/Lisbon");
        var hotel = Item("lodging", "2027-01-10T15:00", "Europe/Lisbon", "2027-01-12T11:00", "Europe/Lisbon");
        Assert.Equal(new[] { "A → B: falta o endereço.", "Sem hospedagem de 12 a 13 de janeiro." }, TripRules.Missing(new[] { leg1, leg2, hotel }));
        hotel.Place = "Rua das Flores 10"; hotel.EndsLocal = "2027-01-13T11:00";
        Assert.Empty(TripRules.Missing(new[] { leg1, leg2, hotel }));
        leg2.StartsLocal = "2027-01-13"; leg2.Check = "dia e mês";
        Assert.Equal(new[] { "A → B: falta a hora.", "A → B: confira dia e mês." }, TripRules.Missing(new[] { leg1, leg2, hotel }));
        leg2.Cancelled = true; Assert.Empty(TripRules.Missing(new[] { leg1, leg2, hotel }));
    }

    // ---- saving ----
    [Fact]
    public async Task TwoMailsBecomeAFlightAndAHotelWithTheRightNoticesAndTheSourceIsShown()
    {
        using var f = new Fx();
        var result = Saved(await f.Service.SaveAsync("Lisboa", [Fx.Flight(), Fx.HotelItem()], default));
        Assert.DoesNotContain("\"saved\":false", result); Assert.Contains("confira dia e mês", result);
        var notices = await f.Notices();
        Assert.Equal(new[] { "2027-01-09T21:00:00Z", "2027-01-10T08:40:00Z", "2027-01-13T09:00:00Z" }.Select(x => DateTimeOffset.Parse(x)), notices.Select(n => n.DueAtUtc));
        Assert.Equal(new[] { "Voo São Paulo → Lisboa amanhã às 8h40.", "Hora de ir: voo São Paulo → Lisboa às 8h40.", "Saída do Hotel Aurora até 11h." }, notices.Select(n => n.Text));
        Assert.Equal(new[] { false, true, false }, notices.Select(n => n.Urgent));
        Assert.Equal("America/Sao_Paulo", notices[0].TimeZoneId); Assert.Equal("Europe/Lisbon", notices[2].TimeZoneId);
        var shown = Saved(await f.Service.ShowAsync("Lisboa", default));
        Assert.Contains("e-mail de airline.example, 28/12", shown); Assert.Contains("https://mail.google.com/mail/#all/thread-m1", shown);
        Assert.Contains("\"code\":\"H-77821\"", shown);
        Assert.Contains("em Sao Paulo", shown); Assert.Contains("em Lisbon", shown); // the time comes with its city, so a wrong zone is noticed
        Assert.Equal("reservas@airline.example", (await f.Db.TripItems.SingleAsync(i => i.Kind == "flight")).MailSender); // the address only, never the subject or body
    }

    [Fact]
    public async Task OutboundAndReturnWithTheSameCodeAreTwoItemsAndTheSameBookingAgainUpdatesInsteadOfDuplicating()
    {
        using var f = new Fx();
        var back = new TripItemArgs(Kind: "flight", Title: "Lisboa → São Paulo", Code: "ABC123", Start: "2027-01-13T18:05", StartZone: "Europe/Lisbon", StartQuote: "Partida: quarta-feira, 13 de janeiro de 2027, 18h05", EmailId: "m3");
        await f.Service.SaveAsync("Lisboa", [Fx.Flight(), back], default);
        Assert.Equal(2, await f.Db.TripItems.CountAsync());
        var again = Saved(await f.Service.SaveAsync("Lisboa", [Fx.Flight() with { Details = "Voo 123" }], default));
        Assert.Contains("\"created\":false", again); Assert.Equal(2, await f.Db.TripItems.CountAsync());
        Assert.Equal("Voo 123", (await f.Db.TripItems.SingleAsync(i => i.Title == "São Paulo → Lisboa")).Details);
        Assert.Equal(4, await f.Db.Reminders.CountAsync()); // eve and go for each leg, none duplicated
    }

    [Fact]
    public async Task AHourCodeOrAddressNotInTheMailIsRefusedAndNothingIsSavedOrScheduled()
    {
        using var f = new Fx();
        var result = Saved(await f.Service.SaveAsync("Lisboa", [Fx.Flight(start: "2027-01-10T09:40", quote: "Partida: domingo, 10 de janeiro de 2027, 9h40"),
            Fx.Flight(code: "ZZZ999"), Fx.Flight(mail: "nope")], default));
        Assert.Equal(3, result.Split("\"saved\":false").Length - 1);
        Assert.Equal(0, await f.Db.TripItems.CountAsync()); Assert.Equal(0, await f.Db.Reminders.CountAsync());
        Assert.Contains("Gmail", result);
    }

    [Fact]
    public async Task SayingTheCorrectionMovesTheSameNoticeAndMarksTheItemAsHisWord()
    {
        using var f = new Fx();
        await f.Service.SaveAsync("Lisboa", [Fx.Flight()], default);
        var item = await f.Db.TripItems.SingleAsync(); var go = await f.Db.Reminders.SingleAsync(r => r.Urgent);
        Assert.False(item.OwnerEdited);
        await f.Service.SaveAsync(null, [new(ItemId: item.Id, LeadMinutes: 240)], default);
        f.Db.ChangeTracker.Clear();
        var moved = await f.Db.Reminders.SingleAsync(r => r.Id == go.Id);
        Assert.Equal(DateTimeOffset.Parse("2027-01-10T07:40:00Z"), moved.DueAtUtc);
        Assert.Equal(2, await f.Db.Reminders.CountAsync()); Assert.True((await f.Db.TripItems.SingleAsync()).OwnerEdited);
    }

    [Fact]
    public async Task RemovingTheTripCancelsItsOpenNoticesAndDeletesTheItems()
    {
        using var f = new Fx();
        await f.Service.SaveAsync("Lisboa", [Fx.Flight(), Fx.HotelItem()], default);
        Assert.Contains("\"removed\":2", Saved(await f.Service.RemoveAsync([], "Lisboa", default)));
        Assert.Equal(0, await f.Db.TripItems.CountAsync());
        Assert.All(await f.Notices(), r => Assert.False(r.IsOpen)); Assert.Equal(3, await f.Db.Reminders.CountAsync());
    }

    [Fact]
    public async Task AfterTheDepartureTheServerClosesTheNoticesSoNoneStaysOpen()
    {
        using var f = new Fx();
        await f.Service.SaveAsync("Lisboa", [Fx.Flight(), Fx.HotelItem()], default);
        f.Clock.Set("2027-01-09T21:30:00Z"); await f.Store.CloseDueNoticesAsync(default); // the evening notice was due, the departure is not near
        Assert.Equal(3, (await f.Notices()).Count(r => r.IsOpen));
        f.Clock.Set("2027-01-10T08:40:00Z"); await f.Store.CloseDueNoticesAsync(default); // the go notice is due: the evening one loses its meaning
        Assert.Equal(new[] { "Hora de ir: voo São Paulo → Lisboa às 8h40.", "Saída do Hotel Aurora até 11h." }, (await f.Notices()).Where(r => r.IsOpen).Select(r => r.Text));
        f.Clock.Set("2027-01-10T11:40:00Z"); await f.Store.CloseDueNoticesAsync(default); // the plane left
        Assert.Equal("Saída do Hotel Aurora até 11h.", Assert.Single((await f.Notices()).Where(r => r.IsOpen)).Text);
        Assert.Null((await f.Db.TripItems.SingleAsync(i => i.Kind == "flight")).NoticesJson);
        f.Clock.Set("2027-01-13T11:00:00Z"); await f.Store.CloseDueNoticesAsync(default);
        Assert.DoesNotContain(await f.Notices(), r => r.IsOpen); Assert.All(await f.Db.TripItems.ToListAsync(), i => Assert.Null(i.CloseNoticesAt));
    }

    [Fact]
    public async Task ANoticeHeAnsweredDoesNotComeBackUnlessTheMomentChanges()
    {
        using var f = new Fx();
        await f.Service.SaveAsync("Lisboa", [Fx.Flight()], default);
        var item = await f.Db.TripItems.SingleAsync(); var eve = await f.Db.Reminders.SingleAsync(r => !r.Urgent);
        eve.Done(f.Clock.GetUtcNow()); await f.Db.SaveChangesAsync();
        await f.Service.SaveAsync(null, [new(ItemId: item.Id, Place: "Terminal 3")], default);
        Assert.Equal(2, await f.Db.Reminders.CountAsync()); // nothing new: the moment did not change
        await f.Service.SaveAsync(null, [new(ItemId: item.Id, Start: "2027-01-11T08:40", StartZone: "America/Sao_Paulo")], default);
        var open = (await f.Notices()).Where(r => r.IsOpen).ToList();
        Assert.Equal(3, await f.Db.Reminders.CountAsync()); Assert.Equal(2, open.Count);
        Assert.Contains(open, r => r.DueAtUtc == DateTimeOffset.Parse("2027-01-10T21:00:00Z") && r.Text.StartsWith("Voo"));
    }

    [Fact]
    public async Task WithoutADeviceTheItemIsStillSavedAndTheAnswerSaysThereWillBeNoNotice()
    {
        using var f = new Fx(device: false);
        var result = Saved(await f.Service.SaveAsync("Lisboa", [Fx.Flight()], default));
        Assert.Equal(1, await f.Db.TripItems.CountAsync()); Assert.Equal(0, await f.Db.Reminders.CountAsync());
        Assert.Contains("sem aviso", result);
    }

    [Fact]
    public async Task TenSimilarItemsWithOneAlreadySavedKeepOneRowEachAndAnotherLegTheSameDayIsNotTakenForTheSame()
    {
        using var f = new Fx();
        await f.Service.SaveAsync("Lisboa", [Fx.Flight() with { EmailId = null, StartQuote = null, EndQuote = null, Code = "XY77" }], default);
        var days = Enumerable.Range(10, 10).Select(d => new TripItemArgs(Kind: "flight", Title: "Lisboa → Porto", Code: "XY77", Start: $"2027-01-{d}T09:00", StartZone: "Europe/Lisbon")).ToList();
        var result = Saved(await f.Service.SaveAsync("Lisboa", days, default));
        Assert.Equal(10, result.Split("\"saved\":true").Length - 1);
        Assert.Equal(11, await f.Db.TripItems.CountAsync()); // the Jan 10 one is another leg (other title and hour), not a correction of the stored one
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.SaveAsync("Lisboa", [.. days, .. days[..1]], default));
    }

    [Theory]
    [InlineData("10 de janeiro de 2026, 8h40")]
    [InlineData("2026-01-10 08:40")]
    [InlineData("10/01/2026 08:40")]
    public void AYearWrittenInTheQuoteThatIsNotTheYearOfTheMomentIsRefused(string quote) =>
        Assert.Throws<ArgumentException>(() => TripMailCheck.Verify(quote, null, null, null, "2027-01-10T08:40", quote, null, null));

    [Fact]
    public async Task AConnectionTheSameDayWithTheSameCodeIsASecondItemButTheSameLegAgainUpdates()
    {
        using var f = new Fx();
        var leg2 = Fx.Flight(mail: null, code: "ABC123") with { Title = "Lisboa → Porto", Start = "2027-01-10T23:30", StartZone = "Europe/Lisbon", End = null, EndZone = null };
        await f.Service.SaveAsync("Lisboa", [Fx.Flight(), leg2], default);
        Assert.Equal(2, await f.Db.TripItems.CountAsync());
        await f.Service.SaveAsync("Lisboa", [leg2 with { Code = "abc123", Details = "Voo 9" }], default);
        Assert.Equal(2, await f.Db.TripItems.CountAsync()); // same leg, code in another case
    }

    [Fact]
    public async Task AnOlderMailCannotUndoTheNewerMailAlreadySavedOnTheItem()
    {
        using var f = new Fx();
        f.Mail.Add("new", "Companhia <reservas@airline.example>", "Reserva", Airline, "2026-12-30T10:00:00Z");
        f.Mail.Add("old", "Companhia <reservas@airline.example>", "Reserva", Airline, "2026-12-01T10:00:00Z");
        await f.Service.SaveAsync("Lisboa", [Fx.Flight(mail: "new")], default);
        var result = Saved(await f.Service.SaveAsync("Lisboa", [Fx.Flight(mail: "old") with { Details = "Voo 123" }], default));
        Assert.Contains("saved\":false", result);
    }

    [Fact]
    public async Task TheToolsRefuseUnknownFieldsAndRunEndToEnd()
    {
        using var f = new Fx();
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "monta minha viagem");
        var bad = await new TripSaveTool(f.Service).ExecuteAsync(Json(new { trip = "Lisboa", items = new[] { new { kind = "flight", title = "x", passport = "123" } } }), context);
        Assert.False(bad.Success);
        var ok = await new TripSaveTool(f.Service).ExecuteAsync(Json(new { trip = "Lisboa", items = new[] { new { kind = "flight", title = "São Paulo → Lisboa", start = "2027-01-10T08:40", startZone = "America/Sao_Paulo", code = "ABC123", emailId = "m1", startQuote = "Partida: domingo, 10 de janeiro de 2027, 8h40" } } }), context);
        Assert.True(ok.Success, ok.Content); Assert.Contains("\"saved\":true", ok.Content);
        var show = await new TripShowTool(f.Service).ExecuteAsync(Json(new { }), context);
        Assert.Contains("São Paulo → Lisboa", show.Content);
        var id = (await f.Db.TripItems.SingleAsync()).Id;
        var gone = await new TripRemoveTool(f.Service).ExecuteAsync(Json(new { itemIds = new[] { id } }), context);
        Assert.Contains("\"removed\":1", gone.Content);
        Assert.False((await new TripRemoveTool(f.Service).ExecuteAsync(Json(new { }), context)).Success);
    }

    [Fact]
    public void TheTimeIsSaidTogetherWithTheCityOfItsZone()
    {
        Assert.Equal("10/01 às 08:40 em Sao Paulo", TripService.Say("2027-01-10T08:40", "America/Sao_Paulo"));
        Assert.Equal("13/01 em Lisbon", TripService.Say("2027-01-13", "Europe/Lisbon"));
        Assert.Equal("10/01 às 08:40", TripService.Say("2027-01-10T08:40", null)); Assert.Null(TripService.Say(null, "UTC"));
    }

    [Fact]
    public void ThePromptHasTheShortTripParagraphAndTheToolsAreRegistered()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "backend/src/Aegis.Api/Prompts/aegis_identity.md"))) dir = dir.Parent;
        var prompt = File.ReadAllText(Path.Combine(dir!.FullName, "backend/src/Aegis.Api/Prompts/aegis_identity.md"));
        Assert.Contains("Viagem: para montar, busque os e-mails de reserva", prompt);
        Assert.Contains("`trip_save`", prompt); Assert.Contains("Não fale códigos.", prompt);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Aegis.Application.DependencyInjection.AddApplication(services);
        var names = services.Where(s => s.ServiceType == typeof(IAegisTool)).Select(s => s.ImplementationType?.Name).ToList();
        Assert.Contains("TripSaveTool", names); Assert.Contains("TripShowTool", names); Assert.Contains("TripRemoveTool", names);
    }
}

// Real PostgreSQL (disposable schema): the migration, the row lock on the notices and the single transaction.
public sealed class TripPostgresTests
{
    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_REMINDER_TEST_DATABASE") + ";Search Path=" + schema,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    [ReminderPostgresTests.PostgresFact]
    public async Task MigrationCreatesTheTableAndASaveIsOneTransactionWithItsNotices()
    {
        var schema = "trips_" + Guid.NewGuid().ToString("N"); var clock = new FixedClock();
        await using var db = CreateDb(schema);
        try
        {
            await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\""); await db.Database.MigrateAsync();
            var node = new AegisNode(Guid.NewGuid(), "fixture", NodePlatform.Windows, "0.7.0-unstable.11", 1, clock.GetUtcNow());
            db.Nodes.Add(node); db.NodeCapabilities.Add(new(node.Id, "notification.show", 1)); await db.SaveChangesAsync();
            var store = new TripStore(db, new ReminderStore(db), clock);
            var fields = new TripFields("Lisboa", "flight", "São Paulo → Lisboa", null, "ABC123", null, "2027-01-10T08:40", "America/Sao_Paulo", null, null, null, null);
            var saved = await store.SaveAsync(null, fields, null, null, false, default);
            Assert.Equal(2, saved.OpenNotices);
            // Correcting moves the SAME notice, through the FOR UPDATE read.
            await using var second = CreateDb(schema);
            var again = await new TripStore(second, new ReminderStore(second), clock).SaveAsync(saved.Item.Id, new(null, null, null, null, null, null, null, null, null, null, 240, null), null, null, false, default);
            Assert.Equal(2, again.OpenNotices);
            await using var check = CreateDb(schema);
            Assert.Equal(DateTimeOffset.Parse("2027-01-10T07:40:00Z"), (await check.Reminders.SingleAsync(r => r.Urgent)).DueAtUtc);
            Assert.Equal(2, await check.Reminders.CountAsync());
            // A database failure in the middle (NUL is not valid text in PostgreSQL) leaves no item and no notice behind.
            await using var broken = CreateDb(schema);
            await Assert.ThrowsAnyAsync<Exception>(() => new TripStore(broken, new ReminderStore(broken), clock).SaveAsync(null, fields with { Trip = "Li\0sboa", Code = "ZZ9", Start = "2027-02-10T08:40" }, null, null, false, default));
            await using var after = CreateDb(schema);
            Assert.Equal(1, await after.TripItems.CountAsync()); Assert.Equal(2, await after.Reminders.CountAsync());
            clock.Set("2027-01-10T11:40:00Z");
            await using var worker = CreateDb(schema);
            await new TripStore(worker, new ReminderStore(worker), clock).CloseDueNoticesAsync(default);
            Assert.DoesNotContain(await worker.Reminders.ToListAsync(), r => r.IsOpen);
            // Not pg_indexes: it opens every index of the database, and the other tests drop theirs meanwhile.
            Assert.Equal(1, await worker.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_index WHERE indexrelid = to_regclass({0}) AND indpred IS NOT NULL",
                "\"" + schema + "\".\"IX_trip_items_CloseNoticesAt\"").SingleAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }
    private sealed class FixedClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.Parse("2027-01-02T12:00:00Z");
        public override DateTimeOffset GetUtcNow() => now;
        public void Set(string utc) => now = DateTimeOffset.Parse(utc);
    }
}
