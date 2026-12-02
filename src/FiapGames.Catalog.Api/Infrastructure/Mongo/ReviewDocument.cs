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

    /// <summary>Null on documents written before the field existed, and when orders-api could not be asked.</summary>
    public bool? Purchased { get; set; }

    /// <summary>"Visible" or "Removed"; absent (older documents) means visible.</summary>
    public string? Status { get; set; }

    public string? ModerationReasonCode { get; set; }

    public string? ModerationNote { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid? ModeratedByUserId { get; set; }

    public DateTime? ModeratedAtUtc { get; set; }
}
