using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BuildMind.API.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

public sealed class OutboxPauseTests
{
    private sealed class RejectingScopeFactory : IServiceScopeFactory
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException(
                "Paused worker must not create a database scope.");
        }
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("TRUE")]
    public async Task PausedOutboxDoesNotCreateScope(
        string pauseValue)
    {
        var scopes = new RejectingScopeFactory();
        var status = new WorkerStatusRegistry(TimeProvider.System);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["CaptainIntegration:Email:PauseOutbox"] =
                        pauseValue
                })
            .Build();

        using var worker = new OutboxHostedService(
            scopes,
            NullLogger<OutboxHostedService>.Instance,
            status,
            configuration);

        await worker.StartAsync(CancellationToken.None);

        Assert.NotNull(worker.ExecuteTask);

        await worker.ExecuteTask!.WaitAsync(
            TimeSpan.FromSeconds(5));

        Assert.Equal(0, scopes.Calls);
        Assert.Empty(status.Snapshot().Items);

        await worker.StopAsync(CancellationToken.None);
    }

    private sealed class RecordingDispatcher :
        BuildMind.Application.Features.Administration.IOutboxDispatcher
    {
        public TaskCompletionSource<int> Called { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(int Sent, int Failed, int Dead)> DispatchDueAsync(
            int batchSize, CancellationToken token)
        {
            Called.TrySetResult(batchSize);
            return Task.FromResult((0, 0, 0));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("False")]
    public async Task DefaultOutboxDispatchRemainsEnabled(
        string? pauseValue)
    {
        var dispatcher = new RecordingDispatcher();
        var services = new ServiceCollection();

        services.AddSingleton<
            BuildMind.Application.Features.Administration.IOutboxDispatcher>(
                dispatcher);

        using var provider = services.BuildServiceProvider();

        var status = new WorkerStatusRegistry(TimeProvider.System);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["CaptainIntegration:Email:PauseOutbox"] =
                        pauseValue
                })
            .Build();

        using var worker = new OutboxHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<OutboxHostedService>.Instance,
            status,
            configuration);

        await worker.StartAsync(CancellationToken.None);

        try
        {
            var batchSize = await dispatcher.Called.Task.WaitAsync(
                TimeSpan.FromSeconds(5));

            Assert.Equal(20, batchSize);
        }
        finally
        {
            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(5));

            await worker.StopAsync(timeout.Token);
        }

        var item = Assert.Single(status.Snapshot().Items);

        Assert.Equal("outbox-dispatcher", item.Worker);
        Assert.True(item.Successes >= 1);
        Assert.Equal(0L, item.Failures);
        Assert.True(item.Healthy);
    }

}
