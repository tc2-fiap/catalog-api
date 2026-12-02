using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;

namespace FiapGames.Catalog.Api.Application.Abstractions;

public interface IReviewService
{
    /// <summary>Creates or edits the caller's review. Saving is synchronous; the game's average is recomputed afterwards by an event.</summary>
    Task<Result<ReviewResponse>> UpsertAsync(Guid gameId, Guid userId, UpsertReviewRequest request, string? accessToken = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The reviews of a game, newest first (admins also get the removed ones). The viewer's own review, if they wrote one,
    /// comes first on page 1, even if an admin removed it, so the author can see why. There is no separate "mine" read.
    /// </summary>
    Task<Result<PagedResult<ReviewResponse>>> GetPagedAsync(Guid gameId, PagedRequest request, ReviewViewer viewer, CancellationToken cancellationToken = default);

    /// <summary>
    /// The caller's own review of the game, including one an admin removed (so its author can read why). The web app does not
    /// need it, since the list already leads with the viewer's own review, but it is a cheap way for any client to ask.
    /// </summary>
    Task<Result<ReviewResponse>> GetMineAsync(Guid gameId, ReviewViewer viewer, CancellationToken cancellationToken = default);

    Task<Result<ReviewSummaryResponse>> GetSummaryAsync(Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>The caller deletes their own review. A review removed by moderation cannot be deleted (and so re-written) by its author.</summary>
    Task<Result> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>An admin takes another user's review down, with a criterion and a mandatory reason.</summary>
    Task<Result<ReviewResponse>> ModerateAsync(Guid gameId, Guid reviewId, Guid moderatorId, ModerateReviewRequest request, ReviewViewer viewer, CancellationToken cancellationToken = default);

    Task<Result<ReviewResponse>> RestoreAsync(Guid gameId, Guid reviewId, ReviewViewer viewer, CancellationToken cancellationToken = default);
}
