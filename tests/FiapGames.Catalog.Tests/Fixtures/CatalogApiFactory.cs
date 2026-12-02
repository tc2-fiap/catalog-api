using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using FiapGames.Catalog.Api.Infrastructure.Persistence;
using FiapGames.Shared.Infrastructure.Auth;
using FiapGames.Shared.Infrastructure.Settings;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FiapGames.Catalog.Tests.Fixtures;

/// <summary>
/// What orders-api, users-api and the exchange-rate providers would answer. The real HTTP clients of catalog-api still run
/// (OrdersApiPurchaseChecker, UsersApiDirectory, the quotation providers); only the network below them is replaced.
/// </summary>
public sealed class FakeUpstreams : HttpMessageHandler
{
    public HashSet<Guid> Purchased { get; } = [];

    public Dictionary<Guid, string> Names { get; } = [];

    public bool OrdersDown { get; set; }

    public decimal? UsdBrl { get; set; } = 5.25m;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;

        if (path.StartsWith("/api/orders/purchased/", StringComparison.Ordinal))
        {
            if (OrdersDown) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var game = Guid.Parse(path[(path.LastIndexOf('/') + 1)..]);
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { purchased = Purchased.Contains(game) }) });
        }

        if (path == "/api/users/names")
        {
            var ids = (request.RequestUri.Query.Split("ids=")[1]).Split(',').Select(Guid.Parse);
            var found = ids.Where(Names.ContainsKey).Select(i => new { id = i, displayName = Names[i] });
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(found) });
        }

        if (path.EndsWith("/v1/latest", StringComparison.Ordinal) || path.EndsWith("/latest/USD", StringComparison.Ordinal) || path.Contains("latest", StringComparison.Ordinal))
        {
            if (UsdBrl is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { rates = new Dictionary<string, decimal> { ["BRL"] = UsdBrl.Value } }) });
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

/// <summary>
/// The real catalog-api (Program.cs, endpoints, authentication, migrations, MongoDB indexes) in memory against the fixtures'
/// Postgres and MongoDB. RabbitMQ is replaced by MassTransit's in-memory test harness; the in-memory distributed cache the
/// service falls back to without Redis is used as is.
/// </summary>
public sealed class CatalogApiFactory : WebApplicationFactory<Program>
{
    private readonly PostgresFixture _postgres;
    private readonly MongoFixture _mongo;
    private readonly string _privatePem;
    private readonly string _publicPem;

    public FakeUpstreams Upstreams { get; } = new();

    public CatalogApiFactory(PostgresFixture postgres, MongoFixture mongo)
    {
        _postgres = postgres;
        _mongo = mongo;
        using var rsa = RSA.Create(2048);
        _privatePem = rsa.ExportPkcs8PrivateKeyPem();
        _publicPem = rsa.ExportSubjectPublicKeyInfoPem();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("Postgres:Host", _postgres.Host);
        builder.UseSetting("Postgres:Port", _postgres.Port.ToString());
        builder.UseSetting("Postgres:Database", "postgres");
        builder.UseSetting("Postgres:Username", "postgres");
        builder.UseSetting("Postgres:Password", "postgres");
        builder.UseSetting("Postgres:SearchPath", "public");
        builder.UseSetting("Mongo:Host", _mongo.Host);
        builder.UseSetting("Mongo:Port", _mongo.Port.ToString());
        builder.UseSetting("Mongo:Database", "t" + Guid.NewGuid().ToString("N"));
        builder.UseSetting("Jwt:PublicKeyPem", _publicPem);
        builder.UseSetting("Jwt:PrivateKeyPem", _privatePem);
        builder.UseSetting("Jwt:Issuer", "FiapGames");
        builder.UseSetting("Jwt:Audience", "FiapGames.Client");

        builder.ConfigureTestServices(services =>
        {
            RemoveRabbitMqBus(services);
            services.AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<FiapGames.Catalog.Api.Consumers.TokenRevokedConsumer>();
                x.AddConsumer<FiapGames.Catalog.Api.Consumers.GameReviewsChangedConsumer>();
                x.AddConsumer<FiapGames.Catalog.Api.Consumers.OrderPaidConsumer>();
            });

            services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => Upstreams));
        });
    }

    // MassTransit 8.3 has no public "remove my registration": drop every descriptor it added so the harness can register
    // the same consumers on an in-memory bus instead of RabbitMQ.
    private static void RemoveRabbitMqBus(IServiceCollection services)
    {
        var mt = services.Where(d =>
            (d.ServiceType.Assembly.GetName().Name?.StartsWith("MassTransit", StringComparison.Ordinal) ?? false)
            || (d.ImplementationType?.Assembly.GetName().Name?.StartsWith("MassTransit", StringComparison.Ordinal) ?? false)).ToList();
        foreach (var descriptor in mt)
            services.Remove(descriptor);
    }

    public string Token(Guid userId, string role = "Player")
    {
        var settings = Options.Create(new JwtSettings
        {
            PrivateKeyPem = _privatePem, PublicKeyPem = _publicPem, Issuer = "FiapGames", Audience = "FiapGames.Client", ExpiryMinutes = 30
        });
        return new JwtTokenService(settings).GenerateToken(userId, $"{userId:N}@test.local", role);
    }

    public HttpClient ClientFor(Guid userId, string role = "Player")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(userId, role));
        return client;
    }
}
