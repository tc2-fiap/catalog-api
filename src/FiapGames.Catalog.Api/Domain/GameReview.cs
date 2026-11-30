namespace FiapGames.Catalog.Api.Domain;

/// <summary>
/// A player's review of a game. Lives in MongoDB, not Postgres: reviews are
/// schemaless, high-volume, append-mostly data with no relational integrity
/// to the games table (the game id is a plain reference, never a join).
/// One review per (GameId, UserId) — enforced by a unique index.
/// </summary>
public sealed record GameReview(
    Guid Id,
    Guid GameId,
    Guid UserId,
    int Rating,
    string? Comment,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);
