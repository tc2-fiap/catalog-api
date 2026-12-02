using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Consumers;
using FiapGames.Contracts;
using MassTransit;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace FiapGames.Catalog.Tests;

public class GameReviewsChangedConsumerTests
{
    private readonly IReviewRepository _reviews = Substitute.For<IReviewRepository>();
    private readonly IGameService _games = Substitute.For<IGameService>();
    private readonly GameReviewsChangedConsumer _sut;
    private readonly Guid _gameId = Guid.NewGuid();

    public GameReviewsChangedConsumerTests()
    {
        _sut = new GameReviewsChangedConsumer(_reviews, _games, Substitute.For<ILogger<GameReviewsChangedConsumer>>());
        _games.UpdateRatingAsync(Arg.Any<Guid>(), Arg.Any<decimal?>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    private ConsumeContext<GameReviewsChangedEvent> Message()
    {
        var context = Substitute.For<ConsumeContext<GameReviewsChangedEvent>>();
        context.Message.Returns(new GameReviewsChangedEvent(_gameId));
        context.CancellationToken.Returns(CancellationToken.None);
        return context;
    }

    [Fact]
    public async Task RecomputesTheRatingFromTheReviews_NotFromTheEvent()
    {
        _reviews.GetStatsAsync(_gameId, Arg.Any<CancellationToken>()).Returns((3L, 4.3333333));

        await _sut.Consume(Message());

        await _games.Received(1).UpdateRatingAsync(_gameId, 4.33m, 3, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithNoVisibleReviews_ClearsTheAverage()
    {
        _reviews.GetStatsAsync(_gameId, Arg.Any<CancellationToken>()).Returns((0L, 0d));

        await _sut.Consume(Message());

        await _games.Received(1).UpdateRatingAsync(_gameId, null, 0, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ADuplicateDelivery_WritesTheSameValueAgain_AndSoIsHarmless()
    {
        _reviews.GetStatsAsync(_gameId, Arg.Any<CancellationToken>()).Returns((2L, 5.0));

        await _sut.Consume(Message());
        await _sut.Consume(Message());

        await _games.Received(2).UpdateRatingAsync(_gameId, 5.00m, 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ForAGameThatNoLongerExists_DoesNotThrow()
    {
        _reviews.GetStatsAsync(_gameId, Arg.Any<CancellationToken>()).Returns((1L, 4.0));
        _games.UpdateRatingAsync(_gameId, Arg.Any<decimal?>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(false);

        await _sut.Consume(Message());
    }
}
