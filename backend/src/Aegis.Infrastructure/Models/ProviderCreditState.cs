// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Models;

public sealed record ProviderCreditNotice(string OutOfCredit, string Answering);

/// <summary>Whether the reserve is answering because the main account has no credit. In memory only:
/// after a restart the next call finds out again.</summary>
public sealed class ProviderCreditState(IOptions<AiProviderOptions> options)
{
    private volatile bool outOfCredit;

    public ProviderCreditNotice? Notice =>
        outOfCredit ? new(options.Value.DefaultProvider, options.Value.FallbackProvider!) : null;

    internal void Switched(Exception error)
    {
        if (ProviderFailure.IsOutOfCredit(error)) outOfCredit = true;
    }

    internal void MainAnswered() => outOfCredit = false;
}
