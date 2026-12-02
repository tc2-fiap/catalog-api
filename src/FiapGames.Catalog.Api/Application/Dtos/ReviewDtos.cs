namespace FiapGames.Catalog.Api.Application.Dtos;

public sealed record UpsertReviewRequest(int Rating, string? Comment);

/// <summary>An admin's reason for taking a review down: a code from <c>ModerationReasons</c> and a mandatory explanation.</summary>
public sealed record ModerateReviewRequest(string ReasonCode, string? Note);

public sealed record ReviewModerationResponse(string ReasonCode, string? Note, DateTime ModeratedAtUtc);

public sealed record ReviewResponse(
    Guid Id,
    Guid GameId,
    Guid UserId,
    string AuthorName,
    int Rating,
    string? Comment,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    bool? Purchased,
    string Status,
    ReviewModerationResponse? Moderation)
{
    /// <param name="includeModeration">Only admins and the review's own author get to see why it was removed.</param>
    public static ReviewResponse FromDomain(Domain.GameReview review, string authorName, bool includeModeration) => new(
        review.Id,
        review.GameId,
        review.UserId,
        authorName,
        review.Rating,
        review.Comment,
        review.CreatedAtUtc,
        review.UpdatedAtUtc,
        review.Purchased,
        review.Status.ToString(),
        includeModeration && review.Moderation is { } m ? new ReviewModerationResponse(m.ReasonCode, m.Note, m.ModeratedAtUtc) : null);
}

public sealed record ReviewSummaryResponse(Guid GameId, long ReviewCount, double AverageRating);

/// <summary>Who is looking at the reviews: decides what the response may reveal.</summary>
public sealed record ReviewViewer(Guid? UserId, bool IsAdmin, string? AccessToken);
