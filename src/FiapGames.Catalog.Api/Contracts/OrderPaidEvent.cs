namespace FiapGames.Contracts;

// Fixed event contract — see instructions.md §8 and notes.md 109. Published by orders-api when an order becomes Paid;
// duplicated verbatim here (notes.md 21). catalog-api uses it for one thing only: marking the user's existing
// reviews of these games as "bought it". It is not a purchase-flow event and catalog-api answers nothing to it.
public sealed record OrderPaidEvent(Guid OrderId, Guid UserId, IReadOnlyList<Guid> GameIds);
