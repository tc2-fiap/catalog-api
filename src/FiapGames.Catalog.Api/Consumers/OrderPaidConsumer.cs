using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Contracts;
using MassTransit;

namespace FiapGames.Catalog.Api.Consumers;

/// <summary>
/// When a user's order becomes Paid, their existing reviews of those games change from "has not bought" (or unknown)
/// to "bought" (notes.md 109). It only touches the tag: the rating does not depend on it, so nothing is recomputed.
/// Idempotent, because setting the tag that is already set changes nothing.
/// </summary>
public sealed class OrderPaidConsumer : IConsumer<OrderPaidEvent>
{
    private readonly IReviewRepository _reviews;
    private readonly ILogger<OrderPaidConsumer> _logger;

    public OrderPaidConsumer(IReviewRepository reviews, ILogger<OrderPaidConsumer> logger)
    {
        _reviews = reviews;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<OrderPaidEvent> context)
    {
        var message = context.Message;
        var updated = 0;

        foreach (var gameId in message.GameIds.Distinct())
        {
            if (await _reviews.MarkPurchasedAsync(gameId, message.UserId, context.CancellationToken))
                updated++;
        }

        if (updated > 0)
            _logger.LogInformation("Order {OrderId} paid: {Count} existing review(s) by the buyer now show \"bought\"", message.OrderId, updated);
    }
}
