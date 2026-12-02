using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Contracts;
using MassTransit;

namespace FiapGames.Catalog.Api.Infrastructure.Messaging;

/// <summary>
/// Publishes after the review is already saved. The review lives in MongoDB, outside the EF outbox, so a publish
/// that fails is logged and not retried: the average then stays stale until the next change to that game's reviews
/// or the next start of the service, whose reconciliation recomputes every game (notes.md 108).
/// </summary>
public sealed class MassTransitReviewEventPublisher : IReviewEventPublisher
{
    private readonly IPublishEndpoint _publish;
    private readonly ILogger<MassTransitReviewEventPublisher> _logger;

    public MassTransitReviewEventPublisher(IPublishEndpoint publish, ILogger<MassTransitReviewEventPublisher> logger)
    {
        _publish = publish;
        _logger = logger;
    }

    public async Task PublishReviewsChangedAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        try
        {
            await _publish.Publish(new GameReviewsChangedEvent(gameId), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not publish GameReviewsChangedEvent for game {GameId}; its rating stays stale until the next change or restart", gameId);
        }
    }
}
