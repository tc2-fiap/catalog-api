using FiapGames.Catalog.Api.Domain;
using FiapGames.Catalog.Api.Infrastructure.Mongo;
using FiapGames.Catalog.Tests.Fixtures;
using MongoDB.Driver;

namespace FiapGames.Catalog.Tests;

[Collection(InfraCollection.Name)]
[Trait("Category", "Integration")]
public class ReviewRepositoryIntegrationTests(MongoFixture mongo)
{
    private async Task<ReviewRepository> NewRepo()
    {
        mongo.SkipIfUnavailable();
        var db = mongo.NewDatabase();
        await ReviewRepository.EnsureIndexesAsync(db);
        return new ReviewRepository(db);
    }

    [SkippableFact]
    public async Task Upsert_creates_then_overwrites_the_same_review_atomically()
    {
        var repo = await NewRepo();
        var game = Guid.NewGuid(); var user = Guid.NewGuid();

        var first = await repo.UpsertAsync(game, user, 3, "ok", null);
        var second = await repo.UpsertAsync(game, user, 5, "great", true);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(5, second.Rating);
        Assert.True(second.Purchased);
        Assert.NotNull(second.UpdatedAtUtc);
        Assert.Equal(1, (await repo.GetStatsAsync(game)).Count);
    }

    [SkippableFact]
    public async Task The_unique_index_allows_one_review_per_game_and_user_even_under_concurrency()
    {
        var repo = await NewRepo();
        var game = Guid.NewGuid(); var user = Guid.NewGuid();

        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => repo.UpsertAsync(game, user, 1 + i % 5, "c" + i, null)));

        var (items, total) = await repo.GetPageByGameAsync(game, 0, 20, true, null);
        Assert.Equal(1, total);
        Assert.Single(items);
    }

    [SkippableFact]
    public async Task Stats_count_only_visible_reviews_and_average_them()
    {
        var repo = await NewRepo();
        var game = Guid.NewGuid();
        await repo.UpsertAsync(game, Guid.NewGuid(), 4, null, null);
        var removed = await repo.UpsertAsync(game, Guid.NewGuid(), 1, "spam", null);
        await repo.UpsertAsync(game, Guid.NewGuid(), 2, null, null);
        await repo.ModerateAsync(game, removed.Id, new ReviewModeration(ModerationReasons.Spam, "ad", Guid.NewGuid(), DateTime.UtcNow));

        var (count, average) = await repo.GetStatsAsync(game);
        Assert.Equal(2, count);
        Assert.Equal(3d, average);

        var all = await repo.GetAllStatsAsync();
        Assert.Equal(2, all[game].Count);
        Assert.Equal((0L, 0d), await repo.GetStatsAsync(Guid.NewGuid()));
    }

    [SkippableFact]
    public async Task Moderation_hides_a_review_from_the_public_list_and_restore_brings_it_back()
    {
        var repo = await NewRepo();
        var game = Guid.NewGuid(); var author = Guid.NewGuid();
        var review = await repo.UpsertAsync(game, author, 2, "bad", null);

        var moderated = await repo.ModerateAsync(game, review.Id, new ReviewModeration(ModerationReasons.Offensive, "rude", Guid.NewGuid(), DateTime.UtcNow));
        Assert.Equal(ReviewStatus.Removed, moderated!.Status);
        Assert.Equal(ModerationReasons.Offensive, moderated.Moderation!.ReasonCode);
        Assert.Equal(0, (await repo.GetPageByGameAsync(game, 0, 10, false, null)).Total);
        Assert.Equal(1, (await repo.GetPageByGameAsync(game, 0, 10, true, null)).Total);

        var restored = await repo.RestoreAsync(game, review.Id);
        Assert.Equal(ReviewStatus.Visible, restored!.Status);
        Assert.Null(restored.Moderation);
        Assert.Equal(1, (await repo.GetPageByGameAsync(game, 0, 10, false, null)).Total);

        Assert.Null(await repo.ModerateAsync(game, Guid.NewGuid(), new ReviewModeration("Spam", null, Guid.NewGuid(), DateTime.UtcNow)));
        Assert.Null(await repo.RestoreAsync(game, Guid.NewGuid()));
    }

    [SkippableFact]
    public async Task The_page_excludes_the_viewers_own_review_so_the_service_can_put_it_first()
    {
        var repo = await NewRepo();
        var game = Guid.NewGuid(); var me = Guid.NewGuid();
        await repo.UpsertAsync(game, me, 5, "mine", null);
        for (var i = 0; i < 3; i++) await repo.UpsertAsync(game, Guid.NewGuid(), 3, null, null);

        var (items, total) = await repo.GetPageByGameAsync(game, 0, 2, false, me);

        Assert.Equal(3, total);
        Assert.Equal(2, items.Count);
        Assert.DoesNotContain(items, r => r.UserId == me);
        Assert.NotNull(await repo.GetByUserAsync(game, me));
        Assert.Null(await repo.GetByUserAsync(game, Guid.NewGuid()));
    }

    [SkippableFact]
    public async Task Mark_purchased_flips_the_tag_once_and_delete_removes_the_review()
    {
        var repo = await NewRepo();
        var game = Guid.NewGuid(); var user = Guid.NewGuid();
        var review = await repo.UpsertAsync(game, user, 4, null, false);

        Assert.True(await repo.MarkPurchasedAsync(game, user));
        Assert.False(await repo.MarkPurchasedAsync(game, user)); // already true: nothing changes
        Assert.False(await repo.MarkPurchasedAsync(game, Guid.NewGuid()));
        Assert.True((await repo.GetByIdAsync(game, review.Id))!.Purchased);

        Assert.True(await repo.DeleteAsync(game, user));
        Assert.False(await repo.DeleteAsync(game, user));
        Assert.Null(await repo.GetByIdAsync(game, review.Id));
    }
}
