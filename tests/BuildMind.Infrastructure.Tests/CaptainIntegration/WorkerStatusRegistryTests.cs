using System;
using BuildMind.API.Composition;
using Xunit;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

public sealed class WorkerStatusRegistryTests
{
    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void IdleWorkerWithRecentHeartbeatIsHealthyWithZeroOutcomes()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var registry = new WorkerStatusRegistry(clock);
        registry.Registered("generation-worker");
        Assert.False(registry.Snapshot().Items[0].Healthy); // never heard from: not healthy yet
        registry.Heartbeat("generation-worker");
        var item = registry.Snapshot().Items[0];
        Assert.True(item.Healthy);
        Assert.Equal(0, item.Successes);
        Assert.Equal(0, item.Failures);
    }

    [Fact]
    public void StaleHeartbeatIsNotHealthy()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var registry = new WorkerStatusRegistry(clock);
        registry.Heartbeat("generation-worker");
        clock.Now += WorkerStatusRegistry.StaleAfter + TimeSpan.FromSeconds(1);
        Assert.False(registry.Snapshot().Items[0].Healthy);
    }

    [Fact]
    public void FailureNewerThanTheLastSignOfLifeIsNotHealthy()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var registry = new WorkerStatusRegistry(clock);
        registry.Heartbeat("w");
        clock.Now += TimeSpan.FromSeconds(5);
        registry.Failed("w", new InvalidOperationException());
        Assert.False(registry.Snapshot().Items[0].Healthy);
        clock.Now += TimeSpan.FromSeconds(2);
        registry.Heartbeat("w");
        Assert.True(registry.Snapshot().Items[0].Healthy);
    }
}
