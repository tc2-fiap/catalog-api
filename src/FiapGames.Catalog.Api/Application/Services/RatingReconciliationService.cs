using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Catalog.Api.Application.Services;

/// <summary>
/// Runs once at startup: recomputes every game's rating from the reviews in MongoDB and fixes the ones that differ.
/// This is the safety net for the one gap the design accepts — a review event that was never published (the review
/// lives outside the EF outbox) — and it also fills in ratings for reviews that existed before the columns did.
/// </summary>
public sealed class RatingReconciliationService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<RatingReconciliationService> _logger;

    public RatingReconciliationService(IServiceScopeFactory scopes, ILogger<RatingReconciliationService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); // let the migrations and index creation finish first

            using var scope = _scopes.CreateScope();
            var reviews = scope.ServiceProvider.GetRequiredService<IReviewRepository>();
            var games = scope.ServiceProvider.GetRequiredService<IGameRepository>();
            var service = scope.ServiceProvider.GetRequiredService<IGameService>();

            var stats = await reviews.GetAllStatsAsync(stoppingToken);
            var fixedCount = 0;

            for (var page = 1; ; page++)
            {
                var batch = await games.GetPagedAsync(new PagedRequest { Page = page, PageSize = 100 }, stoppingToken);
                foreach (var game in batch.Items)
                {
                    var (count, average) = stats.TryGetValue(game.Id, out var s) ? s : (0L, 0d);
                    decimal? rounded = count == 0 ? null : Math.Round((decimal)average, 2);

                    if (game.RatingCount == count && game.RatingAverage == rounded)
                        continue;

                    await service.UpdateRatingAsync(game.Id, rounded, (int)count, stoppingToken);
                    fixedCount++;
                }

                if (page * batch.PageSize >= batch.TotalCount)
                    break;
            }

            _logger.LogInformation("Rating reconciliation done; {Count} games corrected", fixedCount);
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rating reconciliation failed; ratings will be corrected by the next review change");
        }
    }
}
