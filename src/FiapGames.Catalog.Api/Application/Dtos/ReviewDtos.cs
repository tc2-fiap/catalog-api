namespace FiapGames.Catalog.Api.Application.Dtos;

public sealed record UpsertReviewRequest(int Rating, string? Comment);

public sealed record ReviewResponse(
    Guid Id,
    Guid GameId,
    Guid UserId,
    int Rating,
    string? Comment,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc)
{
    public static ReviewResponse FromDomain(Domain.GameReview review) => new(
        review.Id,
        review.GameId,
        review.UserId,
        review.Rating,
        review.Comment,
        review.CreatedAtUtc,
        review.UpdatedAtUtc);
}

public sealed record ReviewSummaryResponse(Guid GameId, long ReviewCount, double AverageRating);
