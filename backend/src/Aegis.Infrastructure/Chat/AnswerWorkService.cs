// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Turns;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aegis.Infrastructure.Chat;

/// <summary>Adds background research (a database entity that survives restarts) to the answer work and runs the announcer.</summary>
public sealed class AnswerWorkService(AnswerWorkTracker tracker, IAnswerWorkSink sink, IServiceScopeFactory scopes) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try { await TickAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { /* the next tick retries; a missed notice never blocks an answer */ }
        }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AegisDbContext>();
        var jobs = await db.ResearchJobs.AsNoTracking().Where(j => (j.State == ResearchJob.Queued || j.State == ResearchJob.Running) &&
            db.Conversations.Any(c => c.Id == j.ConversationId && c.DeletedAt == null)).ToListAsync(ct);
        var items = jobs.Select(j => new AnswerWorkItem(j.Id, j.ConversationId, AnswerWorkTracker.Researching, j.CreatedAt,
            (j.DeadlineAt ?? j.CreatedAt.AddMinutes(30)) + AnswerWorkTracker.Margin)).ToList();
        await tracker.TickAsync(items, async id =>
        {
            var state = await db.ResearchJobs.AsNoTracking().Where(j => j.Id == id).Select(j => j.State).SingleOrDefaultAsync(ct);
            return state == ResearchJob.Completed ? AnswerWorkEnd.Done : state == ResearchJob.Failed ? AnswerWorkEnd.Failed : AnswerWorkEnd.Stopped;
        }, sink, ct);
    }
}
