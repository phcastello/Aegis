namespace Aegis.Application.Finance;

public sealed class NubankOptions
{
    public const string SectionName = "AegisNubank";

    // Desligado por padrão: o módulo não faz nenhuma chamada enquanto o proprietário não ligar.
    public bool Enabled { get; set; } = false;

    public string Endpoint { get; set; } = "https://mcp.nubank.com.br/mcp";

    // Só leitura. agent:write:payment fica fora até a fase de pagamentos.
    // Nomes de escopo ainda não confirmados pelo Nubank (ver docs/propostas/nubank-mcp.md).
    public string[] Scopes { get; set; } = ["agent:read"];
}
