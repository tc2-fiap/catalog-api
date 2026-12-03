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
    private readonly IPurchaseChecker _purchases = Substitute.For<IPurchaseChecker>();
    private readonly IUserDirectory _users = Substitute.For<IUserDirectory>();
    private readonly IReviewEventPublisher _events = Substitute.For<IReviewEventPublisher>();
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();
    private readonly ReviewService _sut;

    private readonly Game _game = new("Hollow Knight", "Metroidvania", "PC", 14.99m, new DateOnly(2017, 2, 24));
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ReviewViewer _player;
    private readonly ReviewViewer _admin = new(Guid.NewGuid(), true, "admin-token");

    public ReviewServiceTests()
    {
        _sut = new ReviewService(_reviews, _games, _cache, _purchases, _users, _events, _metrics, Substitute.For<ILogger<ReviewService>>());
        _player = new ReviewViewer(_userId, false, "player-token");
        _games.GetByIdAsync(_game.Id, Arg.Any<CancellationToken>()).Returns(_game);
        _users.GetDisplayNamesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string>());
    }

    private GameReview Review(Guid? userId = null, ReviewStatus status = ReviewStatus.Visible, ReviewModeration? moderation = null, bool? purchased = null) =>
        new(Guid.NewGuid(), _game.Id, userId ?? _userId, 4, "good", DateTime.UtcNow, null, purchased, status, moderation);

    // ---------------------------------------------------------------- upsert

    [Fact]
    public async Task UpsertAsync_WhenGameDoesNotExist_ReturnsNotFoundAndWritesNothing()
    {
        var missing = Guid.NewGuid();
        _games.GetByIdAsync(missing, Arg.Any<CancellationToken>()).Returns((Game?)null);

        var result = await _sut.UpsertAsync(missing, _userId, new UpsertReviewRequest(5, "great"));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
        await _reviews.DidNotReceiveWithAnyArgs().UpsertAsync(default, default, default, default, default);
        await _events.DidNotReceiveWithAnyArgs().PublishReviewsChangedAsync(default);
    }

    [Fact]
    public async Task UpsertAsync_SavesTheReview_DropsTheSummaryCache_AndPublishesTheChange()
    {
        var saved = Review(purchased: true);
        _purchases.HasPurchasedAsync(_game.Id, "tok", Arg.Any<CancellationToken>()).Returns(true);
        _reviews.UpsertAsync(_game.Id, _userId, 4, "good", true, Arg.Any<CancellationToken>()).Returns(saved);

        var result = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(4, "good"), "tok");

        Assert.True(result.IsSuccess);
        Assert.Equal(saved.Id, result.Value.Id);
        Assert.Equal(true, result.Value.Purchased);
        await _cache.Received(1).RemoveAsync($"catalog:reviews:summary:{_game.Id}", Arg.Any<CancellationToken>());
        await _events.Received(1).PublishReviewsChangedAsync(_game.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpsertAsync_WhenOrdersApiCannotAnswer_StillSavesTheReviewWithTheFlagUnknown()
    {
        _purchases.HasPurchasedAsync(_game.Id, "tok", Arg.Any<CancellationToken>()).Returns((bool?)null);
        _reviews.UpsertAsync(_game.Id, _userId, 5, null, null, Arg.Any<CancellationToken>()).Returns(Review());

        var result = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(5, null), "tok");

        Assert.True(result.IsSuccess);
        await _reviews.Received(1).UpsertAsync(_game.Id, _userId, 5, null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpsertAsync_SavesFalse_WhenTheUserNeverBoughtTheGame()
    {
        _purchases.HasPurchasedAsync(_game.Id, "tok", Arg.Any<CancellationToken>()).Returns(false);
        _reviews.UpsertAsync(_game.Id, _userId, 3, "meh", false, Arg.Any<CancellationToken>()).Returns(Review(purchased: false));

        var result = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(3, "meh"), "tok");

        Assert.Equal(false, result.Value.Purchased);
    }

    [Fact]
    public async Task UpsertAsync_WhenAnAdminRemovedTheReview_ItCannotBeEditedByItsAuthor()
    {
        var moderation = new ReviewModeration(ModerationReasons.Spam, "ads", Guid.NewGuid(), DateTime.UtcNow);
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review(status: ReviewStatus.Removed, moderation: moderation));

        var result = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(5, "now polite"), "tok");

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
        await _reviews.DidNotReceiveWithAnyArgs().UpsertAsync(default, default, default, default, default);
        await _events.DidNotReceiveWithAnyArgs().PublishReviewsChangedAsync(default);
    }

    [Fact]
    public async Task UpsertAsync_ShowsTheAuthorNameFromUsersApi_OrAGenericOneWhenItIsMissing()
    {
        _reviews.UpsertAsync(_game.Id, _userId, 4, "good", null, Arg.Any<CancellationToken>()).Returns(Review());
        _users.GetDisplayNamesAsync(Arg.Any<IEnumerable<Guid>>(), "tok", Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string> { [_userId] = "Ana S." });

        var named = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(4, "good"), "tok");
        Assert.Equal("Ana S.", named.Value.AuthorName);

        _users.GetDisplayNamesAsync(Arg.Any<IEnumerable<Guid>>(), "tok", Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, string>());
        var generic = await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(4, "good"), "tok");
        Assert.Equal(ReviewService.UnknownAuthor, generic.Value.AuthorName);
    }

    // ---------------------------------------------------------------- reading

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

    private static (IReadOnlyList<GameReview> Items, long Total) Page(long total, params GameReview[] items) => (items, total);

    [Fact]
    public async Task GetPagedAsync_ForAPlayer_ListsOnlyVisibleReviews_WithAuthorNames()
    {
        var other = Guid.NewGuid();
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns((GameReview?)null);
        _reviews.GetPageByGameAsync(_game.Id, 0, 10, false, null, Arg.Any<CancellationToken>()).Returns(Page(1, Review(other)));
        _users.GetDisplayNamesAsync(Arg.Any<IEnumerable<Guid>>(), "player-token", Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string> { [other] = "Bruno C." });

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest(), _player);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value.Items);
        Assert.Equal("Bruno C.", item.AuthorName);
        Assert.Equal(1, result.Value.TotalCount);
    }

    [Fact]
    public async Task GetPagedAsync_PutsTheViewersOwnReviewFirst_AndPagesTheRestAroundIt()
    {
        var other = Guid.NewGuid();
        var mine = Review();
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(mine);
        // page 1 of size 10: mine takes one slot, so only 9 others are asked for, from the start, without mine
        _reviews.GetPageByGameAsync(_game.Id, 0, 9, false, _userId, Arg.Any<CancellationToken>()).Returns(Page(25, Review(other)));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest { Page = 1, PageSize = 10 }, _player);

        Assert.Equal(mine.Id, result.Value.Items.First().Id);
        Assert.Equal(2, result.Value.Items.Count);
        Assert.Equal(26, result.Value.TotalCount); // 25 others + mine
    }

    [Fact]
    public async Task GetPagedAsync_OnLaterPages_SkipsTheSlotMineTookOnPageOne()
    {
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review());
        _reviews.GetPageByGameAsync(_game.Id, 9, 10, false, _userId, Arg.Any<CancellationToken>()).Returns(Page(25, Review(Guid.NewGuid())));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest { Page = 2, PageSize = 10 }, _player);

        // page 2 starts at the 10th review of the combined list [mine, other1, other2, ...], i.e. other number 9
        await _reviews.Received(1).GetPageByGameAsync(_game.Id, 9, 10, false, _userId, Arg.Any<CancellationToken>());
        Assert.DoesNotContain(result.Value.Items, i => i.UserId == _userId);
    }

    [Fact]
    public async Task GetPagedAsync_TheAuthorStillSeesTheirOwnRemovedReview_WithTheReason()
    {
        var moderation = new ReviewModeration(ModerationReasons.Spoiler, "reveals the ending", Guid.NewGuid(), DateTime.UtcNow);
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review(status: ReviewStatus.Removed, moderation: moderation));
        _reviews.GetPageByGameAsync(_game.Id, Arg.Any<int>(), Arg.Any<int>(), false, _userId, Arg.Any<CancellationToken>()).Returns(Page(0));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest(), _player);

        var own = Assert.Single(result.Value.Items);
        Assert.Equal("Removed", own.Status);
        Assert.Equal("reveals the ending", own.Moderation!.Note);
    }

    [Fact]
    public async Task GetPagedAsync_ForAnAdmin_AlsoListsRemovedReviews_WithTheirModerationRecord()
    {
        var moderation = new ReviewModeration(ModerationReasons.Offensive, "insults", _admin.UserId!.Value, DateTime.UtcNow);
        _reviews.GetByUserAsync(_game.Id, _admin.UserId.Value, Arg.Any<CancellationToken>()).Returns((GameReview?)null);
        _reviews.GetPageByGameAsync(_game.Id, 0, 10, true, null, Arg.Any<CancellationToken>())
            .Returns(Page(1, Review(status: ReviewStatus.Removed, moderation: moderation)));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest(), _admin);

        var item = Assert.Single(result.Value.Items);
        Assert.Equal("Removed", item.Status);
        Assert.Equal(ModerationReasons.Offensive, item.Moderation!.ReasonCode);
    }

    [Fact]
    public async Task GetPagedAsync_DoesNotRevealWhyAnotherUsersReviewWasRemoved()
    {
        var moderation = new ReviewModeration(ModerationReasons.Spam, "ads", Guid.NewGuid(), DateTime.UtcNow);
        var someoneElses = Review(Guid.NewGuid(), ReviewStatus.Removed, moderation);
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns((GameReview?)null);
        _reviews.GetPageByGameAsync(_game.Id, 0, 10, false, null, Arg.Any<CancellationToken>()).Returns(Page(1, someoneElses));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest(), _player);

        Assert.Null(result.Value.Items.Single().Moderation);
    }

    [Fact]
    public async Task GetPagedAsync_WithAPageSizeOfOne_AndAReviewOfMine_AsksForNoOthersOnPageOne()
    {
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review());
        _reviews.GetPageByGameAsync(_game.Id, 0, 0, false, _userId, Arg.Any<CancellationToken>()).Returns(Page(3));

        var result = await _sut.GetPagedAsync(_game.Id, new PagedRequest { Page = 1, PageSize = 1 }, _player);

        Assert.Single(result.Value.Items);
        Assert.Equal(4, result.Value.TotalCount);
    }

    [Fact]
    public async Task GetMineAsync_ReturnsAModeratedReviewWithItsReason_SoTheAuthorCanSeeWhy()
    {
        var moderation = new ReviewModeration(ModerationReasons.Spoiler, "reveals the ending", Guid.NewGuid(), DateTime.UtcNow);
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review(status: ReviewStatus.Removed, moderation: moderation));

        var result = await _sut.GetMineAsync(_game.Id, _player);

        Assert.True(result.IsSuccess);
        Assert.Equal("reveals the ending", result.Value.Moderation!.Note);
    }

    [Fact]
    public async Task GetMineAsync_WhenTheUserNeverReviewed_ReturnsNotFound()
    {
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns((GameReview?)null);

        var result = await _sut.GetMineAsync(_game.Id, _player);

        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
    }

    // ---------------------------------------------------------------- delete (own)

    [Fact]
    public async Task DeleteAsync_WhenUserHasNoReview_ReturnsNotFound()
    {
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns((GameReview?)null);

        var result = await _sut.DeleteAsync(_game.Id, _userId);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
        await _cache.DidNotReceiveWithAnyArgs().RemoveAsync(default!);
    }

    [Fact]
    public async Task DeleteAsync_WhenRemoved_InvalidatesTheSummaryCache_AndPublishesTheChange()
    {
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review());
        _reviews.DeleteAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(true);

        var result = await _sut.DeleteAsync(_game.Id, _userId);

        Assert.True(result.IsSuccess);
        await _cache.Received(1).RemoveAsync($"catalog:reviews:summary:{_game.Id}", Arg.Any<CancellationToken>());
        await _events.Received(1).PublishReviewsChangedAsync(_game.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteAsync_CountsADeletedReview_AndAFailedOneCountsNothing()
    {
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review());
        _reviews.DeleteAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(true);

        await _sut.DeleteAsync(_game.Id, _userId);
        _metrics.Received(1).ReviewChanged(ReviewAction.Deleted);

        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns((GameReview?)null);
        await _sut.DeleteAsync(_game.Id, _userId);
        _metrics.Received(1).ReviewChanged(Arg.Any<ReviewAction>());
    }

    [Fact]
    public async Task UpsertAsync_CountsCreatedForAFirstReview_AndUpdatedForAnEdit()
    {
        _reviews.UpsertAsync(_game.Id, _userId, 4, "good", Arg.Any<bool?>(), Arg.Any<CancellationToken>()).Returns(Review());

        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns((GameReview?)null);
        await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(4, "good"), "tok");
        _metrics.Received(1).ReviewChanged(ReviewAction.Created);
        _metrics.DidNotReceive().ReviewChanged(ReviewAction.Updated);

        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review());
        await _sut.UpsertAsync(_game.Id, _userId, new UpsertReviewRequest(4, "good"), "tok");
        _metrics.Received(1).ReviewChanged(ReviewAction.Updated);
    }

    [Fact]
    public async Task UpsertAsync_WhenTheGameDoesNotExist_CountsNothing()
    {
        var missing = Guid.NewGuid();
        _games.GetByIdAsync(missing, Arg.Any<CancellationToken>()).Returns((Game?)null);

        await _sut.UpsertAsync(missing, _userId, new UpsertReviewRequest(5, "great"));

        _metrics.DidNotReceiveWithAnyArgs().ReviewChanged(default);
    }

    [Fact]
    public async Task DeleteAsync_ARemovedReviewCannotBeDeletedByItsAuthor()
    {
        var moderation = new ReviewModeration(ModerationReasons.Spam, "ads", Guid.NewGuid(), DateTime.UtcNow);
        _reviews.GetByUserAsync(_game.Id, _userId, Arg.Any<CancellationToken>()).Returns(Review(status: ReviewStatus.Removed, moderation: moderation));

        var result = await _sut.DeleteAsync(_game.Id, _userId);

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
        await _reviews.DidNotReceiveWithAnyArgs().DeleteAsync(default, default);
    }

    // ---------------------------------------------------------------- moderation

    [Fact]
    public async Task ModerateAsync_RemovesTheReview_RecordsWhoAndWhy_AndPublishesTheChange()
    {
        var target = Review(Guid.NewGuid());
        _reviews.GetByIdAsync(_game.Id, target.Id, Arg.Any<CancellationToken>()).Returns(target);
        _reviews.ModerateAsync(_game.Id, target.Id, Arg.Any<ReviewModeration>(), Arg.Any<CancellationToken>())
            .Returns(ci => target with { Status = ReviewStatus.Removed, Moderation = ci.Arg<ReviewModeration>() });

        var result = await _sut.ModerateAsync(_game.Id, target.Id, _admin.UserId!.Value, new ModerateReviewRequest(ModerationReasons.Spam, "  link farm  "), _admin);

        Assert.True(result.IsSuccess);
        Assert.Equal("Removed", result.Value.Status);
        await _reviews.Received(1).ModerateAsync(
            _game.Id, target.Id,
            Arg.Is<ReviewModeration>(m => m.ReasonCode == ModerationReasons.Spam && m.Note == "link farm" && m.ModeratedByUserId == _admin.UserId),
            Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveAsync($"catalog:reviews:summary:{_game.Id}", Arg.Any<CancellationToken>());
        await _events.Received(1).PublishReviewsChangedAsync(_game.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ModerateAsync_ForAReviewThatDoesNotExist_ReturnsNotFound()
    {
        _reviews.GetByIdAsync(_game.Id, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((GameReview?)null);

        var result = await _sut.ModerateAsync(_game.Id, Guid.NewGuid(), _admin.UserId!.Value, new ModerateReviewRequest(ModerationReasons.Spam, "x"), _admin);

        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
        await _events.DidNotReceiveWithAnyArgs().PublishReviewsChangedAsync(default);
    }

    [Fact]
    public async Task ModerateAsync_AnAlreadyRemovedReview_IsAConflict()
    {
        var removed = Review(Guid.NewGuid(), ReviewStatus.Removed, new ReviewModeration(ModerationReasons.Spam, "ads", Guid.NewGuid(), DateTime.UtcNow));
        _reviews.GetByIdAsync(_game.Id, removed.Id, Arg.Any<CancellationToken>()).Returns(removed);

        var result = await _sut.ModerateAsync(_game.Id, removed.Id, _admin.UserId!.Value, new ModerateReviewRequest(ModerationReasons.Spam, "again"), _admin);

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
    }

    [Fact]
    public async Task RestoreAsync_MakesARemovedReviewVisibleAgain_AndPublishesTheChange()
    {
        var removed = Review(Guid.NewGuid(), ReviewStatus.Removed, new ReviewModeration(ModerationReasons.Other, "mistake", Guid.NewGuid(), DateTime.UtcNow));
        _reviews.GetByIdAsync(_game.Id, removed.Id, Arg.Any<CancellationToken>()).Returns(removed);
        _reviews.RestoreAsync(_game.Id, removed.Id, Arg.Any<CancellationToken>()).Returns(removed with { Status = ReviewStatus.Visible, Moderation = null });

        var result = await _sut.RestoreAsync(_game.Id, removed.Id, _admin);

        Assert.Equal("Visible", result.Value.Status);
        Assert.Null(result.Value.Moderation);
        await _events.Received(1).PublishReviewsChangedAsync(_game.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestoreAsync_AReviewThatIsNotRemoved_IsAConflict()
    {
        var visible = Review(Guid.NewGuid());
        _reviews.GetByIdAsync(_game.Id, visible.Id, Arg.Any<CancellationToken>()).Returns(visible);

        var result = await _sut.RestoreAsync(_game.Id, visible.Id, _admin);

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
    }
}
