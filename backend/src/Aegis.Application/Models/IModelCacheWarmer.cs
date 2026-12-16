namespace Aegis.Application.Models;

/// <summary>Writes the provider's prompt cache for a request's shared prefix without generating an answer.</summary>
public interface IModelCacheWarmer
{
    Task WarmAsync(ModelToolRequest request, CancellationToken cancellationToken);
}
