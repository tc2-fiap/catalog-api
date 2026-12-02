using FiapGames.Catalog.Api.Domain;
using FiapGames.Catalog.Api.Infrastructure.Persistence;
using FiapGames.Catalog.Tests.Fixtures;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Catalog.Tests;

[Collection(InfraCollection.Name)]
[Trait("Category", "Integration")]
public class GameRepositoryIntegrationTests(PostgresFixture postgres)
{
    private async Task<(string Tag, Guid[] Ids)> Seed()
    {
        postgres.SkipIfUnavailable();
        var tag = "Zq" + Guid.NewGuid().ToString("N")[..8];
        var games = new[]
        {
            new Game($"{tag} Alpha", "RPG", "PC", 10m, new DateOnly(2020, 1, 1)),
            new Game($"{tag} Beta", "RPG", "Switch", 30m, new DateOnly(2021, 1, 1)),
            new Game($"{tag} Gamma", "Action", "PC", 20m, new DateOnly(2022, 1, 1)),
            new Game($"{tag} Delta", "Action", "PC", 40m, new DateOnly(2023, 1, 1)),
        };
        games[0].SetRating(4.5m, 10);
        games[1].SetRating(3m, 2);
        games[2].SetRating(4.5m, 3);

        await using var db = postgres.NewContext();
        var repo = new GameRepository(db);
        foreach (var g in games) await repo.AddAsync(g);
        await repo.SaveChangesAsync();
        return (tag, games.Select(g => g.Id).ToArray());
    }

    private async Task<List<string>> Titles(string tag, string? genre = null, string? platform = null, decimal? min = null, decimal? max = null, string? sortBy = null, string? sortDir = null, double? minRating = null)
    {
        await using var db = postgres.NewContext();
        var page = await new GameRepository(db).SearchPagedAsync(new PagedRequest { PageSize = 50 }, tag, genre, platform, min, max, sortBy, sortDir, minRating);
        return page.Items.Select(g => g.Title[(tag.Length + 1)..]).ToList();
    }

    [SkippableFact]
    public async Task Search_filters_by_genre_platform_and_price()
    {
        var (tag, _) = await Seed();

        Assert.Equal(4, (await Titles(tag)).Count);
        Assert.Equivalent(new[] { "Alpha", "Beta" }, await Titles(tag, genre: "RPG"));
        Assert.Equivalent(new[] { "Alpha", "Gamma", "Delta" }, await Titles(tag, platform: "PC"));
        Assert.Equivalent(new[] { "Gamma", "Beta" }, await Titles(tag, min: 15m, max: 35m));
    }

    [SkippableFact]
    public async Task Search_title_treats_percent_and_underscore_literally()
    {
        var (tag, _) = await Seed();

        Assert.Empty(await Titles(tag + "%"));
        Assert.Empty(await Titles(tag + "_"));
    }

    [SkippableFact]
    public async Task Search_sorts_by_price_title_and_rating_with_unrated_games_always_last()
    {
        var (tag, _) = await Seed();

        Assert.Equal(["Alpha", "Gamma", "Beta", "Delta"], await Titles(tag, sortBy: "price", sortDir: "asc"));
        Assert.Equal(["Delta", "Beta", "Gamma", "Alpha"], await Titles(tag, sortBy: "price", sortDir: "desc"));
        Assert.Equal(["Alpha", "Beta", "Delta", "Gamma"], await Titles(tag, sortBy: "title"));
        Assert.Equal(["Alpha", "Gamma", "Beta", "Delta"], await Titles(tag, sortBy: "rating", sortDir: "desc"));
        Assert.Equal("Delta", (await Titles(tag, sortBy: "rating", sortDir: "asc")).Last());
        Assert.Equal(4, (await Titles(tag, sortBy: "genre")).Count);
        Assert.Equal(4, (await Titles(tag, sortBy: "platform", sortDir: "desc")).Count);
    }

    [SkippableFact]
    public async Task Search_filters_by_minimum_rating()
    {
        var (tag, _) = await Seed();

        Assert.Equivalent(new[] { "Alpha", "Gamma" }, await Titles(tag, minRating: 4));
        Assert.Empty(await Titles(tag, minRating: 4.6));
    }

    [SkippableFact]
    public async Task Games_round_trip_update_and_delete()
    {
        var (_, ids) = await Seed();
        await using var db = postgres.NewContext();
        var repo = new GameRepository(db);

        var game = (await repo.GetByIdAsync(ids[0]))!;
        game.UpdateDetails("Renamed", "Puzzle", "PC", 12.5m, new DateOnly(2024, 5, 5), "d", "https://x.test/c.png");
        repo.Update(game);
        await repo.SaveChangesAsync();

        await using var db2 = postgres.NewContext();
        var reloaded = (await new GameRepository(db2).GetByIdAsync(ids[0]))!;
        Assert.Equal("Renamed", reloaded.Title);
        Assert.Equal(12.5m, reloaded.Price);
        Assert.NotNull(reloaded.UpdatedAtUtc);

        var repo2 = new GameRepository(db2);
        repo2.Remove(reloaded);
        await repo2.SaveChangesAsync();
        Assert.Null(await new GameRepository(postgres.NewContext()).GetByIdAsync(ids[0]));
    }
}
