using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;
using Microsoft.Extensions.Logging;

namespace FiapGames.Catalog.Api.Application.Services;

public sealed class ReviewService : IReviewService
{
    private static readonly TimeSpan SummaryTtl = TimeSpan.FromMinutes(5);

    private readonly IReviewRepository _reviews;
    private readonly IGameRepository _games;
    private readonly ICacheService _cache;
    private readonly ILogger<ReviewService> _logger;

    public ReviewService(IReviewRepository reviews, IGameRepository games, ICacheService cache, ILogger<ReviewService> logger)
    {
        _reviews = reviews;
        _games = games;
        _cache = cache;
        _logger = logger;
    }

    public async Task<Result<ReviewResponse>> UpsertAsync(Guid gameId, Guid userId, UpsertReviewRequest request, CancellationToken cancellationToken = default)
    {
        if (await _games.GetByIdAsync(gameId, cancellationToken) is null)
            return Result.Failure<ReviewResponse>(GameNotFound(gameId));

        var review = await _reviews.UpsertAsync(gameId, userId, request.Rating, request.Comment, cancellationToken);
        await _cache.RemoveAsync(SummaryKey(gameId), cancellationToken);

        _logger.LogInformation("Review {ReviewId} saved for game {GameId}", review.Id, gameId);
        return Result.Success(ReviewResponse.FromDomain(review));
    }

    public async Task<Result<PagedResult<ReviewResponse>>> GetPagedAsync(Guid gameId, PagedRequest request, CancellationToken cancellationToken = default)
    {
        if (await _games.GetByIdAsync(gameId, cancellationToken) is null)
            return Result.Failure<PagedResult<ReviewResponse>>(GameNotFound(gameId));

        var paged = await _reviews.GetPagedByGameAsync(gameId, request, cancellationToken);
        var items = paged.Items.Select(ReviewResponse.FromDomain).ToList();
        return Result.Success(new PagedResult<ReviewResponse>(items, paged.TotalCount, paged.Page, paged.PageSize));
    }

    public async Task<Result<ReviewSummaryResponse>> GetSummaryAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        if (await _games.GetByIdAsync(gameId, cancellationToken) is null)
            return Result.Failure<ReviewSummaryResponse>(GameNotFound(gameId));

        // Aggregation over every review of the game is the "expensive query"
        // worth caching; invalidated on every upsert/delete for that game.
        var summary = await _cache.GetOrSetAsync(SummaryKey(gameId), SummaryTtl, async () =>
        {
            var (count, average) = await _reviews.GetStatsAsync(gameId, cancellationToken);
            return new ReviewSummaryResponse(gameId, count, Math.Round(average, 2));
        }, cancellationToken);

        return Result.Success(summary);
    }

    public async Task<Result> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        var removed = await _reviews.DeleteAsync(gameId, userId, cancellationToken);
        if (!removed)
            return Result.Failure(Error.NotFound($"No review by this user for game '{gameId}'."));

        await _cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        _logger.LogInformation("Review for game {GameId} removed", gameId);
        return Result.Success();
    }

    private static string SummaryKey(Guid gameId) => $"catalog:reviews:summary:{gameId}";

    private static Error GameNotFound(Guid gameId) => Error.NotFound($"Game '{gameId}' was not found.");
}
