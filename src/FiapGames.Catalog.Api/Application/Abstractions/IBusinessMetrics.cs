namespace FiapGames.Catalog.Api.Application.Abstractions;

/// <summary>
/// What the service counts for the "business" Grafana dashboard. The labels are a closed set (never a game id, a user id or
/// a search text), so the number of time series stays fixed. The Prometheus implementation lives in Infrastructure.
/// </summary>
public interface IBusinessMetrics
{
    void CacheLookup(CacheResult result);

    void ReviewChanged(ReviewAction action);
}

public enum CacheResult
{
    Hit,
    Miss,
    Error
}

public enum ReviewAction
{
    Created,
    Updated,
    Deleted
}
