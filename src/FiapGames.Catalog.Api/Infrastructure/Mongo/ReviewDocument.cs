using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace FiapGames.Catalog.Api.Infrastructure.Mongo;

/// <summary>Persistence shape of a review — kept out of Domain so the domain stays driver-free.</summary>
public sealed class ReviewDocument
{
    [BsonId]
    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid Id { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid GameId { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid UserId { get; set; }

    public int Rating { get; set; }

    public string? Comment { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }
}
