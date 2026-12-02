using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Services;
using FiapGames.Catalog.Tests.Fixtures;
using FiapGames.Contracts;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiapGames.Catalog.Tests;

[Collection(InfraCollection.Name)]
[Trait("Category", "Integration")]
public class CatalogMessagingIntegrationTests : IDisposable
{
    private readonly CatalogApiFactory? _factory;

    public CatalogMessagingIntegrationTests(PostgresFixture postgres, MongoFixture mongo)
    {
        if (postgres.UnavailableReason is null && mongo.UnavailableReason is null)
            _factory = new CatalogApiFactory(postgres, mongo);
    }

    public void Dispose() => _factory?.Dispose();

    private CatalogApiFactory F => _factory ?? throw new Xunit.SkipException("Docker (Postgres/MongoDB) is not available for the integration tests.");

    private async Task<Guid> CreateGame()
    {
        var response = await F.ClientFor(Guid.NewGuid(), "Admin").PostAsJsonAsync("/api/catalog", new
        {
            title = "Msg " + Guid.NewGuid().ToString("N")[..8], genre = "RPG", platform = "PC", price = 10m, releaseDate = "2024-01-01"
        });
        return (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<System.Text.Json.JsonElement> Game(Guid id) =>
        await F.ClientFor(Guid.NewGuid()).GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/catalog/{id}");

    [SkippableFact]
    public async Task Saving_a_review_publishes_the_event_and_the_consumer_recomputes_the_games_rating()
    {
        var game = await CreateGame();
        var harness = F.Services.GetRequiredService<ITestHarness>();

        await F.ClientFor(Guid.NewGuid()).PutAsJsonAsync($"/api/catalog/{game}/reviews/mine", new { rating = 4 });
        await F.ClientFor(Guid.NewGuid()).PutAsJsonAsync($"/api/catalog/{game}/reviews/mine", new { rating = 2 });

        Assert.True(await harness.Consumed.Any<GameReviewsChangedEvent>(x => x.Context.Message.GameId == game));
        var rated = await WaitFor(async () => (await Game(game)).GetProperty("ratingCount").GetInt32() == 2);
        Assert.True(rated);
        Assert.Equal(3m, (await Game(game)).GetProperty("ratingAverage").GetDecimal());
    }

    [SkippableFact]
    public async Task A_paid_order_flips_the_bought_tag_of_the_buyers_existing_review()
    {
        var game = await CreateGame();
        var user = Guid.NewGuid();
        var saved = await F.ClientFor(user).PutAsJsonAsync($"/api/catalog/{game}/reviews/mine", new { rating = 5 });
        Assert.False((await saved.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("purchased").GetBoolean());

        var harness = F.Services.GetRequiredService<ITestHarness>();
        await harness.Bus.Publish(new OrderPaidEvent(Guid.NewGuid(), user, [game, game]));
        Assert.True(await harness.Consumed.Any<OrderPaidEvent>());

        var tagged = await WaitFor(async () =>
        {
            var mine = await F.ClientFor(user).GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/catalog/{game}/reviews/mine");
            return mine.GetProperty("purchased").GetBoolean();
        });
        Assert.True(tagged);
    }

    [SkippableFact]
    public async Task A_revoked_token_stops_authenticating()
    {
        var token = F.Token(Guid.NewGuid());
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        var client = F.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/catalog?pageSize=1")).StatusCode);

        var harness = F.Services.GetRequiredService<ITestHarness>();
        await harness.Bus.Publish(new TokenRevokedEvent(jwt.Id, jwt.ValidTo));
        Assert.True(await harness.Consumed.Any<TokenRevokedEvent>());

        var revoked = await WaitFor(async () => (await client.GetAsync("/api/catalog?pageSize=1")).StatusCode == HttpStatusCode.Unauthorized);
        Assert.True(revoked);
    }

    [SkippableFact]
    public async Task The_startup_reconciliation_fixes_a_rating_that_drifted_from_the_reviews()
    {
        var game = await CreateGame();
        var reviews = F.Services.CreateScope().ServiceProvider.GetRequiredService<IReviewRepository>();
        await reviews.UpsertAsync(game, Guid.NewGuid(), 5, null, null); // written without the event: the rating is stale

        var service = new RatingReconciliationService(F.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<RatingReconciliationService>.Instance);
        await service.StartAsync(CancellationToken.None);
        var fixedUp = await WaitFor(async () => (await Game(game)).GetProperty("ratingCount").GetInt32() == 1, TimeSpan.FromSeconds(20));
        await service.StopAsync(CancellationToken.None);

        Assert.True(fixedUp);
        Assert.Equal(5m, (await Game(game)).GetProperty("ratingAverage").GetDecimal());
    }

    private static async Task<bool> WaitFor(Func<Task<bool>> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            try { if (await condition()) return true; } catch (Exception) { /* not there yet */ }
            await Task.Delay(100);
        }
        return false;
    }
}
