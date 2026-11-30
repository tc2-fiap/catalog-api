namespace FiapGames.Catalog.Api.Application.Abstractions;

/// <summary>
/// Thin JSON cache over <c>IDistributedCache</c> (Redis in the cluster). Every
/// method is failure-tolerant by contract: a cache outage degrades to a cache
/// miss, it never fails the request.
/// </summary>
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class;

    Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken = default) where T : class;

    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

public static class CacheServiceExtensions
{
    /// <summary>Cache-aside: return the cached value, else compute, store and return it.</summary>
    public static async Task<T> GetOrSetAsync<T>(
        this ICacheService cache,
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        CancellationToken cancellationToken = default) where T : class
    {
        var cached = await cache.GetAsync<T>(key, cancellationToken);
        if (cached is not null)
            return cached;

        var value = await factory();
        await cache.SetAsync(key, value, ttl, cancellationToken);
        return value;
    }
}
