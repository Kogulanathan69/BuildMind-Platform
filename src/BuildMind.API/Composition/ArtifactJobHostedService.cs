using BuildMind.Application.Features.V3;

namespace BuildMind.API.Composition;

/// <summary>
/// Durable artifact worker (WP11): polls persisted artifact jobs, claims one atomically, renders through the Python
/// drawing service and stores verified files; purges expired artifacts. Errors are logged with the job's correlation id
/// only (no payloads, paths or secrets). STATUS: IMPLEMENTED_UNVERIFIED (not compiled in the session environment).
/// </summary>
public sealed class ArtifactJobHostedService(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<ArtifactJobHostedService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PurgeEvery = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(configuration[ArtifactOptions.Section + ":StorageRoot"]))
        {
            logger.LogWarning("Server-side artifacts are disabled: {Key} is not configured", ArtifactOptions.Section + ":StorageRoot");
            return; // jobs stay QUEUED and are reported as such; nothing is faked
        }
        var lastPurge = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<ArtifactJobService>();
                var started = System.Diagnostics.Stopwatch.StartNew();
                worked = await service.ProcessNextAsync("BuildMind project", stoppingToken).ConfigureAwait(false);
                if (worked)
                    logger.LogInformation("Artifact job step finished in {ElapsedMs} ms", started.ElapsedMilliseconds);
                if (DateTime.UtcNow - lastPurge > PurgeEvery)
                {
                    var purged = await service.PurgeExpiredAsync(stoppingToken).ConfigureAwait(false);
                    lastPurge = DateTime.UtcNow;
                    if (purged > 0)
                        logger.LogInformation("Purged {Count} expired artifacts", purged);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogError("Artifact worker step failed: {ErrorType}", e.GetType().Name);
            }
            if (!worked)
                await Task.Delay(Idle, stoppingToken).ConfigureAwait(false);
        }
    }
}
