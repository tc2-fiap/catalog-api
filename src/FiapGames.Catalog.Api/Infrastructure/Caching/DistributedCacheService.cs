using System.Text.Json;
using FiapGames.Catalog.Api.Application.Abstractions;
using Microsoft.Extensions.Caching.Distributed;

namespace FiapGames.Catalog.Api.Infrastructure.Caching;

public sealed class DistributedCacheService : ICacheService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // After a backend failure the cache is skipped for this long. Without it
    // every request would still wait out the Redis connect/sync timeouts on
    // each Get/Set (measured ~6s per request with Redis down), turning a cache
    // outage into an API slowdown instead of a plain cache miss.
    private static readonly TimeSpan CoolDown = TimeSpan.FromSeconds(15);

    private readonly IDistributedCache _cache;
    private readonly ILogger<DistributedCacheService> _logger;
    private readonly IBusinessMetrics _metrics;
    private readonly TimeProvider _time;
    private long _skipUntilTicks;

    public DistributedCacheService(IDistributedCache cache, ILogger<DistributedCacheService> logger, IBusinessMetrics metrics, TimeProvider? timeProvider = null)
    {
        _cache = cache;
        _logger = logger;
        _metrics = metrics;
        _time = timeProvider ?? TimeProvider.System;
    }

    private bool IsCoolingDown => _time.GetUtcNow().UtcTicks < Volatile.Read(ref _skipUntilTicks);

    private void TripBreaker() =>
        Volatile.Write(ref _skipUntilTicks, (_time.GetUtcNow() + CoolDown).UtcTicks);

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
    {
        if (IsCoolingDown)
        {
            // The backend is being skipped after a failure: for the hit rate that is a lookup the cache could not serve.
            _metrics.CacheLookup(CacheResult.Error);
            return null;
        }

        try
        {
            var bytes = await _cache.GetAsync(key, cancellationToken);
            var value = bytes is null ? null : JsonSerializer.Deserialize<T>(bytes, Json);
            _metrics.CacheLookup(value is null ? CacheResult.Miss : CacheResult.Hit);
            return value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Redis down, timeout, or a stale/incompatible payload: treat as a miss.
            TripBreaker();
            _metrics.CacheLookup(CacheResult.Error);
            _logger.LogWarning(ex, "Cache read failed for {CacheKey}; skipping the cache for {CoolDown}s", key, CoolDown.TotalSeconds);
            return null;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken = default) where T : class
    {
        if (IsCoolingDown)
            return;

        try
        {
            var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl };
            await _cache.SetAsync(key, JsonSerializer.SerializeToUtf8Bytes(value, Json), options, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TripBreaker();
            _logger.LogWarning(ex, "Cache write failed for {CacheKey}", key);
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (IsCoolingDown)
            return;

        try
        {
            await _cache.RemoveAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TripBreaker();
            _logger.LogWarning(ex, "Cache invalidation failed for {CacheKey}", key);
        }
    }
}
