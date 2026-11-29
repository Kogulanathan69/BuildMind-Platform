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
        await foreach (var item in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<GenerationService>();
                await service.ExecuteQueuedAsync(item, stoppingToken).ConfigureAwait(false);
                status.Succeeded("generation-worker");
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
}
