// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Reminders;

public sealed class ReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, IOptions<ReminderOptions> options,
    ILogger<ReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using (var reconciliation = scopes.CreateAsyncScope())
                {
                    var services = reconciliation.ServiceProvider;
                    var series = services.GetService<ReminderSeriesStore>();
                    if (series is not null) await series.MaterializePendingAsync(stoppingToken);
                    var reminders = services.GetService<ReminderStore>();
                    if (reminders is not null) await reminders.ReturnDueAsync(clock.GetUtcNow(), stoppingToken);
                    var waits = services.GetService<Aegis.Infrastructure.Places.ReminderPlaceWaits>();
                    if (waits is not null) await waits.StepAsync(stoppingToken);
                    var trips = services.GetService<Aegis.Infrastructure.Trips.TripStore>();
                    if (trips is not null) await trips.CloseDueNoticesAsync(stoppingToken);
                    var withdrawals = services.GetService<ReminderWithdrawalReconciler>();
                    if (withdrawals is not null) await withdrawals.ReconcileAsync(stoppingToken);
                }
                // Bounded batches keep shutdown responsive and scopes small.
                for (var i = 0; i < 20; i++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (!await scope.ServiceProvider.GetRequiredService<ReminderProcessor>().ProcessNextAsync(stoppingToken)) break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                // Never include network exceptions: they can embed subscription endpoints.
                logger.LogWarning("Reminder processing interrupted ({ExceptionType}); persisted leases allow recovery.", exception.GetType().Name);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(options.Value.PollSeconds), clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
