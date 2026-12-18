using System.Text.Json;

namespace Aegis.Application.Finance;

// Sem dependências de rede por construção: não recebe HttpClient nem endpoint.
public sealed class NotConfiguredNubankClient : INubankClient
{
    public Task<NubankConnectionStatus> GetConnectionStatusAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new NubankConnectionStatus(false, null, null));

    public Task<JsonElement> GetAccountBalanceAsync(CancellationToken cancellationToken = default)
        => Task.FromException<JsonElement>(new NubankNotConnectedException());

    public Task<JsonElement> GetStatementAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => Task.FromException<JsonElement>(new NubankNotConnectedException());

    public Task<JsonElement> GetCardBillAsync(CancellationToken cancellationToken = default)
        => Task.FromException<JsonElement>(new NubankNotConnectedException());
}
