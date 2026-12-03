using System.Text;
using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Infrastructure.Telemetry;
using Prometheus;

namespace FiapGames.Catalog.Tests;

public class PrometheusBusinessMetricsTests
{
    private static async Task<string> Export(CollectorRegistry registry)
    {
        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static (PrometheusBusinessMetrics Metrics, CollectorRegistry Registry) Create()
    {
        var registry = Metrics.NewCustomRegistry();
        return (new PrometheusBusinessMetrics(Metrics.WithCustomRegistry(registry)), registry);
    }

    [Fact]
    public async Task Every_series_exists_at_zero_before_the_first_event()
    {
        var (_, registry) = Create();

        var text = await Export(registry);

        foreach (var result in Enum.GetValues<CacheResult>())
            Assert.Contains($"fiapgames_catalog_cache_requests_total{{result=\"{PrometheusBusinessMetrics.Label(result)}\"}} 0", text);
        foreach (var action in Enum.GetValues<ReviewAction>())
            Assert.Contains($"fiapgames_catalog_reviews_total{{action=\"{PrometheusBusinessMetrics.Label(action)}\"}} 0", text);
    }

    [Fact]
    public async Task An_event_increments_only_its_own_series()
    {
        var (metrics, registry) = Create();

        metrics.CacheLookup(CacheResult.Hit);
        metrics.CacheLookup(CacheResult.Hit);
        metrics.CacheLookup(CacheResult.Error);
        metrics.ReviewChanged(ReviewAction.Updated);

        var text = await Export(registry);
        Assert.Contains("fiapgames_catalog_cache_requests_total{result=\"hit\"} 2", text);
        Assert.Contains("fiapgames_catalog_cache_requests_total{result=\"error\"} 1", text);
        Assert.Contains("fiapgames_catalog_cache_requests_total{result=\"miss\"} 0", text);
        Assert.Contains("fiapgames_catalog_reviews_total{action=\"updated\"} 1", text);
        Assert.Contains("fiapgames_catalog_reviews_total{action=\"created\"} 0", text);
    }

    [Fact]
    public void Labels_are_distinct_and_lowercase()
    {
        var labels = Enum.GetValues<CacheResult>().Select(PrometheusBusinessMetrics.Label).ToList();
        var actions = Enum.GetValues<ReviewAction>().Select(PrometheusBusinessMetrics.Label).ToList();

        Assert.All(labels.Concat(actions), l => Assert.Matches("^[a-z_]+$", l));
        Assert.Equal(labels.Count, labels.Distinct().Count());
        Assert.Equal(actions.Count, actions.Distinct().Count());
    }
}
