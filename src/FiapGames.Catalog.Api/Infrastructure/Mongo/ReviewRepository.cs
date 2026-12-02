using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Domain;
using MongoDB.Driver;

namespace FiapGames.Catalog.Api.Infrastructure.Mongo;

public sealed class ReviewRepository : IReviewRepository
{
    public const string CollectionName = "game_reviews";

    private const string Removed = nameof(ReviewStatus.Removed);
    private const string Visible = nameof(ReviewStatus.Visible);

    private readonly IMongoCollection<ReviewDocument> _collection;

    public ReviewRepository(IMongoDatabase database)
    {
        _collection = database.GetCollection<ReviewDocument>(CollectionName);
    }

    /// <summary>A review counts and is listed unless an admin removed it. Documents without the field are visible.</summary>
    private static FilterDefinition<ReviewDocument> VisibleOnly =>
        Builders<ReviewDocument>.Filter.Ne(d => d.Status, Removed);

    public async Task<GameReview> UpsertAsync(Guid gameId, Guid userId, int rating, string? comment, bool? purchased, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var filter = Builders<ReviewDocument>.Filter.Where(d => d.GameId == gameId && d.UserId == userId);

        // One atomic round-trip: $set the mutable fields every time, and only
        // on first insert assign the id / createdAt. A second save by the same
        // user keeps the original id and CreatedAtUtc, bumping UpdatedAtUtc.
        var update = Builders<ReviewDocument>.Update
            .Set(d => d.Rating, rating)
            .Set(d => d.Comment, comment)
            .Set(d => d.Purchased, purchased)
            .Set(d => d.UpdatedAtUtc, now)
            .SetOnInsert(d => d.Id, Guid.NewGuid())
            .SetOnInsert(d => d.Status, Visible)
            .SetOnInsert(d => d.CreatedAtUtc, now);

        var document = await _collection.FindOneAndUpdateAsync(
            filter,
            update,
            new FindOneAndUpdateOptions<ReviewDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
            cancellationToken);

        return ToDomain(document);
    }

    public async Task<GameReview?> GetByUserAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        var document = await _collection.Find(d => d.GameId == gameId && d.UserId == userId).FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : ToDomain(document);
    }

    public async Task<GameReview?> GetByIdAsync(Guid gameId, Guid reviewId, CancellationToken cancellationToken = default)
    {
        var document = await _collection.Find(d => d.GameId == gameId && d.Id == reviewId).FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : ToDomain(document);
    }

    public async Task<(IReadOnlyList<GameReview> Items, long Total)> GetPageByGameAsync(Guid gameId, int skip, int take, bool includeRemoved, Guid? excludeUserId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<ReviewDocument>.Filter.Eq(d => d.GameId, gameId);
        if (!includeRemoved)
            filter &= VisibleOnly;
        if (excludeUserId is { } excluded)
            filter &= Builders<ReviewDocument>.Filter.Ne(d => d.UserId, excluded);

        var total = await _collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        if (take <= 0)
            return ([], total); // Limit(0) would mean "no limit" in MongoDB

        var documents = await _collection.Find(filter)
            .SortByDescending(d => d.CreatedAtUtc)
            .Skip(Math.Max(0, skip))
            .Limit(take)
            .ToListAsync(cancellationToken);

        return (documents.Select(ToDomain).ToList(), total);
    }

    public async Task<(long Count, double Average)> GetStatsAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        var stats = await _collection.Aggregate()
            .Match(Builders<ReviewDocument>.Filter.Eq(d => d.GameId, gameId) & VisibleOnly)
            .Group(d => d.GameId, g => new { Count = g.LongCount(), Average = g.Average(x => x.Rating) })
            .FirstOrDefaultAsync(cancellationToken);

        return stats is null ? (0, 0) : (stats.Count, stats.Average);
    }

    public async Task<IReadOnlyDictionary<Guid, (long Count, double Average)>> GetAllStatsAsync(CancellationToken cancellationToken = default)
    {
        var stats = await _collection.Aggregate()
            .Match(VisibleOnly)
            .Group(d => d.GameId, g => new { GameId = g.Key, Count = g.LongCount(), Average = g.Average(x => x.Rating) })
            .ToListAsync(cancellationToken);

        return stats.ToDictionary(s => s.GameId, s => (s.Count, s.Average));
    }

    public async Task<bool> MarkPurchasedAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        var result = await _collection.UpdateOneAsync(
            d => d.GameId == gameId && d.UserId == userId && d.Purchased != true,
            Builders<ReviewDocument>.Update.Set(d => d.Purchased, true),
            cancellationToken: cancellationToken);

        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        var result = await _collection.DeleteOneAsync(d => d.GameId == gameId && d.UserId == userId, cancellationToken);
        return result.DeletedCount > 0;
    }

    public async Task<GameReview?> ModerateAsync(Guid gameId, Guid reviewId, ReviewModeration moderation, CancellationToken cancellationToken = default)
    {
        var update = Builders<ReviewDocument>.Update
            .Set(d => d.Status, Removed)
            .Set(d => d.ModerationReasonCode, moderation.ReasonCode)
            .Set(d => d.ModerationNote, moderation.Note)
            .Set(d => d.ModeratedByUserId, moderation.ModeratedByUserId)
            .Set(d => d.ModeratedAtUtc, moderation.ModeratedAtUtc);

        var document = await _collection.FindOneAndUpdateAsync(
            d => d.GameId == gameId && d.Id == reviewId,
            update,
            new FindOneAndUpdateOptions<ReviewDocument> { ReturnDocument = ReturnDocument.After },
            cancellationToken);

        return document is null ? null : ToDomain(document);
    }

    public async Task<GameReview?> RestoreAsync(Guid gameId, Guid reviewId, CancellationToken cancellationToken = default)
    {
        var update = Builders<ReviewDocument>.Update
            .Set(d => d.Status, Visible)
            .Unset(d => d.ModerationReasonCode)
            .Unset(d => d.ModerationNote)
            .Unset(d => d.ModeratedByUserId)
            .Unset(d => d.ModeratedAtUtc);

        var document = await _collection.FindOneAndUpdateAsync(
            d => d.GameId == gameId && d.Id == reviewId,
            update,
            new FindOneAndUpdateOptions<ReviewDocument> { ReturnDocument = ReturnDocument.After },
            cancellationToken);

        return document is null ? null : ToDomain(document);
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

    private static GameReview ToDomain(ReviewDocument d) => new(
        d.Id, d.GameId, d.UserId, d.Rating, d.Comment, d.CreatedAtUtc, d.UpdatedAtUtc,
        d.Purchased,
        d.Status == Removed ? ReviewStatus.Removed : ReviewStatus.Visible,
        d.Status == Removed && d.ModerationReasonCode is not null && d.ModeratedByUserId is not null && d.ModeratedAtUtc is not null
            ? new ReviewModeration(d.ModerationReasonCode, d.ModerationNote, d.ModeratedByUserId.Value, d.ModeratedAtUtc.Value)
            : null);
}
