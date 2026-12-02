namespace FiapGames.Contracts;

// Fixed event contract — see instructions.md §8 and notes.md 108. Published by catalog-api after a review of a game
// is saved, deleted, removed by moderation or restored, and consumed by catalog-api itself, which recomputes the
// game's rating from the reviews in MongoDB. It carries no rating on purpose: the consumer always recomputes from
// the source, so a duplicate or reordered delivery cannot leave a wrong value behind. Not a purchase-flow event.
public sealed record GameReviewsChangedEvent(Guid GameId);
