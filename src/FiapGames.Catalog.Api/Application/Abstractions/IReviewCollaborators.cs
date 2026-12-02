namespace FiapGames.Catalog.Api.Application.Abstractions;

/// <summary>Asks orders-api whether a user has bought a game. Null means "could not be checked" — never an error to the caller.</summary>
public interface IPurchaseChecker
{
    Task<bool?> HasPurchasedAsync(Guid gameId, string? accessToken, CancellationToken cancellationToken = default);
}

/// <summary>Resolves reviewers' display names from users-api, never from the client. Missing ids are simply absent from the result.</summary>
public interface IUserDirectory
{
    Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, string? accessToken, CancellationToken cancellationToken = default);
}

/// <summary>Announces that a game's reviews changed so its derived rating gets recomputed (asynchronously).</summary>
public interface IReviewEventPublisher
{
    Task PublishReviewsChangedAsync(Guid gameId, CancellationToken cancellationToken = default);
}
