// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Diagnostics;
using Aegis.Application.Chat;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Aegis.Infrastructure.Chat;

/// <summary>Word search over the stored messages. No copy of the text, no index: the forgotten, edited-away and deleted stay out.</summary>
public sealed class ConversationSearch(AegisDbContext db, ILogger<ConversationSearch> logger, TimeSpan? timeLimit = null) : IConversationSearch
{
    private const int PerConversation = 3;
    private readonly TimeSpan limitTime = timeLimit ?? TimeSpan.FromSeconds(3);

    public sealed class Row
    {
        public Guid ConversationId { get; set; }
        public Guid? MessageId { get; set; }
        public string? Title { get; set; }
        public bool IsPrimary { get; set; }
        public string? Role { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string Content { get; set; } = "";
    }

    public async Task<ConversationSearchResult> SearchAsync(IReadOnlyList<string> terms, bool all, int limit, Guid? excludeMessageId, CancellationToken cancellationToken = default)
    {
        terms = ConversationSearchText.Terms(terms);
        if (terms.Count == 0) return new([], false);
        limit = Math.Clamp(limit, 1, 30);
        var watch = Stopwatch.StartNew();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(limitTime);
        List<Row> titles, messages;
        try
        {
            titles = await db.Database.SqlQueryRaw<Row>(TitleSql(terms.Count, all), Parameters(terms, excludeMessageId, limit + 1)).ToListAsync(timer.Token);
            messages = await db.Database.SqlQueryRaw<Row>(MessageSql(terms.Count, all, excludeMessageId is not null), Parameters(terms, excludeMessageId, limit + 1)).ToListAsync(timer.Token);
        }
        catch (Exception) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("conversation_search timed out after {Ms} ms", watch.ElapsedMilliseconds);
            throw new ConversationSearchTimeoutException();
        }
        // shortcut: full scan of one owner's messages, add a trigram index if searches pass 1 s
        var hits = titles.Select(r => Hit(r, r.Title ?? "", terms)).Concat(messages.Select(r => Hit(r, r.Content, terms))).ToList();
        logger.LogInformation("conversation_search took {Ms} ms, read {Read} messages, found {Found}", watch.ElapsedMilliseconds, messages.Count, hits.Count);
        return new(hits.Take(limit).ToList(), hits.Count > limit);
    }

    private static ConversationSearchHit Hit(Row r, string text, IReadOnlyList<string> terms)
    {
        var (snippet, marks) = ConversationSearchText.Snippet(text, terms);
        return new(r.ConversationId, r.MessageId, r.Title ?? "", r.IsPrimary, r.Role, r.CreatedAt, snippet, marks);
    }

    private static object[] Parameters(IReadOnlyList<string> terms, Guid? exclude, int limit)
    {
        var parameters = new List<object>
        {
            new NpgsqlParameter("lim", limit),
        };
        if (exclude is not null) parameters.Add(new NpgsqlParameter("excl", exclude.Value));
        for (var i = 0; i < terms.Count; i++) parameters.Add(new NpgsqlParameter("p" + i, ConversationSearchText.Pattern(terms[i])));
        return parameters.ToArray();
    }

    private const string TitleText = "coalesce(c.\"Title\", '')";

    private static string Matched(int count, string text) => string.Join(" + ", Enumerable.Range(0, count).Select(i => $"({text} ~ @p{i})::int"));

    private static string Filter(int count, bool all, string text) => all ? $"{Matched(count, text)} = {count}" : $"{Matched(count, text)} >= 1";

    private static string TitleSql(int count, bool all) => $"""
        SELECT c."Id" AS "ConversationId", NULL::uuid AS "MessageId", c."Title", c."IsPrimary", NULL::text AS "Role", c."UpdatedAt" AS "CreatedAt", '' AS "Content"
        FROM conversations c
        WHERE c."DeletedAt" IS NULL AND {Filter(count, all, TitleText)}
        ORDER BY {Matched(count, TitleText)} DESC, c."UpdatedAt" DESC
        LIMIT @lim
        """;

    // OFFSET 0 keeps the planner from repeating the regular expressions in the outer filter and ranking.
    private static string MessageSql(int count, bool all, bool excluding) => $"""
        SELECT "ConversationId", "MessageId", "Title", "IsPrimary", "Role", "CreatedAt", "Content" FROM (
            SELECT *, row_number() OVER (PARTITION BY "ConversationId" ORDER BY hit DESC, "CreatedAt" DESC) AS rn FROM (
                SELECT m."ConversationId", m."Id" AS "MessageId", c."Title", c."IsPrimary", m."Role", m."CreatedAt", m."Content",
                    {Matched(count, "m.\"Content\"")} AS hit
                FROM chat_messages m
                JOIN conversations c ON c."Id" = m."ConversationId"
                WHERE c."DeletedAt" IS NULL AND m."SupersededAt" IS NULL AND m."Role" IN ('user', 'assistant')
                  AND NOT EXISTS (SELECT 1 FROM memory_context_exclusions e WHERE e."MessageId" = m."Id")
                  {(excluding ? "AND m.\"Id\" <> @excl" : "")}
                  AND NOT (m."Role" = 'user' AND coalesce(m."MetadataJson"::text, '') LIKE '%conversation_search%')
                  AND NOT (m."Role" = 'assistant' AND position('aegis-message:' in m."Content") > 0)
                OFFSET 0
            ) t WHERE {(all ? $"hit = {count}" : "hit >= 1")}
        ) s
        WHERE rn <= {PerConversation}
        ORDER BY hit DESC, "CreatedAt" DESC
        LIMIT @lim
        """;
}
