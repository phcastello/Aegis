namespace Aegis.Infrastructure.Reminders;

public sealed class ReminderOptions
{
    public int PollSeconds { get; set; } = 5;
    public string SpokenHomeTimeZoneId { get; set; } = "America/Sao_Paulo";
}
