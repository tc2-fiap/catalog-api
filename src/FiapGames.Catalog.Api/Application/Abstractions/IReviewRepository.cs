using FiapGames.Catalog.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Catalog.Api.Application.Abstractions;

public interface IReviewRepository
{
    /// <summary>Creates the (game, user) review or overwrites its rating/comment atomically.</summary>
    Task<GameReview> UpsertAsync(Guid gameId, Guid userId, int rating, string? comment, CancellationToken cancellationToken = default);

    Task<PagedResult<GameReview>> GetPagedByGameAsync(Guid gameId, PagedRequest request, CancellationToken cancellationToken = default);

    Task<(long Count, double Average)> GetStatsAsync(Guid gameId, CancellationToken cancellationToken = default);

    /// <returns>true when a review existed and was removed.</returns>
    Task<bool> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);
}
