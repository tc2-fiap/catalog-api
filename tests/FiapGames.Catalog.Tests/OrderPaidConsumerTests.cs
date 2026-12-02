using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Consumers;
using FiapGames.Contracts;
using MassTransit;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace FiapGames.Catalog.Tests;

public class OrderPaidConsumerTests
{
    private readonly IReviewRepository _reviews = Substitute.For<IReviewRepository>();
    private readonly OrderPaidConsumer _sut;
    private readonly Guid _userId = Guid.NewGuid();

    public OrderPaidConsumerTests()
    {
        _sut = new OrderPaidConsumer(_reviews, Substitute.For<ILogger<OrderPaidConsumer>>());
    }

    private ConsumeContext<OrderPaidEvent> Message(params Guid[] gameIds)
    {
        var context = Substitute.For<ConsumeContext<OrderPaidEvent>>();
        context.Message.Returns(new OrderPaidEvent(Guid.NewGuid(), _userId, gameIds));
        context.CancellationToken.Returns(CancellationToken.None);
        return context;
    }

    [Fact]
    public async Task MarksTheBuyersReviewOfEveryBoughtGameAsBought()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        await _sut.Consume(Message(a, b));

        await _reviews.Received(1).MarkPurchasedAsync(a, _userId, Arg.Any<CancellationToken>());
        await _reviews.Received(1).MarkPurchasedAsync(b, _userId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AGameListedTwice_IsOnlyHandledOnce()
    {
        var a = Guid.NewGuid();

        await _sut.Consume(Message(a, a));

        await _reviews.Received(1).MarkPurchasedAsync(a, _userId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenThereIsNoReview_NothingHappensAndNothingFails()
    {
        _reviews.MarkPurchasedAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        await _sut.Consume(Message(Guid.NewGuid()));
    }

    [Fact]
    public async Task ADuplicateDelivery_IsHarmless_BecauseSettingTheSameTagChangesNothing()
    {
        var a = Guid.NewGuid();
        _reviews.MarkPurchasedAsync(a, _userId, Arg.Any<CancellationToken>()).Returns(true, false);

        await _sut.Consume(Message(a));
        await _sut.Consume(Message(a));

        await _reviews.Received(2).MarkPurchasedAsync(a, _userId, Arg.Any<CancellationToken>());
    }
}
