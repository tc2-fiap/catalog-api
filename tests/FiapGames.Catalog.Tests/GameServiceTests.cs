using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Application.Services;
using FiapGames.Catalog.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace FiapGames.Catalog.Tests;

public class GameServiceTests
{
    private readonly IGameRepository _repository = Substitute.For<IGameRepository>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly GameService _sut;

    public GameServiceTests()
    {
        var logger = Substitute.For<ILogger<GameService>>();
        _sut = new GameService(_repository, _cache, logger);
    }

    [Fact]
    public async Task CreateAsync_PersistsAndReturnsGame()
    {
        var request = new CreateGameRequest("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24), "Great game");

        var response = await _sut.CreateAsync(request);

        Assert.Equal(request.Title, response.Title);
        await _repository.Received(1).AddAsync(Arg.Any<Game>(), Arg.Any<CancellationToken>());
        await _repository.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetByIdAsync_WhenGameDoesNotExist_ReturnsNotFound()
    {
        _repository.GetByIdAsync(Arg.Any<Guid>()).Returns((Game?)null);

        var result = await _sut.GetByIdAsync(Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
    }

    [Fact]
    public async Task UpdateAsync_WhenGameExists_UpdatesDetails()
    {
        var game = new Game("Old Title", "Genre", "PC", 10m, new DateOnly(2020, 1, 1));
        _repository.GetByIdAsync(game.Id).Returns(game);

        var request = new UpdateGameRequest("New Title", "New Genre", "PS5", 20m, new DateOnly(2021, 1, 1), "desc");
        var result = await _sut.UpdateAsync(game.Id, request);

        Assert.True(result.IsSuccess);
        Assert.Equal("New Title", result.Value.Title);
        _repository.Received(1).Update(game);
    }

    [Fact]
    public async Task DeleteAsync_WhenGameExists_RemovesGame()
    {
        var game = new Game("Title", "Genre", "PC", 10m, new DateOnly(2020, 1, 1));
        _repository.GetByIdAsync(game.Id).Returns(game);

        var result = await _sut.DeleteAsync(game.Id);

        Assert.True(result.IsSuccess);
        _repository.Received(1).Remove(game);
    }

    [Fact]
    public async Task GetPagedAsync_MapsDomainGamesToResponses()
    {
        var game = new Game("Title", "Genre", "PC", 10m, new DateOnly(2020, 1, 1));
        _repository.GetPagedAsync(Arg.Any<PagedRequest>())
            .Returns(new PagedResult<Game>([game], 1, 1, 10));

        var result = await _sut.GetPagedAsync(new PagedRequest { Page = 1, PageSize = 10 });

        Assert.Single(result.Items);
        Assert.Equal(game.Title, result.Items.First().Title);
    }

    [Fact]
    public async Task SearchAsync_ForwardsFiltersToRepositoryAndMapsResults()
    {
        var game = new Game("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24));
        _repository.SearchPagedAsync(Arg.Any<PagedRequest>(), "Hollow", "Metroidvania", "PC", 10m, 20m, null, null, null, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Game>([game], 1, 1, 10));

        var result = await _sut.SearchAsync(new PagedRequest { Page = 1, PageSize = 10 }, "Hollow", "Metroidvania", "PC", 10m, 20m, null, null);

        Assert.Single(result.Items);
        Assert.Equal(game.Title, result.Items.First().Title);
        await _repository.Received(1).SearchPagedAsync(Arg.Any<PagedRequest>(), "Hollow", "Metroidvania", "PC", 10m, 20m, null, null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchAsync_ForwardsSortByAndSortDirToRepository()
    {
        _repository.SearchPagedAsync(Arg.Any<PagedRequest>(), null, null, null, null, null, "price", "desc", null, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Game>([], 0, 1, 10));

        await _sut.SearchAsync(new PagedRequest(), null, null, null, null, null, "price", "desc");

        await _repository.Received(1).SearchPagedAsync(Arg.Any<PagedRequest>(), null, null, null, null, null, "price", "desc", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetByIdAsync_WhenCached_DoesNotHitTheRepository()
    {
        var cached = GameResponse.FromDomain(new Game("Cached", "Genre", "PC", 5m, new DateOnly(2020, 1, 1)));
        _cache.GetAsync<GameResponse>($"catalog:game:{cached.Id}", Arg.Any<CancellationToken>()).Returns(cached);

        var result = await _sut.GetByIdAsync(cached.Id);

        Assert.Equal(cached, result.Value);
        await _repository.DidNotReceive().GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetByIdAsync_OnMiss_ReadsTheRepositoryAndCachesTheResult()
    {
        var game = new Game("Fresh", "Genre", "PC", 5m, new DateOnly(2020, 1, 1));
        _repository.GetByIdAsync(game.Id, Arg.Any<CancellationToken>()).Returns(game);

        await _sut.GetByIdAsync(game.Id);

        await _cache.Received(1).SetAsync($"catalog:game:{game.Id}", Arg.Any<GameResponse>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateAsync_EvictsTheGameAndInvalidatesEveryCachedList()
    {
        var game = new Game("Old", "Genre", "PC", 10m, new DateOnly(2020, 1, 1));
        _repository.GetByIdAsync(game.Id, Arg.Any<CancellationToken>()).Returns(game);

        await _sut.UpdateAsync(game.Id, new UpdateGameRequest("New", "Genre", "PC", 12m, new DateOnly(2020, 1, 1), null));

        await _cache.Received(1).RemoveAsync($"catalog:game:{game.Id}", Arg.Any<CancellationToken>());
        await _cache.Received(1).SetAsync("catalog:list:version", Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_InvalidatesEveryCachedList()
    {
        await _sut.CreateAsync(new CreateGameRequest("New", "Genre", "PC", 10m, new DateOnly(2020, 1, 1), null));

        await _cache.Received(1).SetAsync("catalog:list:version", Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchAsync_WhenTheSameFiltersAreCached_SkipsTheRepository()
    {
        var cached = new PagedResult<GameResponse>([], 0, 1, 10);
        _cache.GetAsync<PagedResult<GameResponse>>(Arg.Is<string>(k => k.StartsWith("catalog:list:")), Arg.Any<CancellationToken>()).Returns(cached);

        var result = await _sut.SearchAsync(new PagedRequest(), null, null, null, null, null, null, null);

        Assert.Same(cached, result);
        await _repository.DidNotReceiveWithAnyArgs().SearchPagedAsync(default!, default, default, default, default, default, default, default);
    }

    [Fact]
    public async Task SearchAsync_ForwardsMinRatingAndRatingSortToRepository()
    {
        _repository.SearchPagedAsync(Arg.Any<PagedRequest>(), null, null, null, null, null, "rating", "desc", 4.0, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Game>([], 0, 1, 10));

        await _sut.SearchAsync(new PagedRequest(), null, null, null, null, null, "rating", "desc", 4.0);

        await _repository.Received(1).SearchPagedAsync(Arg.Any<PagedRequest>(), null, null, null, null, null, "rating", "desc", 4.0, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchAsync_TheMinRatingIsPartOfTheCacheKey()
    {
        _cache.GetAsync<string>("catalog:list:version", Arg.Any<CancellationToken>()).Returns("7");
        _repository.SearchPagedAsync(Arg.Any<PagedRequest>(), null, null, null, null, null, null, null, Arg.Any<double?>(), Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Game>([], 0, 1, 10));

        await _sut.SearchAsync(new PagedRequest(), null, null, null, null, null, null, null, 3.0);
        await _sut.SearchAsync(new PagedRequest(), null, null, null, null, null, null, null, 4.0);

        var keys = _cache.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ICacheService.SetAsync))
            .Select(c => (string)c.GetArguments()[0]!)
            .Where(k => k.StartsWith("catalog:list:7:"))
            .Distinct()
            .ToList();
        Assert.Equal(2, keys.Count);
    }

    [Fact]
    public async Task UpdateRatingAsync_StoresTheRatingAndDropsTheCachedGameAndLists()
    {
        var game = new Game("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24));
        _repository.GetByIdAsync(game.Id, Arg.Any<CancellationToken>()).Returns(game);

        var found = await _sut.UpdateRatingAsync(game.Id, 4.5m, 12);

        Assert.True(found);
        Assert.Equal(4.5m, game.RatingAverage);
        Assert.Equal(12, game.RatingCount);
        await _repository.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveAsync($"catalog:game:{game.Id}", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateRatingAsync_WhenNothingChanged_WritesNothing()
    {
        var game = new Game("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24));
        game.SetRating(4.5m, 12);
        _repository.GetByIdAsync(game.Id, Arg.Any<CancellationToken>()).Returns(game);

        var found = await _sut.UpdateRatingAsync(game.Id, 4.5m, 12);

        Assert.True(found);
        await _repository.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task UpdateRatingAsync_WithNoReviews_ClearsTheAverage()
    {
        var game = new Game("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24));
        game.SetRating(4.5m, 12);
        _repository.GetByIdAsync(game.Id, Arg.Any<CancellationToken>()).Returns(game);

        await _sut.UpdateRatingAsync(game.Id, 0m, 0);

        Assert.Null(game.RatingAverage);
        Assert.Equal(0, game.RatingCount);
    }

    [Fact]
    public async Task UpdateRatingAsync_ForAGameThatNoLongerExists_ReturnsFalse()
    {
        _repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Game?)null);

        Assert.False(await _sut.UpdateRatingAsync(Guid.NewGuid(), 3m, 1));
    }
}
