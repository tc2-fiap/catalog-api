namespace FiapGames.Catalog.Api.Domain;

/// <summary>
/// A player's review of a game. Lives in MongoDB, not Postgres: reviews are
/// schemaless, high-volume, append-mostly data with no relational integrity
/// to the games table (the game id is a plain reference, never a join).
/// One review per (GameId, UserId) — enforced by a unique index.
/// </summary>
/// <param name="Purchased">
/// Whether the author had bought the game when the review was last saved: true or false as orders-api said, null
/// when it could not be checked (orders-api down). Saved with the review, not recomputed on read (notes.md 108).
/// </param>
public sealed record GameReview(
    Guid Id,
    Guid GameId,
    Guid UserId,
    int Rating,
    string? Comment,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    bool? Purchased = null,
    ReviewStatus Status = ReviewStatus.Visible,
    ReviewModeration? Moderation = null);

public enum ReviewStatus
{
    Visible,
    /// <summary>Taken down by an admin: hidden from the public list and from the average, kept on record.</summary>
    Removed
}

/// <summary>Why and by whom an admin removed a review. <see cref="ReasonCode"/> is one of <see cref="ModerationReasons"/>.</summary>
public sealed record ReviewModeration(string ReasonCode, string? Note, Guid ModeratedByUserId, DateTime ModeratedAtUtc);

public static class ModerationReasons
{
    public const string Spam = "Spam";
    public const string Offensive = "Offensive";
    public const string OffTopic = "OffTopic";
    public const string Spoiler = "Spoiler";
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All = [Spam, Offensive, OffTopic, Spoiler, Other];
}
