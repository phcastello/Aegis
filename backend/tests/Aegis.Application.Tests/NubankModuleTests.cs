using Aegis.Application.Finance;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class NubankModuleTests
{
    [Fact]
    public void Module_is_disabled_by_default_and_requests_read_scope_only()
    {
        var options = new NubankOptions();

        Assert.False(options.Enabled);
        Assert.Equal(new[] { "agent:read" }, options.Scopes);
    }

    [Fact]
    public async Task NotConfigured_client_reports_not_connected_and_refuses_reads_without_network()
    {
        // Sem parâmetros no construtor: não há HttpClient que possa sair para a rede.
        Assert.Empty(typeof(NotConfiguredNubankClient).GetConstructors().Where(c => c.GetParameters().Length > 0));

        INubankClient client = new NotConfiguredNubankClient();

        var status = await client.GetConnectionStatusAsync();
        Assert.False(status.IsConnected);
        await Assert.ThrowsAsync<NubankNotConnectedException>(() => client.GetAccountBalanceAsync());
        await Assert.ThrowsAsync<NubankNotConnectedException>(() => client.GetCardBillAsync());
    }
}
