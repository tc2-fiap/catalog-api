using FiapGames.Catalog.Api.Domain;

namespace FiapGames.Catalog.Api.Application.Abstractions;

public interface IReviewRepository
{
    /// <summary>Creates the (game, user) review or overwrites its rating, comment and purchase flag atomically.</summary>
    Task<GameReview> UpsertAsync(Guid gameId, Guid userId, int rating, string? comment, bool? purchased, CancellationToken cancellationToken = default);

    Task<GameReview?> GetByUserAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);

    Task<GameReview?> GetByIdAsync(Guid gameId, Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>One window of a game's reviews, newest first, plus how many match in total.</summary>
    /// <param name="includeRemoved">false for the public list (visible reviews only); true for admins.</param>
    /// <param name="excludeUserId">The viewer's own review, which the service puts first on its own.</param>
    Task<(IReadOnlyList<GameReview> Items, long Total)> GetPageByGameAsync(Guid gameId, int skip, int take, bool includeRemoved, Guid? excludeUserId, CancellationToken cancellationToken = default);

    /// <summary>Count and mean of the <b>visible</b> reviews of one game.</summary>
    Task<(long Count, double Average)> GetStatsAsync(Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>Count and mean of the visible reviews of every game that has any (for the startup reconciliation).</summary>
    Task<IReadOnlyDictionary<Guid, (long Count, double Average)>> GetAllStatsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the "bought it" tag to true on the user's review of the game, if there is one and it is not already true
    /// (it was false, or unknown). A removed review keeps its record but gets the tag too. Returns whether anything changed.
    /// </summary>
    Task<bool> MarkPurchasedAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);

    /// <returns>true when a review existed and was removed.</returns>
    Task<bool> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Marks the review removed with its moderation record. Returns the updated review, or null if it does not exist.</summary>
    Task<GameReview?> ModerateAsync(Guid gameId, Guid reviewId, ReviewModeration moderation, CancellationToken cancellationToken = default);

    /// <summary>Makes a removed review visible again and clears its moderation record. Null if it does not exist.</summary>
    Task<GameReview?> RestoreAsync(Guid gameId, Guid reviewId, CancellationToken cancellationToken = default);
}
