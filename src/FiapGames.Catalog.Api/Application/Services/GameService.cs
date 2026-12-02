using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace FiapGames.Catalog.Api.Application.Services;

public sealed class GameService : IGameService
{
    private static readonly TimeSpan GameTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ListTtl = TimeSpan.FromMinutes(2);
    private const string ListVersionKey = "catalog:list:version";

    private readonly IGameRepository _repository;
    private readonly ICacheService _cache;
    private readonly ILogger<GameService> _logger;

    public GameService(IGameRepository repository, ICacheService cache, ILogger<GameService> logger)
    {
        _repository = repository;
        _cache = cache;
        _logger = logger;
    }

    public async Task<GameResponse> CreateAsync(CreateGameRequest request, CancellationToken cancellationToken = default)
    {
        var game = new Game(request.Title, request.Genre, request.Platform, request.Price, request.ReleaseDate, request.Description, request.CoverImageUrl);

        await _repository.AddAsync(game, cancellationToken);
        await _repository.SaveChangesAsync(cancellationToken);

        await InvalidateListsAsync(cancellationToken);

        _logger.LogInformation("Game {GameId} created: {Title}", game.Id, game.Title);

        return GameResponse.FromDomain(game);
    }

    public async Task<Result<GameResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var cached = await _cache.GetAsync<GameResponse>(GameKey(id), cancellationToken);
        if (cached is not null)
            return Result.Success(cached);

        var game = await _repository.GetByIdAsync(id, cancellationToken);
        if (game is null)
        {
            _logger.LogWarning("Game {GameId} not found", id);
            return Result.Failure<GameResponse>(Error.NotFound($"Game '{id}' was not found."));
        }

        var response = GameResponse.FromDomain(game);
        await _cache.SetAsync(GameKey(id), response, GameTtl, cancellationToken);
        return Result.Success(response);
    }

    public async Task<PagedResult<GameResponse>> GetPagedAsync(PagedRequest request, CancellationToken cancellationToken = default)
    {
        var paged = await _repository.GetPagedAsync(request, cancellationToken);
        var items = paged.Items.Select(GameResponse.FromDomain).ToList();
        return new PagedResult<GameResponse>(items, paged.TotalCount, paged.Page, paged.PageSize);
    }

    public async Task<PagedResult<GameResponse>> SearchAsync(
        PagedRequest request,
        string? title,
        string? genre,
        string? platform,
        decimal? minPrice,
        decimal? maxPrice,
        string? sortBy,
        string? sortDir,
        double? minRating = null,
        CancellationToken cancellationToken = default)
    {
        // The catalog list is the hot, read-heavy query. Cached per distinct
        // filter set under a version prefix: any write bumps the version, which
        // orphans every cached list at once (IDistributedCache can't delete by
        // pattern) — the orphans simply expire after ListTtl.
        var version = await _cache.GetAsync<string>(ListVersionKey, cancellationToken) ?? "0";
        var key = ListKey(version, request, title, genre, platform, minPrice, maxPrice, sortBy, sortDir, minRating);

        return await _cache.GetOrSetAsync(key, ListTtl, async () =>
        {
            var paged = await _repository.SearchPagedAsync(request, title, genre, platform, minPrice, maxPrice, sortBy, sortDir, minRating, cancellationToken);
            var items = paged.Items.Select(GameResponse.FromDomain).ToList();
            return new PagedResult<GameResponse>(items, paged.TotalCount, paged.Page, paged.PageSize);
        }, cancellationToken);
    }

    public async Task<Result<GameResponse>> UpdateAsync(Guid id, UpdateGameRequest request, CancellationToken cancellationToken = default)
    {
        var game = await _repository.GetByIdAsync(id, cancellationToken);
        if (game is null)
        {
            _logger.LogWarning("Game {GameId} not found", id);
            return Result.Failure<GameResponse>(Error.NotFound($"Game '{id}' was not found."));
        }

        game.UpdateDetails(request.Title, request.Genre, request.Platform, request.Price, request.ReleaseDate, request.Description, request.CoverImageUrl);
        _repository.Update(game);
        await _repository.SaveChangesAsync(cancellationToken);

        await _cache.RemoveAsync(GameKey(id), cancellationToken);
        await InvalidateListsAsync(cancellationToken);

        _logger.LogInformation("Game {GameId} updated", game.Id);

        return Result.Success(GameResponse.FromDomain(game));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var game = await _repository.GetByIdAsync(id, cancellationToken);
        if (game is null)
        {
            _logger.LogWarning("Game {GameId} not found", id);
            return Result.Failure(Error.NotFound($"Game '{id}' was not found."));
        }

        _repository.Remove(game);
        await _repository.SaveChangesAsync(cancellationToken);

        await _cache.RemoveAsync(GameKey(id), cancellationToken);
        await InvalidateListsAsync(cancellationToken);

        _logger.LogInformation("Game {GameId} deleted", id);

        return Result.Success();
    }

    public async Task<bool> UpdateRatingAsync(Guid id, decimal? average, int count, CancellationToken cancellationToken = default)
    {
        var game = await _repository.GetByIdAsync(id, cancellationToken);
        if (game is null)
            return false;

        if (game.RatingCount == count && game.RatingAverage == (count == 0 ? null : average))
            return true; // already what it should be: a redelivered event changes nothing

        game.SetRating(average, count);
        _repository.Update(game);
        await _repository.SaveChangesAsync(cancellationToken);

        await _cache.RemoveAsync(GameKey(id), cancellationToken);
        await InvalidateListsAsync(cancellationToken);

        _logger.LogInformation("Game {GameId} rating is now {Average} over {Count} reviews", id, average, count);
        return true;
    }

    private static string GameKey(Guid id) => $"catalog:game:{id}";

    private Task InvalidateListsAsync(CancellationToken cancellationToken) =>
        _cache.SetAsync(ListVersionKey, DateTime.UtcNow.Ticks.ToString(), TimeSpan.FromDays(1), cancellationToken);

    private static string ListKey(
        string version, PagedRequest request, string? title, string? genre, string? platform,
        decimal? minPrice, decimal? maxPrice, string? sortBy, string? sortDir, double? minRating)
    {
        // Hashed so arbitrary user-supplied filter text never becomes an
        // unbounded or odd-character Redis key.
        var raw = string.Join('|', request.Page, request.PageSize, title, genre, platform, minPrice, maxPrice, sortBy, sortDir, minRating);
        return $"catalog:list:{version}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))}";
    }
}
