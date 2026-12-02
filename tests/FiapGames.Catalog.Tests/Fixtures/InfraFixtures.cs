using FiapGames.Catalog.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using Testcontainers.MongoDb;
using Testcontainers.PostgreSql;

namespace FiapGames.Catalog.Tests.Fixtures;

/// <summary>A real Postgres, started once per collection. Without Docker the integration tests are skipped with a message.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string? UnavailableReason { get; private set; }

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(5432);

    public string ConnectionString => _container?.GetConnectionString() ?? throw new InvalidOperationException(UnavailableReason);

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
            await _container.StartAsync();
            await using var db = NewContext();
            await db.Database.MigrateAsync(); // every migration, from an empty database
        }
        catch (Exception ex)
        {
            UnavailableReason = "Docker/Postgres is not available for the integration tests: " + ex.Message;
        }
    }

    public GamesDbContext NewContext() =>
        new(new DbContextOptionsBuilder<GamesDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public void SkipIfUnavailable() => Skip.If(UnavailableReason is not null, UnavailableReason);
}

/// <summary>A real MongoDB (no authentication), for the review repository and the API.</summary>
public sealed class MongoFixture : IAsyncLifetime
{
    private MongoDbContainer? _container;

    public string? UnavailableReason { get; private set; }

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(27017);

    public async Task InitializeAsync()
    {
        try
        {
            BsonSerializer.TryRegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
            _container = new MongoDbBuilder().WithImage("mongo:7").WithUsername(string.Empty).WithPassword(string.Empty).Build();
            await _container.StartAsync();
        }
        catch (Exception ex)
        {
            UnavailableReason = "Docker/MongoDB is not available for the integration tests: " + ex.Message;
        }
    }

    /// <summary>A fresh, empty database: tests do not see each other's reviews.</summary>
    public IMongoDatabase NewDatabase() =>
        new MongoClient($"mongodb://{Host}:{Port}").GetDatabase("t" + Guid.NewGuid().ToString("N"));

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public void SkipIfUnavailable() => Skip.If(UnavailableReason is not null, UnavailableReason);
}

[CollectionDefinition(Name)]
public sealed class InfraCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<MongoFixture>
{
    public const string Name = "infra";
}
