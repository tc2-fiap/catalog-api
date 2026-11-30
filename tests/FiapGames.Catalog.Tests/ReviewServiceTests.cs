using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Application.Services;
using FiapGames.Catalog.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace FiapGames.Catalog.Tests;

public class ReviewServiceTests
{
    private readonly IReviewRepository _reviews = Substitute.For<IReviewRepository>();
    private readonly IGameRepository _games = Substitute.For<IGameRepository>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly ReviewService _sut;

    private readonly Game _game = new("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24));
    private readonly Guid _userId = Guid.NewGuid();

    public ReviewServiceTests()
    {
        _sut = new ReviewService(_reviews, _games, _cache, Substitute.For<ILogger<ReviewService>>());
        _games.GetByIdAsync(_game.Id, Arg.Any<CancellationToken>()).Returns(_game);
    }

    [Fact]
    public async Task UpsertAsync_WhenGameDoesNotExist_ReturnsNotFoundAndWritesNothing()
    {
        var missing = Guid.NewGuid();
        _games.GetByIdAsync(missing, Arg.Any<CancellationToken>()).Returns((Game?)null);

        var result = await _sut.UpsertAsync(missing, _userId, new UpsertReviewRequest(5, "great"));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
        await _reviews.DidNotReceiveWithAnyArgs().UpsertAsync(default, default, default, default);
    }

    [Fact]
    public async Task UpsertAsync_SavesReviewAndInvalidatesTheGameSummaryCache()
    {
        var saved = new GameReview(Guid.NewGuid(), _game.Id, _userId, 4, "good", DateTime.UtcNow, null);
        _reviews.UpsertAsync(_game.Id, _userId, 4, "good", Arg.Any<CancellationToken>()).Returns(saved);

        var result = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(4, "good"));

        Assert.True(result.IsSuccess);
        Assert.Equal(saved.Id, result.Value.Id);
        Assert.Equal(4, result.Value.Rating);
        await _cache.Received(1).RemoveAsync($"catalog:reviews:summary:{_game.Id}", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetSummaryAsync_WhenCached_SkipsTheMongoAggregation()
    {
        var cached = new ReviewSummaryResponse(_game.Id, 10, 4.5);
        _cache.GetAsync<ReviewSummaryResponse>($"catalog:reviews:summary:{_game.Id}", Arg.Any<CancellationToken>()).Returns(cached);

        var result = await _sut.GetSummaryAsync(_game.Id);

        Assert.Equal(cached, result.Value);
        await _reviews.DidNotReceiveWithAnyArgs().GetStatsAsync(default);
    }

    [Fact]
    public async Task GetSummaryAsync_OnCacheMiss_AggregatesRoundsAndCaches()
    {
        _reviews.GetStatsAsync(_game.Id, Arg.Any<CancellationToken>()).Returns((3L, 4.3333333));

        var result = await _sut.GetSummaryAsync(_game.Id);

        Assert.Equal(3, result.Value.ReviewCount);
        Assert.Equal(4.33, result.Value.AverageRating);
        await _cache.Received(1).SetAsync(
            $"catalog:reviews:summary:{_game.Id}", Arg.Any<ReviewSummaryResponse>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetPagedAsync_MapsDomainReviewsToResponses()
    {
        var review = new GameReview(Guid.NewGuid(), _game.Id, _userId, 5, null, DateTime.UtcNow, null);
        _reviews.GetPagedByGameAsync(_game.Id, Arg.Any<PagedRequest>(), Arg.Any<CancellationToken>())
            .Returns(new PagedResult<GameReview>([review], 1, 1, 10));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest());

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value.Items);
        Assert.Equal(1, result.Value.TotalCount);
    }

    [Fact]
    public async Task DeleteAsync_WhenUserHasNoReview_ReturnsNotFound()
    {
        _reviews.DeleteAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await _sut.DeleteAsync(_game.Id, _userId);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
        await _cache.DidNotReceiveWithAnyArgs().RemoveAsync(default!);
    }

    [Fact]
    public async Task DeleteAsync_WhenRemoved_InvalidatesTheSummaryCache()
    {
        _reviews.DeleteAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(true);

        var result = await _sut.DeleteAsync(_game.Id, _userId);

        Assert.True(result.IsSuccess);
        await _cache.Received(1).RemoveAsync($"catalog:reviews:summary:{_game.Id}", Arg.Any<CancellationToken>());
    }
}
