namespace Aegis.Domain.Entities;

public sealed class SentinelSourceState
{
    public Guid SentinelId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? Cursor { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
}
