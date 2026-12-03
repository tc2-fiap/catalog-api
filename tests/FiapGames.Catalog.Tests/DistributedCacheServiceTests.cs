using FiapGames.Catalog.Api.Application.Abstractions;
using FiapGames.Catalog.Api.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FiapGames.Catalog.Tests;

public class DistributedCacheServiceTests
{
    private sealed record Sample(int Id, string Name);

    private static DistributedCacheService WithRealCache() => new(
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
        Substitute.For<ILogger<DistributedCacheService>>(), Substitute.For<IBusinessMetrics>());

    [Fact]
    public async Task SetThenGet_RoundTripsTheValue()
    {
        var sut = WithRealCache();

        await sut.SetAsync("k", new Sample(1, "a"), TimeSpan.FromMinutes(1));

        Assert.Equal(new Sample(1, "a"), await sut.GetAsync<Sample>("k"));
    }

    [Fact]
    public async Task Get_OnMiss_ReturnsNull() =>
        Assert.Null(await WithRealCache().GetAsync<Sample>("absent"));

    [Fact]
    public async Task Remove_MakesTheKeyAMiss()
    {
        var sut = WithRealCache();
        await sut.SetAsync("k", new Sample(1, "a"), TimeSpan.FromMinutes(1));

        await sut.RemoveAsync("k");

        Assert.Null(await sut.GetAsync<Sample>("k"));
    }

    [Fact]
    public async Task WhenTheBackendThrows_AllOperationsDegradeInsteadOfFailing()
    {
        var backend = Substitute.For<IDistributedCache>();
        backend.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException("redis down"));
        backend.SetAsync(default!, default!, default!, default).ThrowsAsyncForAnyArgs(new TimeoutException("redis down"));
        backend.RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException("redis down"));
        var sut = new DistributedCacheService(backend, Substitute.For<ILogger<DistributedCacheService>>(), Substitute.For<IBusinessMetrics>());

        Assert.Null(await sut.GetAsync<Sample>("k"));
        await sut.SetAsync("k", new Sample(1, "a"), TimeSpan.FromMinutes(1));
        await sut.RemoveAsync("k");
    }

    [Fact]
    public async Task AfterAFailure_TheBackendIsSkippedUntilTheCoolDownExpires()
    {
        var backend = Substitute.For<IDistributedCache>();
        backend.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException("redis down"));
        var clock = new FakeTimeProvider();
        var sut = new DistributedCacheService(backend, Substitute.For<ILogger<DistributedCacheService>>(), Substitute.For<IBusinessMetrics>(), clock);

        await sut.GetAsync<Sample>("a");   // fails -> breaker trips
        await sut.GetAsync<Sample>("b");   // skipped, no backend call
        await sut.SetAsync("c", new Sample(1, "x"), TimeSpan.FromMinutes(1));   // skipped too
        await backend.Received(1).GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await backend.DidNotReceiveWithAnyArgs().SetAsync(default!, default!, default!, default);

        clock.Advance(TimeSpan.FromSeconds(16));
        await sut.GetAsync<Sample>("d");   // cool-down over -> backend retried
        await backend.Received(2).GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Get_CountsAHit_AMiss_AndAnErrorWhenTheBackendFails()
    {
        var metrics = Substitute.For<IBusinessMetrics>();
        var sut = new DistributedCacheService(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            Substitute.For<ILogger<DistributedCacheService>>(), metrics);
        await sut.SetAsync("k", new Sample(1, "a"), TimeSpan.FromMinutes(1));

        await sut.GetAsync<Sample>("absent");
        await sut.GetAsync<Sample>("k");
        await sut.GetAsync<Sample>("k");

        metrics.Received(1).CacheLookup(CacheResult.Miss);
        metrics.Received(2).CacheLookup(CacheResult.Hit);
        metrics.DidNotReceive().CacheLookup(CacheResult.Error);

        var backend = Substitute.For<IDistributedCache>();
        backend.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException("redis down"));
        var failing = Substitute.For<IBusinessMetrics>();
        var down = new DistributedCacheService(backend, Substitute.For<ILogger<DistributedCacheService>>(), failing);

        Assert.Null(await down.GetAsync<Sample>("k"));   // the failure itself
        Assert.Null(await down.GetAsync<Sample>("k"));   // skipped during the cool-down

        failing.Received(2).CacheLookup(CacheResult.Error);
        failing.DidNotReceive().CacheLookup(CacheResult.Hit);
        failing.DidNotReceive().CacheLookup(CacheResult.Miss);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
