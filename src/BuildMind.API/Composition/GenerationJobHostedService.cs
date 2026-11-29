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
}

/// <summary>Executes queued async (202 Accepted) generation jobs via a bounded channel.</summary>
public sealed class GenerationJobHostedService(
    IGenerationJobQueue queue,
    IServiceScopeFactory scopes,
    ILogger<GenerationJobHostedService> logger,
    WorkerStatusRegistry status) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        status.Registered("generation-worker");
        await RecoverInterruptedJobsAsync(stoppingToken).ConfigureAwait(false);
        await foreach (var item in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var identity = scope.ServiceProvider.GetService<M5GenerationCurrentUser>();
                if (identity is not null && item.SessionVersion is > 0)
                    identity.Bind(item);
                // Missing session under M5 cannot pass the locked authority check. No invented identity.
                var service = scope.ServiceProvider.GetRequiredService<GenerationService>();
                var result = await service.ExecuteQueuedAsync(item, stoppingToken).ConfigureAwait(false);
                if (result.Status == PlanningStatus.Success)
                    status.Succeeded("generation-worker");
                else
                    status.Failed("generation-worker", new InvalidOperationException("Generation did not succeed."));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Async generation job {JobId} failed ({Type})", item.JobId, exception.GetType().Name);
                status.Failed("generation-worker", exception);
            }
        }
    }

    private async Task RecoverInterruptedJobsAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetService<IGenerationJobStore>();
            if (jobs is null)
                return;
            var time = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            var recovered = await jobs.MarkInterruptedJobsFailedAsync("WORKER_INTERRUPTED", time.GetUtcNow(), stoppingToken)
                .ConfigureAwait(false);
            if (recovered > 0)
                logger.LogWarning("Marked {Count} interrupted async generation job(s) as failed on worker startup.", recovered);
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
