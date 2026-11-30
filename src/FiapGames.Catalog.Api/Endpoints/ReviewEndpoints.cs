using System.Security.Claims;
using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Shared.Infrastructure.Extensions;
using FiapGames.Shared.Kernel.Pagination;
using FluentValidation;

namespace FiapGames.Catalog.Api.Endpoints;

public static class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/catalog/{gameId:guid}/reviews").WithTags("Reviews").RequireAuthorization();

        group.MapGet("/", async (
            Guid gameId,
            [AsParameters] PagedRequest request,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            var result = await service.GetPagedAsync(gameId, request, cancellationToken);
            return result.ToHttpResult();
        });

        group.MapGet("/summary", async (Guid gameId, IReviewService service, CancellationToken cancellationToken) =>
        {
            var result = await service.GetSummaryAsync(gameId, cancellationToken);
            return result.ToHttpResult();
        });

        // "mine": the caller's own review, addressed by who they are, never by
        // an id they could forge — PUT is idempotent (create or overwrite).
        group.MapPut("/mine", async (
            Guid gameId,
            UpsertReviewRequest request,
            ClaimsPrincipal user,
            IValidator<UpsertReviewRequest> validator,
            IReviewService service,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(user, out var userId))
                return Results.Unauthorized();

            var validation = await validator.ValidateAsync(request, cancellationToken);
            if (!validation.IsValid)
                return Results.ValidationProblem(validation.ToDictionary());

            var result = await service.UpsertAsync(gameId, userId, request, cancellationToken);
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

        return endpoints;
    }

    private static bool TryGetUserId(ClaimsPrincipal user, out Guid userId)
    {
        var sub = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return Guid.TryParse(sub, out userId);
    }
}
