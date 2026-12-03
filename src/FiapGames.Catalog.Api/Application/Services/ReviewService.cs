using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;
using Microsoft.Extensions.Logging;

namespace FiapGames.Catalog.Api.Application.Services;

public sealed class ReviewService : IReviewService
{
    /// <summary>Shown when users-api could not give a reviewer's name.</summary>
    public const string UnknownAuthor = "Jogador";

    private static readonly TimeSpan SummaryTtl = TimeSpan.FromMinutes(5);

    private readonly IReviewRepository _reviews;
    private readonly IGameRepository _games;
    private readonly ICacheService _cache;
    private readonly IPurchaseChecker _purchases;
    private readonly IUserDirectory _users;
    private readonly IReviewEventPublisher _events;
    private readonly IBusinessMetrics _metrics;
    private readonly ILogger<ReviewService> _logger;

    public ReviewService(
        IReviewRepository reviews,
        IGameRepository games,
        ICacheService cache,
        IPurchaseChecker purchases,
        IUserDirectory users,
        IReviewEventPublisher events,
        IBusinessMetrics metrics,
        ILogger<ReviewService> logger)
    {
        _reviews = reviews;
        _games = games;
        _cache = cache;
        _purchases = purchases;
        _users = users;
        _events = events;
        _metrics = metrics;
        _logger = logger;
    }

    public async Task<Result<ReviewResponse>> UpsertAsync(Guid gameId, Guid userId, UpsertReviewRequest request, string? accessToken = null, CancellationToken cancellationToken = default)
    {
        if (await _games.GetByIdAsync(gameId, cancellationToken) is null)
            return Result.Failure<ReviewResponse>(GameNotFound(gameId));

        // A review an admin took down stays down: letting its author overwrite it would undo the moderation.
        var existing = await _reviews.GetByUserAsync(gameId, userId, cancellationToken);
        if (existing?.Status == ReviewStatus.Removed)
            return Result.Failure<ReviewResponse>(Error.Conflict("Your review of this game was removed by moderation and cannot be edited."));

        // Whether the author bought the game is asked of orders-api and saved with the review. If orders-api cannot
        // answer the review is still saved, with the flag unknown: the check must never block writing a review.
        var purchased = await _purchases.HasPurchasedAsync(gameId, accessToken, cancellationToken);

        var review = await _reviews.UpsertAsync(gameId, userId, request.Rating, request.Comment, purchased, cancellationToken);
        await _cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        await _events.PublishReviewsChangedAsync(gameId, cancellationToken);
        _metrics.ReviewChanged(existing is null ? ReviewAction.Created : ReviewAction.Updated);

        _logger.LogInformation("Review {ReviewId} saved for game {GameId}", review.Id, gameId);

        var names = await _users.GetDisplayNamesAsync([userId], accessToken, cancellationToken);
        return Result.Success(ReviewResponse.FromDomain(review, NameOf(names, userId), includeModeration: true));
    }

    public async Task<Result<PagedResult<ReviewResponse>>> GetPagedAsync(Guid gameId, PagedRequest request, ReviewViewer viewer, CancellationToken cancellationToken = default)
    {
        if (await _games.GetByIdAsync(gameId, cancellationToken) is null)
            return Result.Failure<PagedResult<ReviewResponse>>(GameNotFound(gameId));

        var page = request.Page ?? 1;
        var size = request.PageSize ?? 10;

        // The viewer's own review, if any, leads the first page: there is no separate "my review" route, the list is
        // enough and the screen shows edit and delete on the review whose author is the viewer. The author always
        // sees their own review, even one an admin removed (so they can read why); everyone else's removed ones are
        // hidden from players. The rest of the list is paged around it.
        var mine = viewer.UserId is { } userId ? await _reviews.GetByUserAsync(gameId, userId, cancellationToken) : null;
        var skipOthers = mine is null ? (page - 1) * size : Math.Max(0, (page - 1) * size - 1);
        var takeOthers = mine is not null && page == 1 ? size - 1 : size;

        var (others, othersTotal) = await _reviews.GetPageByGameAsync(gameId, skipOthers, takeOthers, includeRemoved: viewer.IsAdmin, excludeUserId: mine?.UserId, cancellationToken);

        var reviews = new List<GameReview>();
        if (mine is not null && page == 1)
            reviews.Add(mine);
        reviews.AddRange(others);

        var names = await _users.GetDisplayNamesAsync(reviews.Select(r => r.UserId).Distinct().ToList(), viewer.AccessToken, cancellationToken);
        var items = reviews
            .Select(r => ReviewResponse.FromDomain(r, NameOf(names, r.UserId), includeModeration: viewer.IsAdmin || r.UserId == viewer.UserId))
            .ToList();

        var total = othersTotal + (mine is null ? 0 : 1);
        return Result.Success(new PagedResult<ReviewResponse>(items, total, page, size));
    }

    public async Task<Result<ReviewResponse>> GetMineAsync(Guid gameId, ReviewViewer viewer, CancellationToken cancellationToken = default)
    {
        if (viewer.UserId is not { } userId)
            return Result.Failure<ReviewResponse>(Error.Unauthorized("Sign in to see your review."));

        var review = await _reviews.GetByUserAsync(gameId, userId, cancellationToken);
        if (review is null)
            return Result.Failure<ReviewResponse>(Error.NotFound($"You have not reviewed game '{gameId}'."));

        var names = await _users.GetDisplayNamesAsync([userId], viewer.AccessToken, cancellationToken);
        return Result.Success(ReviewResponse.FromDomain(review, NameOf(names, userId), includeModeration: true));
    }

    public async Task<Result<ReviewSummaryResponse>> GetSummaryAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        if (await _games.GetByIdAsync(gameId, cancellationToken) is null)
            return Result.Failure<ReviewSummaryResponse>(GameNotFound(gameId));

        // Aggregation over every visible review of the game is the "expensive query"
        // worth caching; invalidated on every change to that game's reviews.
        var summary = await _cache.GetOrSetAsync(SummaryKey(gameId), SummaryTtl, async () =>
        {
            var (count, average) = await _reviews.GetStatsAsync(gameId, cancellationToken);
            return new ReviewSummaryResponse(gameId, count, Math.Round(average, 2));
        }, cancellationToken);

        return Result.Success(summary);
    }

    public async Task<Result> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        var existing = await _reviews.GetByUserAsync(gameId, userId, cancellationToken);
        if (existing is null)
            return Result.Failure(Error.NotFound($"No review by this user for game '{gameId}'."));

        // Deleting a removed review would free its author to write a fresh one, which is the same as undoing the moderation.
        if (existing.Status == ReviewStatus.Removed)
            return Result.Failure(Error.Conflict("Your review of this game was removed by moderation and cannot be deleted."));

        await _reviews.DeleteAsync(gameId, userId, cancellationToken);
        await _cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        await _events.PublishReviewsChangedAsync(gameId, cancellationToken);
        _metrics.ReviewChanged(ReviewAction.Deleted);

        _logger.LogInformation("Review for game {GameId} removed by its author", gameId);
        return Result.Success();
    }

    public async Task<Result<ReviewResponse>> ModerateAsync(Guid gameId, Guid reviewId, Guid moderatorId, ModerateReviewRequest request, ReviewViewer viewer, CancellationToken cancellationToken = default)
    {
        var review = await _reviews.GetByIdAsync(gameId, reviewId, cancellationToken);
        if (review is null)
            return Result.Failure<ReviewResponse>(Error.NotFound($"Review '{reviewId}' was not found for game '{gameId}'."));
        if (review.Status == ReviewStatus.Removed)
            return Result.Failure<ReviewResponse>(Error.Conflict("This review was already removed."));

        var moderation = new ReviewModeration(request.ReasonCode, request.Note?.Trim(), moderatorId, DateTime.UtcNow);
        var updated = await _reviews.ModerateAsync(gameId, reviewId, moderation, cancellationToken);
        if (updated is null)
            return Result.Failure<ReviewResponse>(Error.NotFound($"Review '{reviewId}' was not found for game '{gameId}'."));

        await _cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        await _events.PublishReviewsChangedAsync(gameId, cancellationToken);

        _logger.LogInformation("Review {ReviewId} of game {GameId} removed by moderation ({Reason})", reviewId, gameId, request.ReasonCode);

        var names = await _users.GetDisplayNamesAsync([updated.UserId], viewer.AccessToken, cancellationToken);
        return Result.Success(ReviewResponse.FromDomain(updated, NameOf(names, updated.UserId), includeModeration: true));
    }

    public async Task<Result<ReviewResponse>> RestoreAsync(Guid gameId, Guid reviewId, ReviewViewer viewer, CancellationToken cancellationToken = default)
    {
        var review = await _reviews.GetByIdAsync(gameId, reviewId, cancellationToken);
        if (review is null)
            return Result.Failure<ReviewResponse>(Error.NotFound($"Review '{reviewId}' was not found for game '{gameId}'."));
        if (review.Status != ReviewStatus.Removed)
            return Result.Failure<ReviewResponse>(Error.Conflict("This review is not removed."));

        var restored = await _reviews.RestoreAsync(gameId, reviewId, cancellationToken);
        if (restored is null)
            return Result.Failure<ReviewResponse>(Error.NotFound($"Review '{reviewId}' was not found for game '{gameId}'."));

        await _cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        await _events.PublishReviewsChangedAsync(gameId, cancellationToken);

        _logger.LogInformation("Review {ReviewId} of game {GameId} restored by moderation", reviewId, gameId);

        var names = await _users.GetDisplayNamesAsync([restored.UserId], viewer.AccessToken, cancellationToken);
        return Result.Success(ReviewResponse.FromDomain(restored, NameOf(names, restored.UserId), includeModeration: true));
    }

    private static string NameOf(IReadOnlyDictionary<Guid, string> names, Guid userId) =>
        names.TryGetValue(userId, out var name) && !string.IsNullOrWhiteSpace(name) ? name : UnknownAuthor;

    private static string SummaryKey(Guid gameId) => $"catalog:reviews:summary:{gameId}";

    private static Error GameNotFound(Guid gameId) => Error.NotFound($"Game '{gameId}' was not found.");
}
