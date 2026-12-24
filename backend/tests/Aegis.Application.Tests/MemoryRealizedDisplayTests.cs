// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Xunit;

namespace Aegis.Application.Tests;

// Fictional data only. A realized intention must not be shown as planned by the display callers.
public sealed class MemoryRealizedDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static MemoryRecord Intention() => new("Ana vai viajar para o litoral.", null, null, Now,
        new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));

    [Fact]
    public void RealizedIntentionReadsAsDoneWithUnknownDate()
    {
        var line = MemoryClaimRetriever.FormatLine(Intention(), new Dictionary<Guid, string>(), Now, outcome: MemoryClaimEffect.Realizes);

        Assert.Contains("realizado", line);
        Assert.Contains("data do fato desconhecida", line);
        Assert.DoesNotContain("planejado", line);
    }

    [Fact]
    public void UnrealizedIntentionStillReadsAsPlanned()
    {
        var line = MemoryClaimRetriever.FormatLine(Intention(), new Dictionary<Guid, string>(), Now);

        Assert.Contains("planejado", line);
        Assert.DoesNotContain("realizado", line);
    }
}
