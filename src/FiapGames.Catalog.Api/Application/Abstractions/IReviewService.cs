using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;

namespace FiapGames.Catalog.Api.Application.Abstractions;

public interface IReviewService
{
    Task<Result<ReviewResponse>> UpsertAsync(Guid gameId, Guid userId, UpsertReviewRequest request, CancellationToken cancellationToken = default);

    Task<Result<PagedResult<ReviewResponse>>> GetPagedAsync(Guid gameId, PagedRequest request, CancellationToken cancellationToken = default);

    Task<Result<ReviewSummaryResponse>> GetSummaryAsync(Guid gameId, CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);
}
