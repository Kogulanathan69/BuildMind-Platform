using System.Threading.Channels;
using BuildMind.Application.Features.Planning;

namespace BuildMind.API.Composition;

internal sealed class ChannelGenerationJobQueue : IGenerationJobQueue
{
    private readonly Channel<GenerationWorkItem> _channel = Channel.CreateBounded<GenerationWorkItem>(
        new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });

    public void Enqueue(GenerationWorkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_channel.Writer.TryWrite(item))
            throw new InvalidOperationException("Generation job queue is full.");
    }

    public IAsyncEnumerable<GenerationWorkItem> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    internal bool TryRead(out GenerationWorkItem? item) => _channel.Reader.TryRead(out item);

    internal ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken) =>
        _channel.Reader.WaitToReadAsync(cancellationToken);
}

/// <summary>
/// Durable DB-backed generation worker (G11): polls and atomically claims persisted Queued jobs via
/// <see cref="IGenerationJobStore.ClaimNextQueuedAsync"/> so queued jobs survive restarts and multi-instance scaling,
/// while using the bounded channel as an immediate wake-up signal and unit-test fallback.
/// </summary>
public sealed class GenerationJobHostedService(
    IGenerationJobQueue queue,
    IServiceScopeFactory scopes,
    ILogger<GenerationJobHostedService> logger,
    WorkerStatusRegistry status) : BackgroundService
{
    private static readonly TimeSpan StaleLeaseTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private readonly string _workerInstanceId = $"{Environment.MachineName}:{Guid.NewGuid().ToString("N")[..8]}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        status.Registered("generation-worker");
        await RecoverStaleJobsAsync(stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var handledAny = await DrainAvailableJobsAsync(stoppingToken).ConfigureAwait(false);
                // An idle poll is a heartbeat: "no jobs yet" is healthy, not "never succeeded".
                status.Heartbeat("generation-worker");
                if (!handledAny)
                {
                    await WaitForNextSignalAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Generation worker cycle failed ({Type})", exception.GetType().Name);
                status.Failed("generation-worker", exception);
                try { await Task.Delay(PollInterval, stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task<bool> DrainAvailableJobsAsync(CancellationToken stoppingToken)
    {
        var handled = false;

        // Drain DB-persisted queued work items first (survives restarts and multi-instance scaling).
        while (!stoppingToken.IsCancellationRequested)
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetService<IGenerationJobStore>();
            if (store is null)
                break;

            var clock = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            var claimed = await store.ClaimNextQueuedAsync(_workerInstanceId, clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
            if (claimed is null)
                break;

            handled = true;
            DrainChannelHints();
            await ExecuteSingleAsync(scope.ServiceProvider, claimed, alreadyClaimed: true, stoppingToken).ConfigureAwait(false);
        }

        // Fallback for non-DB-backed stores (e.g., unit-test fakes) that rely purely on IGenerationJobQueue items.
        if (queue is ChannelGenerationJobQueue channelQueue)
        {
            while (!stoppingToken.IsCancellationRequested && channelQueue.TryRead(out var fallbackItem) && fallbackItem is not null)
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetService<IGenerationJobStore>();
                var clock = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
                var claimed = store is null
                    ? null
                    : await store.ClaimNextQueuedAsync(_workerInstanceId, clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);

                handled = true;
                if (claimed is not null)
                    await ExecuteSingleAsync(scope.ServiceProvider, claimed, alreadyClaimed: true, stoppingToken).ConfigureAwait(false);
                else if (store?.SupportsDurableQueue != true)
                    await ExecuteSingleAsync(scope.ServiceProvider, fallbackItem, alreadyClaimed: false, stoppingToken).ConfigureAwait(false);
                // Durable channel entries are hints only. Never execute one without the DB claim.
            }
        }

        return handled;
    }

    private async Task ExecuteSingleAsync(IServiceProvider provider, GenerationWorkItem item, bool alreadyClaimed, CancellationToken stoppingToken)
    {
        try
        {
            var identity = provider.GetService<M5GenerationCurrentUser>();
            if (identity is not null && item.SessionVersion is > 0)
                identity.Bind(item);
            // Missing session must fail closed under the M5 authority guard.
            var service = provider.GetRequiredService<GenerationService>();
            var result = alreadyClaimed
                ? await service.ExecuteClaimedAsync(item, stoppingToken).ConfigureAwait(false)
                : await service.ExecuteQueuedAsync(item, stoppingToken).ConfigureAwait(false);
            if (result.Status == PlanningStatus.Success)
                status.Succeeded("generation-worker");
            else
                status.Failed("generation-worker", new InvalidOperationException("Generation did not succeed."));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Async generation job {JobId} failed ({Type})", item.JobId, exception.GetType().Name);
            status.Failed("generation-worker", exception);
        }
    }

    private void DrainChannelHints()
    {
        if (queue is ChannelGenerationJobQueue channelQueue)
        {
            while (channelQueue.TryRead(out _)) { }
        }
    }

    private async Task WaitForNextSignalAsync(CancellationToken stoppingToken)
    {
        if (queue is ChannelGenerationJobQueue channelQueue)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeoutCts.CancelAfter(PollInterval);
            try { await channelQueue.WaitToReadAsync(timeoutCts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            return;
        }

        await foreach (var item in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await using var scope = scopes.CreateAsyncScope();
            await ExecuteSingleAsync(scope.ServiceProvider, item, alreadyClaimed: false, stoppingToken).ConfigureAwait(false);
            return;
        }
    }

    private async Task RecoverStaleJobsAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetService<IGenerationJobStore>();
            if (jobs is null)
                return;
            var time = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            var now = time.GetUtcNow();
            var recovered = await jobs.RecoverStaleRunningJobsAsync("WORKER_INTERRUPTED", now - StaleLeaseTimeout, now, stoppingToken)
                .ConfigureAwait(false);
            if (recovered > 0)
                logger.LogWarning("Marked {Count} stale running generation job(s) as failed on worker startup.", recovered);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning("Async generation job startup recovery failed ({Type}).", exception.GetType().Name);
        }
    }
}
