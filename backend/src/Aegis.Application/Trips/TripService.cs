// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Aegis.Application.Email;
using Aegis.Application.Runtime;

namespace Aegis.Application.Trips;

public sealed record TripItemArgs(Guid? ItemId = null, string? Kind = null, string? Title = null, string? Place = null, string? Code = null,
    string? Details = null, string? Start = null, string? StartZone = null, string? StartQuote = null, string? End = null, string? EndZone = null,
    string? EndQuote = null, int? LeadMinutes = null, string? EmailId = null, bool? Cancelled = null, string? AttachmentId = null);

public sealed class TripService(ITripStore store, IEmailService email, IEmailAttachmentReader attachments)
{
    public async Task<object> SaveAsync(string? trip, IReadOnlyList<TripItemArgs> items, CancellationToken ct)
    {
        if (items.Count is < 1 or > 10) throw new ArgumentException("Envie de 1 a 10 itens por chamada.");
        var results = new List<object>(); var mails = new Dictionary<string, EmailContentData>(); var noDevice = false; string? savedTrip = null;
        foreach (var a in items)
        {
            try
            {
                TripSource? source = null; string? check = null;
                if (a.AttachmentId is not null && a.EmailId is null) throw new ArgumentException("attachmentId pede o emailId do e-mail que tem o anexo.");
                if (a.EmailId is not null)
                {
                    if (!mails.TryGetValue(a.EmailId, out var mail)) mails[a.EmailId] = mail = await email.ReadEmailAsync(a.EmailId, EmailBodyReadPurpose.Full, ct);
                    var text = mail.Subject + "\n" + mail.BodyText;
                    if (a.AttachmentId is not null) text += "\n" + await attachments.ReadPdfTextAsync(a.EmailId, a.AttachmentId, ct);
                    check = TripMailCheck.Verify(text, a.Code, a.Place, a.Details, a.Start, a.StartQuote, a.End, a.EndQuote);
                    source = new(mail.Id, mail.ThreadId, Address(mail.From), mail.ReceivedAt);
                }
                var fields = new TripFields(trip, a.Kind, a.Title, a.Place, a.Code, a.Details, a.Start, a.StartZone, a.End, a.EndZone, a.LeadMinutes, a.Cancelled);
                var saved = await store.SaveAsync(a.ItemId, fields, source, check, a.Start is not null || a.End is not null, ct);
                noDevice |= saved.NoDevice; savedTrip = saved.Item.Trip;
                results.Add(new { itemId = saved.Item.Id, saved = true, created = saved.Created, notices = saved.OpenNotices });
            }
            catch (Exception e) when (e is ArgumentException or EmailNotConnectedException or EmailConnectionException or EmailProviderException)
            {
                var message = e is ArgumentException ? e.Message : "Não consegui ler o e-mail agora (Gmail desconectado ou indisponível).";
                results.Add(new { itemId = a.ItemId, saved = false, error = message });
            }
        }
        var missing = savedTrip is null ? Array.Empty<string>() : TripRules.Missing(await store.ListAsync(savedTrip, ct));
        return new { results, missing, warning = noDevice ? "Nenhum aparelho recebe avisos: itens guardados, mas sem aviso na hora." : null };
    }

    public async Task<object> ShowAsync(string? trip, CancellationToken ct, int take = 20)
    {
        var items = (await store.ListAsync(trip, ct)).OrderBy(i => i.StartsLocal ?? "~", StringComparer.Ordinal).ToList();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(RuntimeContextProvider.ReferenceTimeZoneId);
        return new
        {
            items = items.Take(take).Select(i => new
            {
                itemId = i.Id, trip = i.Trip, kind = i.Kind, title = i.Title, place = i.Place, code = i.Code, details = i.Details,
                start = i.StartsLocal, startZone = i.StartZone, end = i.EndsLocal, endZone = i.EndZone, startSay = Say(i.StartsLocal, i.StartZone), endSay = Say(i.EndsLocal, i.EndZone), cancelled = i.Cancelled, check = i.Check,
                origin = i.MailId is null ? "você disse" : $"e-mail de {Domain(i.MailSender)}" + (i.MailAt is { } at ? $", {TimeZoneInfo.ConvertTime(at, zone).Day:00}/{TimeZoneInfo.ConvertTime(at, zone).Month:00}" : ""),
                link = i.MailThread is null ? null : GmailLinks.ThreadUrl(i.MailThread)
            }),
            hasMore = items.Count > take,
            missing = TripRules.Missing(items)
        };
    }

    // The time as she should say it: always with the city (from the zone id), so a wrong zone is noticed. The stored value is the place's own local time.
    public static string? Say(string? local, string? zone)
    {
        if (local is null || local.Length < 10) return null;
        var city = zone is null ? null : zone[(zone.LastIndexOf('/') + 1)..].Replace('_', ' ');
        return $"{local[8..10]}/{local[5..7]}" + (local.Length >= 16 ? $" às {local[11..16]}" : "") + (city is null ? "" : $" em {city}");
    }

    public async Task<object> RemoveAsync(IReadOnlyList<Guid> itemIds, string? trip, CancellationToken ct) => new { removed = await store.RemoveAsync(itemIds, trip, ct) };

    private static string Address(string? from) { var m = Regex.Match(from ?? "", @"<([^>]+)>"); return (m.Success ? m.Groups[1].Value : from ?? "").Trim().ToLowerInvariant(); }
    private static string Domain(string? sender) => sender is not null && sender.Contains('@') ? sender[(sender.LastIndexOf('@') + 1)..] : "origem desconhecida";
}
