using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FiapGames.Catalog.Tests.Fixtures;

namespace FiapGames.Catalog.Tests;

[Collection(InfraCollection.Name)]
[Trait("Category", "Integration")]
public class CatalogApiIntegrationTests : IDisposable
{
    private readonly CatalogApiFactory? _factory;

    public CatalogApiIntegrationTests(PostgresFixture postgres, MongoFixture mongo)
    {
        if (postgres.UnavailableReason is null && mongo.UnavailableReason is null)
            _factory = new CatalogApiFactory(postgres, mongo);
    }

    public void Dispose() => _factory?.Dispose();

    private CatalogApiFactory F => _factory ?? throw new Xunit.SkipException("Docker (Postgres/MongoDB) is not available for the integration tests.");

    private HttpClient Player(Guid? user = null) => F.ClientFor(user ?? Guid.NewGuid());

    private HttpClient Admin(Guid? user = null) => F.ClientFor(user ?? Guid.NewGuid(), "Admin");

    private sealed record GameDto(Guid Id, string Title, decimal Price);

    private async Task<GameDto> CreateGame(string? title = null, string genre = "RPG", decimal price = 50m)
    {
        var response = await Admin().PostAsJsonAsync("/api/catalog", new
        {
            title = title ?? "Game " + Guid.NewGuid().ToString("N")[..8], genre, platform = "PC", price,
            releaseDate = "2024-01-01", description = "d", coverImageUrl = "https://x.test/c.png"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GameDto>())!;
    }

    [SkippableFact]
    public async Task Health_and_version_are_public_and_the_catalog_needs_a_token()
    {
        var anonymous = F.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/version")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/quotations/usd-brl")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Player().GetAsync("/api/catalog/version")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().GetAsync("/api/catalog/version")).StatusCode);
    }

    [SkippableFact]
    public async Task Metrics_count_cache_lookups_and_reviews_without_exposing_who_or_what()
    {
        var game = await CreateGame("Metrics " + Guid.NewGuid().ToString("N")[..6]);
        var user = Guid.NewGuid();
        var player = Player(user);
        // Here the cache is the in-process fallback (no Redis), so hits and misses are real; the error series stays at zero.
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/catalog/{game.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/catalog/{game.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await player.PutAsJsonAsync($"/api/catalog/{game.Id}/reviews/mine", new { rating = 5, comment = "great" })).StatusCode);

        var metrics = await (await F.CreateClient().GetAsync("/metrics")).Content.ReadAsStringAsync();

        Assert.Matches(@"fiapgames_catalog_cache_requests_total\{result=""hit""\} [1-9]", metrics);
        Assert.Matches(@"fiapgames_catalog_cache_requests_total\{result=""miss""\} [1-9]", metrics);
        Assert.Contains("fiapgames_catalog_cache_requests_total{result=\"error\"}", metrics);
        Assert.Matches(@"fiapgames_catalog_reviews_total\{action=""created""\} [1-9]", metrics);
        Assert.DoesNotContain(game.Id.ToString(), metrics);
        Assert.DoesNotContain(user.ToString(), metrics);
    }

    [SkippableFact]
    public async Task The_catalog_is_seeded_on_first_start_and_any_signed_in_user_can_search_it()
    {
        var page = await Player().GetFromJsonAsync<JsonElement>("/api/catalog?pageSize=5&sortBy=rating&sortDir=desc");

        Assert.True(page.GetProperty("totalCount").GetInt32() > 5);
        Assert.Equal(5, page.GetProperty("items").GetArrayLength());
    }

    [SkippableFact]
    public async Task Only_an_admin_manages_games_and_validation_and_missing_ids_are_reported()
    {
        var created = await CreateGame("Managed " + Guid.NewGuid().ToString("N")[..6]);

        Assert.Equal(HttpStatusCode.Forbidden, (await Player().PostAsJsonAsync("/api/catalog", new { title = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/catalog", new { title = "", genre = "", platform = "", price = -1, releaseDate = "2024-01-01" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Player().GetAsync($"/api/catalog/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Player().GetAsync($"/api/catalog/{Guid.NewGuid()}")).StatusCode);

        var update = new { title = created.Title + " v2", genre = "Puzzle", platform = "PC", price = 9.9m, releaseDate = "2024-02-02", description = "d2" };
        Assert.Equal(HttpStatusCode.Forbidden, (await Player().PutAsJsonAsync($"/api/catalog/{created.Id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync($"/api/catalog/{created.Id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync($"/api/catalog/{created.Id}", new { title = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().PutAsJsonAsync($"/api/catalog/{Guid.NewGuid()}", update)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Player().DeleteAsync($"/api/catalog/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Admin().DeleteAsync($"/api/catalog/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().DeleteAsync($"/api/catalog/{created.Id}")).StatusCode);
    }

    [SkippableFact]
    public async Task Search_through_the_api_filters_and_sorts()
    {
        var tag = "Srch" + Guid.NewGuid().ToString("N")[..6];
        await CreateGame(tag + " cheap", "Racing", 5m);
        await CreateGame(tag + " dear", "Racing", 95m);

        var page = await Player().GetFromJsonAsync<JsonElement>($"/api/catalog?title={tag}&genre=Racing&minPrice=1&maxPrice=100&sortBy=price&sortDir=desc");

        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        Assert.EndsWith("dear", page.GetProperty("items")[0].GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task A_review_is_saved_tagged_by_orders_api_and_listed_with_the_masked_author_name()
    {
        var game = await CreateGame();
        var user = Guid.NewGuid();
        F.Upstreams.Purchased.Add(game.Id);
        F.Upstreams.Names[user] = "Ana S.";

        var saved = await Player(user).PutAsJsonAsync($"/api/catalog/{game.Id}/reviews/mine", new { rating = 4, comment = "good" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var review = (await saved.Content.ReadFromJsonAsync<JsonElement>());
        Assert.True(review.GetProperty("purchased").GetBoolean());
        Assert.Equal(4, review.GetProperty("rating").GetInt32());

        var list = await Player(user).GetFromJsonAsync<JsonElement>($"/api/catalog/{game.Id}/reviews");
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        Assert.Equal("Ana S.", list.GetProperty("items")[0].GetProperty("authorName").GetString());

        var mine = await Player(user).GetAsync($"/api/catalog/{game.Id}/reviews/mine");
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Player().GetAsync($"/api/catalog/{game.Id}/reviews/mine")).StatusCode);

        var summary = await Player().GetFromJsonAsync<JsonElement>($"/api/catalog/{game.Id}/reviews/summary");
        Assert.Equal(1, summary.GetProperty("reviewCount").GetInt32());
        Assert.Equal(4d, summary.GetProperty("averageRating").GetDouble());
    }

    [SkippableFact]
    public async Task A_review_is_saved_with_an_unknown_tag_when_orders_api_is_down_and_validated_and_deleted()
    {
        var game = await CreateGame();
        var user = Guid.NewGuid();
        F.Upstreams.OrdersDown = true;
        try
        {
            var saved = await Player(user).PutAsJsonAsync($"/api/catalog/{game.Id}/reviews/mine", new { rating = 2, comment = "meh" });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(JsonValueKind.Null, (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("purchased").ValueKind);
        }
        finally { F.Upstreams.OrdersDown = false; }

        Assert.Equal(HttpStatusCode.BadRequest, (await Player(user).PutAsJsonAsync($"/api/catalog/{game.Id}/reviews/mine", new { rating = 9 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Player().PutAsJsonAsync($"/api/catalog/{Guid.NewGuid()}/reviews/mine", new { rating = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Player().GetAsync($"/api/catalog/{Guid.NewGuid()}/reviews")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Player(user).DeleteAsync($"/api/catalog/{game.Id}/reviews/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Player(user).DeleteAsync($"/api/catalog/{game.Id}/reviews/mine")).StatusCode);
    }

    [SkippableFact]
    public async Task Moderation_needs_an_admin_and_a_reason_and_the_author_sees_why_and_cannot_edit()
    {
        var game = await CreateGame();
        var author = Guid.NewGuid();
        var saved = await Player(author).PutAsJsonAsync($"/api/catalog/{game.Id}/reviews/mine", new { rating = 1, comment = "spammy" });
        var reviewId = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        HttpRequestMessage Delete(string json) => new(HttpMethod.Delete, $"/api/catalog/{game.Id}/reviews/{reviewId}") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

        Assert.Equal(HttpStatusCode.Forbidden, (await Player().SendAsync(Delete("""{"reasonCode":"Spam","note":"x"}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().SendAsync(Delete("""{"reasonCode":"Spam","note":""}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().SendAsync(Delete("""{"reasonCode":"Spam","note":"advertising"}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin().SendAsync(Delete("""{"reasonCode":"Spam","note":"again"}"""))).StatusCode);

        var asAuthor = await Player(author).GetFromJsonAsync<JsonElement>($"/api/catalog/{game.Id}/reviews");
        Assert.Equal("Removed", asAuthor.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.Equal("Spam", asAuthor.GetProperty("items")[0].GetProperty("moderation").GetProperty("reasonCode").GetString());
        var publicList = await Player().GetFromJsonAsync<JsonElement>($"/api/catalog/{game.Id}/reviews");
        Assert.Equal(0, publicList.GetProperty("totalCount").GetInt32());

        Assert.Equal(HttpStatusCode.Conflict, (await Player(author).PutAsJsonAsync($"/api/catalog/{game.Id}/reviews/mine", new { rating = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Player(author).DeleteAsync($"/api/catalog/{game.Id}/reviews/mine")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Player().PostAsync($"/api/catalog/{game.Id}/reviews/{reviewId}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().PostAsync($"/api/catalog/{game.Id}/reviews/{reviewId}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin().PostAsync($"/api/catalog/{game.Id}/reviews/{reviewId}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().PostAsync($"/api/catalog/{game.Id}/reviews/{Guid.NewGuid()}/restore", null)).StatusCode);
    }

    [SkippableFact]
    public async Task The_usd_brl_quotation_comes_from_the_first_provider_that_answers()
    {
        F.Upstreams.UsdBrl = 5.5m;
        var ok = await Player().GetAsync("/api/quotations/usd-brl");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(5.5m, (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("usdToBrlRate").GetDecimal());

        F.Upstreams.UsdBrl = null;
        try
        {
            // Served from the cache or, if it expired, a clean conflict, never a 5xx.
            var down = await Player().GetAsync("/api/quotations/usd-brl");
            Assert.True(down.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict);
        }
        finally { F.Upstreams.UsdBrl = 5.25m; }
    }

    [SkippableFact]
    public async Task The_session_cookie_authenticates_reads_and_a_cookie_write_needs_the_csrf_header()
    {
        var game = await CreateGame();
        var cookie = $"fiap_session={F.Token(Guid.NewGuid())}";

        var read = new HttpRequestMessage(HttpMethod.Get, $"/api/catalog/{game.Id}");
        read.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await F.CreateClient().SendAsync(read)).StatusCode);

        HttpRequestMessage Write(bool header)
        {
            var r = new HttpRequestMessage(HttpMethod.Put, $"/api/catalog/{game.Id}/reviews/mine") { Content = JsonContent.Create(new { rating = 3 }) };
            r.Headers.Add("Cookie", cookie);
            if (header) r.Headers.Add("X-Requested-With", "fiap-web");
            return r;
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await F.CreateClient().SendAsync(Write(false))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await F.CreateClient().SendAsync(Write(true))).StatusCode);
    }
}
