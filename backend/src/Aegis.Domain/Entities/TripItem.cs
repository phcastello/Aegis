// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

// One flight, ride, stay or booking of a trip. Times are the wall clock of the place plus that place's zone, so the notice never depends on where the phone is.
public sealed class TripItem : AuditableEntity
{
    private TripItem() { }
    public TripItem(DateTimeOffset now) => InitializeAudit(now);
    public void Stamp(DateTimeOffset now) => Touch(now);
    public string Trip { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Place { get; set; }
    public string? Code { get; set; }
    public string? Details { get; set; }
    // "2027-01-07T15:00", or only "2027-01-07" when the hour is unknown.
    public string? StartsLocal { get; set; }
    public string? EndsLocal { get; set; }
    public string? StartZone { get; set; }
    public string? EndZone { get; set; }
    public int LeadMinutes { get; set; }
    public bool Cancelled { get; set; }
    public string? Check { get; set; }
    public bool OwnerEdited { get; set; }
    public string? MailId { get; set; }
    public string? MailThread { get; set; }
    public string? MailSender { get; set; }
    public DateTimeOffset? MailAt { get; set; }
    // Columns for the later e-mail change tracking; written by nothing in this delivery.
    public string? PendingMailId { get; set; }
    public DateTimeOffset? PendingMailAt { get; set; }
    public string? LastNotice { get; set; }
    // [{"id":"<reminder>","kind":"eve|go|out","until":"<utc>","due":"<utc>"}]
    public string? NoticesJson { get; set; }
    public DateTimeOffset? CloseNoticesAt { get; set; }
}
