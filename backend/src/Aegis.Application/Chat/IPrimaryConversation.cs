namespace Aegis.Application.Chat;

public interface IPrimaryConversation
{
    Task<Guid> GetOrCreateAsync(CancellationToken cancellationToken);
}
