// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Infrastructure.Voice;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AegisTtsDefaultsTests
{
    [Fact]
    public void DefaultBaseUrlIsLoopbackSoNoPrivateAddressShipsInCode()
    {
        var url = new Uri(new AegisTtsOptions().BaseUrl);
        Assert.True(url.IsLoopback, url.Host);
    }
}
