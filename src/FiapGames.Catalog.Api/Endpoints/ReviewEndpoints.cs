using System.Security.Claims;
using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Shared.Infrastructure.Extensions;
using FiapGames.Shared.Kernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace FiapGames.Catalog.Api.Endpoints;

public static class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/catalog/{gameId:guid}/reviews").WithTags("Reviews").RequireAuthorization();

        // The list: each review with its author's name (resolved by users-api) and the saved "bought it" flag. The
        // viewer's own review leads page 1. An admin also gets the removed ones, with their moderation record.
        group.MapGet("/", async (
            Guid gameId,
            [AsParameters] PagedRequest request,
            ClaimsPrincipal user,
            HttpContext http,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            var result = await service.GetPagedAsync(gameId, request, ViewerOf(user, http), cancellationToken);
            return result.ToHttpResult();
        });

        group.MapGet("/summary", async (Guid gameId, IReviewService service, CancellationToken cancellationToken) =>
        {
            var result = await service.GetSummaryAsync(gameId, cancellationToken);
            return result.ToHttpResult();
        });

        // "mine": the caller's own review is written, replaced and deleted at /mine, addressed by who they are and never
        // by an id they could forge. The list above also leads with it.
        // GET: the caller's own review, including one an admin removed. The web app reads the list instead (it leads
        // with the viewer's own review), but this stays as a plain way to ask for it.
        group.MapGet("/mine", async (
            Guid gameId,
            ClaimsPrincipal user,
            HttpContext http,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            var result = await service.GetMineAsync(gameId, ViewerOf(user, http), cancellationToken);
            return result.ToHttpResult();
        });

        // PUT is idempotent (create or overwrite).
        group.MapPut("/mine", async (
            Guid gameId,
            UpsertReviewRequest request,
            ClaimsPrincipal user,
            HttpContext http,
            IValidator<UpsertReviewRequest> validator,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(user, out var userId))
                return Results.Unauthorized();

            var validation = await validator.ValidateAsync(request, cancellationToken);
            if (!validation.IsValid)
                return Results.ValidationProblem(validation.ToDictionary());

            var result = await service.UpsertAsync(gameId, userId, request, BearerToken(http), cancellationToken);
            return result.ToHttpResult();
        });

        group.MapDelete("/mine", async (
            Guid gameId,
            ClaimsPrincipal user,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(user, out var userId))
                return Results.Unauthorized();

            var result = await service.DeleteAsync(gameId, userId, cancellationToken);
            return result.ToHttpResult();
        });

        // Moderation (admin only): taking another user's review down needs a criterion and a reason.
        group.MapDelete("/{reviewId:guid}", async (
            Guid gameId,
            Guid reviewId,
            [FromBody] ModerateReviewRequest request,
            ClaimsPrincipal user,
            HttpContext http,
            IValidator<ModerateReviewRequest> validator,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(user, out var moderatorId))
                return Results.Unauthorized();

            var validation = await validator.ValidateAsync(request, cancellationToken);
            if (!validation.IsValid)
                return Results.ValidationProblem(validation.ToDictionary());

            var result = await service.ModerateAsync(gameId, reviewId, moderatorId, request, ViewerOf(user, http), cancellationToken);
            return result.ToHttpResult();
        }).RequireAuthorization(p => p.RequireRole("Admin"));

        group.MapPost("/{reviewId:guid}/restore", async (
            Guid gameId,
            Guid reviewId,
            ClaimsPrincipal user,
            HttpContext http,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            var result = await service.RestoreAsync(gameId, reviewId, ViewerOf(user, http), cancellationToken);
            return result.ToHttpResult();
        }).RequireAuthorization(p => p.RequireRole("Admin"));

        return endpoints;
    }

    private static ReviewViewer ViewerOf(ClaimsPrincipal user, HttpContext http) =>
        new(TryGetUserId(user, out var id) ? id : null, user.IsInRole("Admin"), BearerToken(http));

    /// <summary>The caller's own token, forwarded to orders-api and users-api so they can answer for that very user.</summary>
    private static string? BearerToken(HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    private static bool TryGetUserId(ClaimsPrincipal user, out Guid userId)
    {
        var sub = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return Guid.TryParse(sub, out userId);
    }
}
