using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Services;
using FiapGames.Catalog.Api.Application.Validators;
using FiapGames.Catalog.Api.Consumers;
using FiapGames.Catalog.Api.Domain;
using FiapGames.Catalog.Api.Endpoints;
using FiapGames.Catalog.Api.Infrastructure.Caching;
using FiapGames.Catalog.Api.Infrastructure.Http;
using FiapGames.Catalog.Api.Infrastructure.Messaging;
using FiapGames.Catalog.Api.Infrastructure.Mongo;
using FiapGames.Catalog.Api.Infrastructure.Persistence;
using FiapGames.Catalog.Api.Infrastructure.Telemetry;
using FiapGames.Shared.Infrastructure.Extensions;
using FluentValidation;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using Prometheus;
using Serilog;
using Serilog.Formatting.Compact;

Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

// Do not announce the web server ("Server: Kestrel") to every client (notes.md 110).
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter()));

// Built from parts, not a single ConnectionStrings entry, so only the
// password needs to come from a Kubernetes Secret — host/port/database/
// username/schema are non-secret ConfigMap values.
var postgresConnectionString =
    $"Host={builder.Configuration["Postgres:Host"] ?? "localhost"};" +
    $"Port={builder.Configuration["Postgres:Port"] ?? "5432"};" +
    $"Database={builder.Configuration["Postgres:Database"] ?? "fiap_games"};" +
    $"Username={builder.Configuration["Postgres:Username"] ?? "catalog_role"};" +
    $"Password={builder.Configuration["Postgres:Password"]};" +
    $"Search Path={builder.Configuration["Postgres:SearchPath"] ?? "catalog"}";

builder.Services.AddDbContext<GamesDbContext>(options =>
    options.UseNpgsql(postgresConnectionString));

builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddGlobalExceptionHandling();

builder.Services.AddScoped<IGameRepository, GameRepository>();
builder.Services.AddScoped<IGameService, GameService>();
builder.Services.AddScoped<IReviewService, ReviewService>();
builder.Services.AddScoped<IReviewEventPublisher, MassTransitReviewEventPublisher>();
builder.Services.AddHostedService<RatingReconciliationService>();

// Service-to-service calls made when a review is saved or listed (notes.md 108). Short timeouts and a failure
// that degrades to "unknown" / a generic name: the catalog must keep working when orders-api or users-api is down.
builder.Services.AddHttpClient<IPurchaseChecker, OrdersApiPurchaseChecker>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Orders:BaseUrl"] ?? "http://orders-api:8080");
    client.Timeout = TimeSpan.FromSeconds(2);
});
builder.Services.AddHttpClient<IUserDirectory, UsersApiDirectory>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Users:BaseUrl"] ?? "http://users-api:8080");
    client.Timeout = TimeSpan.FromSeconds(2);
});
builder.Services.AddValidatorsFromAssemblyContaining<CreateGameRequestValidator>();

// Frankfurter tried first, ExchangeRate-API as fallback — order comes from
// IQuotationProvider registration order below. See notes.md 39.
builder.Services.AddHttpClient<FrankfurterQuotationProvider>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Quotation:FrankfurterBaseUrl"] ?? "https://api.frankfurter.dev");
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient<ExchangeRateApiQuotationProvider>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Quotation:ExchangeRateApiBaseUrl"] ?? "https://open.er-api.com");
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddScoped<IQuotationProvider>(sp => sp.GetRequiredService<FrankfurterQuotationProvider>());
builder.Services.AddScoped<IQuotationProvider>(sp => sp.GetRequiredService<ExchangeRateApiQuotationProvider>());
builder.Services.AddScoped<IQuotationService, QuotationService>();

// MongoDB (polyglot persistence): game reviews. The connection string is
// built from parts for the same reason as Postgres above — only the
// credentials come from a Secret. Standard GUID representation is pinned so
// the stored UUIDs are readable by any other driver/tool, not just .NET's.
BsonSerializer.TryRegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
var mongoUser = builder.Configuration["Mongo:Username"];
var mongoCredentials = string.IsNullOrEmpty(mongoUser)
    ? string.Empty
    : $"{Uri.EscapeDataString(mongoUser)}:{Uri.EscapeDataString(builder.Configuration["Mongo:Password"] ?? string.Empty)}@";
var mongoDatabaseName = builder.Configuration["Mongo:Database"] ?? "catalog_reviews";
var mongoConnectionString =
    $"mongodb://{mongoCredentials}{builder.Configuration["Mongo:Host"] ?? "localhost"}:{builder.Configuration["Mongo:Port"] ?? "27017"}/{mongoDatabaseName}";

builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoConnectionString));
builder.Services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(mongoDatabaseName));
builder.Services.AddScoped<IReviewRepository, ReviewRepository>();

// Redis (distributed cache) when Redis:Host is set; an in-process fallback
// otherwise so a bare `dotnet run` / the unit tests need no Redis. abortConnect
// =false: a Redis outage at boot must not stop the API — DistributedCacheService
// turns every cache failure into a plain cache miss.
var redisHost = builder.Configuration["Redis:Host"];
if (!string.IsNullOrWhiteSpace(redisHost))
{
    var redisPassword = builder.Configuration["Redis:Password"];
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration =
            $"{redisHost}:{builder.Configuration["Redis:Port"] ?? "6379"}" +
            (string.IsNullOrEmpty(redisPassword) ? string.Empty : $",password={redisPassword}") +
            ",abortConnect=false,connectTimeout=2000,syncTimeout=1000";
        options.InstanceName = "fiap-games:";
    });
}
else
{
    builder.Services.AddDistributedMemoryCache();
}
builder.Services.AddSingleton<IBusinessMetrics, PrometheusBusinessMetrics>();
builder.Services.AddSingleton<ICacheService, DistributedCacheService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "FIAP Games — Catalog API", Version = "v1" });

    var securityScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter a valid JWT token."
    };
    options.AddSecurityDefinition("Bearer", securityScheme);
    options.AddSecurityRequirement(document =>
    {
        var requirement = new OpenApiSecurityRequirement();
        requirement.Add(new OpenApiSecuritySchemeReference("Bearer", document, null), []);
        return requirement;
    });
});

builder.Services.AddHealthChecks();

// catalog-api otherwise publishes no events and consumes none — see
// notes.md 1 — this is the one exception, added purely to receive
// TokenRevokedEvent so a revoked Admin token stops working against this
// service's admin-only game-management endpoints too. Not a purchase-flow
// event, so it doesn't reopen that decision.
builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<TokenRevokedConsumer>();
    x.AddConsumer<GameReviewsChangedConsumer>();
    x.AddConsumer<OrderPaidConsumer>();

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(
            builder.Configuration["RabbitMq:Host"] ?? "localhost",
            builder.Configuration["RabbitMq:VirtualHost"] ?? "/",
            h =>
            {
                h.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
                h.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
            });

        // Explicit, service-scoped endpoint name — see orders-api's
        // Program.cs for why relying on MassTransit's default naming
        // (which ignores the namespace) is unsafe once two services
        // declare a same-named consumer class for the same event.
        cfg.ReceiveEndpoint("catalog-api-token-revoked", e =>
        {
            e.ConfigureConsumer<TokenRevokedConsumer>(context);
        });

        // catalog-api's own event: it publishes GameReviewsChangedEvent when a review changes and consumes it here
        // to recompute the game's rating asynchronously (notes.md 108).
        cfg.ReceiveEndpoint("catalog-api-reviews-changed", e =>
        {
            e.ConfigureConsumer<GameReviewsChangedConsumer>(context);
        });

        // orders-api's OrderPaidEvent, used only to turn the "bought it" tag on the buyer's existing reviews of those
        // games (notes.md 109): a deliberate, narrow exception to catalog-api consuming no purchase events (notes.md 1).
        cfg.ReceiveEndpoint("catalog-api-order-paid", e =>
        {
            e.ConfigureConsumer<OrderPaidConsumer>(context);
        });
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<GamesDbContext>();
    db.Database.Migrate();

    await ReviewRepository.EnsureIndexesAsync(scope.ServiceProvider.GetRequiredService<IMongoDatabase>());

    // Bootstrap: an empty catalog makes for an empty demo (GETTING_STARTED's
    // walkthrough browses `GET /api/catalog` immediately after cluster
    // bring-up). Idempotent — only seeds once, the same "if empty" shape as
    // users-api's admin bootstrap; a restart never re-seeds or resets
    // admin-made edits.
    if (!await db.Games.AnyAsync())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IGameRepository>();

        foreach (var game in GameSeedData.Games)
            await repository.AddAsync(game);

        await repository.SaveChangesAsync();

        Log.Information("Seeded catalog with {Count} games", GameSeedData.Games.Length);
    }
}

// Prometheus request metrics (latency histogram, count by status code).
// Deliberately the FIRST middleware, outside UseExceptionHandler: an unhandled
// exception only becomes a 500 once the exception handler has run, so metrics
// placed inside it never see that status and silently drop every 5xx -- found
// by measurement (6 real 500s absent from the error-rate panel). It also runs
// before authentication, so 401/403 are counted. The /metrics endpoint is
// cluster-internal only: Kong has no route to it and a NetworkPolicy lets
// only Prometheus reach this pod's port.
app.UseHttpMetrics();

app.UseExceptionHandler();

app.UseSerilogRequestLogging();


// The API documentation is a development aid: on by default only in Development, and switched on elsewhere with
// Swagger__Enabled=true (the standalone docker-compose files do). In the cluster it is off (notes.md 110).
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// A write authenticated only by the session cookie must carry X-Requested-With (CSRF, notes.md 111).
app.UseCookieCsrfProtection();
app.UseAuthentication();
app.UseAuthorization();

// Shared by two routes below: the bare /version (unauthenticated, reached
// only via kubectl port-forward — not under /api/* so the Ingress can't
// route to it) and /api/catalog/version (Admin-gated, reached through the
// Ingress like any other route — the admin dashboard's source for this).
// Same handler, not duplicated logic, registered at two paths because
// nothing else makes the unauthenticated one reachable from a browser.
static IResult GetVersion()
{
    var (sha, buildTime) = FiapGames.Shared.Infrastructure.BuildInfo.Read();
    return Results.Ok(new { sha, buildTime });
}

app.MapHealthChecks("/health");
app.MapMetrics();
app.MapGet("/version", GetVersion);

app.MapGameEndpoints(GetVersion);
app.MapReviewEndpoints();
app.MapQuotationEndpoints();

try
{
    app.Run();
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program;
