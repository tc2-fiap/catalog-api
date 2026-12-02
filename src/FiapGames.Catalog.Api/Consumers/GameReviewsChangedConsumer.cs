using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Contracts;
using MassTransit;

namespace FiapGames.Catalog.Api.Consumers;

/// <summary>
/// Recomputes a game's rating after its reviews changed. It always recomputes from the reviews in MongoDB (the
/// event carries only the game id), so it is idempotent: a duplicate, late or reordered delivery just writes the
/// current truth again (notes.md 108).
/// </summary>
public sealed class GameReviewsChangedConsumer : IConsumer<GameReviewsChangedEvent>
{
    private readonly IReviewRepository _reviews;
    private readonly IGameService _games;
    private readonly ILogger<GameReviewsChangedConsumer> _logger;

    public GameReviewsChangedConsumer(IReviewRepository reviews, IGameService games, ILogger<GameReviewsChangedConsumer> logger)
    {
        _reviews = reviews;
        _games = games;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<GameReviewsChangedEvent> context)
    {
        var gameId = context.Message.GameId;
        var (count, average) = await _reviews.GetStatsAsync(gameId, context.CancellationToken);

        var found = await _games.UpdateRatingAsync(gameId, count == 0 ? null : Math.Round((decimal)average, 2), (int)count, context.CancellationToken);
        if (!found)
            _logger.LogWarning("Reviews changed for game {GameId}, which no longer exists", gameId);
    }
}
