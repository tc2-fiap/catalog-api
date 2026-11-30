using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using MongoDB.Driver;

namespace FiapGames.Catalog.Api.Infrastructure.Mongo;

public sealed class ReviewRepository : IReviewRepository
{
    public const string CollectionName = "game_reviews";

    private readonly IMongoCollection<ReviewDocument> _collection;

    public ReviewRepository(IMongoDatabase database)
    {
        _collection = database.GetCollection<ReviewDocument>(CollectionName);
    }

    public async Task<GameReview> UpsertAsync(Guid gameId, Guid userId, int rating, string? comment, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var filter = Builders<ReviewDocument>.Filter.Where(d => d.GameId == gameId && d.UserId == userId);

        // One atomic round-trip: $set the mutable fields every time, and only
        // on first insert assign the id / createdAt. A second save by the same
        // user keeps the original id and CreatedAtUtc, bumping UpdatedAtUtc.
        var update = Builders<ReviewDocument>.Update
            .Set(d => d.Rating, rating)
            .Set(d => d.Comment, comment)
            .Set(d => d.UpdatedAtUtc, now)
            .SetOnInsert(d => d.Id, Guid.NewGuid())
            .SetOnInsert(d => d.CreatedAtUtc, now);

        var document = await _collection.FindOneAndUpdateAsync(
            filter,
            update,
            new FindOneAndUpdateOptions<ReviewDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
            cancellationToken);

        return ToDomain(document);
    }

    public async Task<PagedResult<GameReview>> GetPagedByGameAsync(Guid gameId, PagedRequest request, CancellationToken cancellationToken = default)
    {
        var filter = Builders<ReviewDocument>.Filter.Eq(d => d.GameId, gameId);

        var total = await _collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        var documents = await _collection.Find(filter)
            .SortByDescending(d => d.CreatedAtUtc)
            .Skip(request.Skip)
            .Limit(request.PageSize ?? 10)
            .ToListAsync(cancellationToken);

        return new PagedResult<GameReview>(documents.Select(ToDomain).ToList(), total, request.Page ?? 1, request.PageSize ?? 10);
    }

    public async Task<(long Count, double Average)> GetStatsAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        var stats = await _collection.Aggregate()
            .Match(d => d.GameId == gameId)
            .Group(d => d.GameId, g => new { Count = g.LongCount(), Average = g.Average(x => x.Rating) })
            .FirstOrDefaultAsync(cancellationToken);

        return stats is null ? (0, 0) : (stats.Count, stats.Average);
    }

    public async Task<bool> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        var result = await _collection.DeleteOneAsync(d => d.GameId == gameId && d.UserId == userId, cancellationToken);
        return result.DeletedCount > 0;
    }

    /// <summary>Unique (game, user) key backs the one-review-per-user rule; the second index serves the per-game list.</summary>
    public static async Task EnsureIndexesAsync(IMongoDatabase database, CancellationToken cancellationToken = default)
    {
        var collection = database.GetCollection<ReviewDocument>(CollectionName);
        var keys = Builders<ReviewDocument>.IndexKeys;

        await collection.Indexes.CreateManyAsync(
        [
            new CreateIndexModel<ReviewDocument>(
                keys.Ascending(d => d.GameId).Ascending(d => d.UserId),
                new CreateIndexOptions { Unique = true, Name = "ux_game_user" }),
            new CreateIndexModel<ReviewDocument>(
                keys.Ascending(d => d.GameId).Descending(d => d.CreatedAtUtc),
                new CreateIndexOptions { Name = "ix_game_created" })
        ], cancellationToken);
    }

    private static GameReview ToDomain(ReviewDocument d) =>
        new(d.Id, d.GameId, d.UserId, d.Rating, d.Comment, d.CreatedAtUtc, d.UpdatedAtUtc);
}
