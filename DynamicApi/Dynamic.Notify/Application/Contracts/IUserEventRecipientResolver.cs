namespace Dynamic.Notify.Application.Contracts;

public interface IUserEventRecipientResolver
{
    Task<IReadOnlyList<string>> GetRecipientsAsync(Guid userId, CancellationToken cancellationToken = default);
}
