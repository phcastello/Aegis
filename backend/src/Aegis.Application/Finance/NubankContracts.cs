using System.Text.Json;

namespace Aegis.Application.Finance;

public sealed record NubankConnectionStatus(bool IsConnected, string? Scopes, DateTimeOffset? ConnectedAt);

public sealed class NubankNotConnectedException : InvalidOperationException
{
    public NubankNotConnectedException()
        : base("Nubank is not connected.")
    {
    }
}

/// <summary>
/// Leituras planejadas sobre o MCP do Nubank. O formato das respostas (JsonElement) só será
/// definido depois de conhecer as ferramentas reais (tools/list), que ainda não foram vistas.
/// </summary>
public interface INubankClient
{
    /// <summary>Estado da conexão local. Não chama o Nubank.</summary>
    Task<NubankConnectionStatus> GetConnectionStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Saldo da conta. Lança <see cref="NubankNotConnectedException"/> sem conexão.</summary>
    Task<JsonElement> GetAccountBalanceAsync(CancellationToken cancellationToken = default);

    /// <summary>Extrato entre duas datas. Lança <see cref="NubankNotConnectedException"/> sem conexão.</summary>
    Task<JsonElement> GetStatementAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>Fatura atual do cartão. Lança <see cref="NubankNotConnectedException"/> sem conexão.</summary>
    Task<JsonElement> GetCardBillAsync(CancellationToken cancellationToken = default);
}
