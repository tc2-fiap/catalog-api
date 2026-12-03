using FiapGames.Catalog.Api.Application.Abstractions;
using Prometheus;

namespace FiapGames.Catalog.Api.Infrastructure.Telemetry;

/// <summary>Counters exposed on /metrics (scraped by Prometheus, shown on the Grafana business dashboard).</summary>
public sealed class PrometheusBusinessMetrics : IBusinessMetrics
{
    private readonly Counter _cacheRequests;
    private readonly Counter _reviews;

    // A registry can be passed in so tests read their own counters; the application uses the default one (the one /metrics serves).
    public PrometheusBusinessMetrics(IMetricFactory? factory = null)
    {
        factory ??= Metrics.DefaultFactory;

        _cacheRequests = factory.CreateCounter(
            "fiapgames_catalog_cache_requests_total",
            "Cache lookups by result (hit, miss, or error when the cache backend failed or was being skipped).",
            new CounterConfiguration { LabelNames = ["result"] });
        _reviews = factory.CreateCounter(
            "fiapgames_catalog_reviews_total",
            "Game reviews written or removed by their author, by action.",
            new CounterConfiguration { LabelNames = ["action"] });

        // Every series exists from the first scrape, at zero, so rate() and "no reviews yet" both work.
        foreach (var result in Enum.GetValues<CacheResult>()) _cacheRequests.WithLabels(Label(result)).Publish();
        foreach (var action in Enum.GetValues<ReviewAction>()) _reviews.WithLabels(Label(action)).Publish();
    }

    public void CacheLookup(CacheResult result) => _cacheRequests.WithLabels(Label(result)).Inc();

    public void ReviewChanged(ReviewAction action) => _reviews.WithLabels(Label(action)).Inc();

    public static string Label(CacheResult result) => result switch
    {
        CacheResult.Hit => "hit",
        CacheResult.Miss => "miss",
        CacheResult.Error => "error",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, null)
    };

    public static string Label(ReviewAction action) => action switch
    {
        ReviewAction.Created => "created",
        ReviewAction.Updated => "updated",
        ReviewAction.Deleted => "deleted",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };
}
