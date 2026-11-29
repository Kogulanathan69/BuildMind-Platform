using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.Deliverables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// Configurable report retention sweeper (disabled by default via <c>CaptainIntegration:ReportRetention:Enabled=false</c>).
/// Never removes Pending reports; cleans up only terminal Ready/Failed records and private PDF artifacts older than <c>RetentionDays</c>.
/// </summary>
public sealed class ReportRetentionSweeper(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<ReportRetentionSweeper> logger)
{
    public const string EnabledKey = "CaptainIntegration:ReportRetention:Enabled";
    public const string RetentionDaysKey = "CaptainIntegration:ReportRetention:RetentionDays";
    public const string SweepMinutesKey = "CaptainIntegration:ReportRetention:SweepIntervalMinutes";

    public async Task<int> SweepOnceAsync(int retentionDays, CancellationToken token)
    {
        if (retentionDays < 1)
            return 0;

        var cutoff = time.GetUtcNow().AddDays(-retentionDays);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BuildMindDbContext>();
        var artifacts = scope.ServiceProvider.GetRequiredService<PrivateReportArtifactStore>();

        var expired = await context.Set<ReportRecord>()
            .Where(r => (r.Status == "Ready" || r.Status == "Failed")
                && (r.CompletedAtUtc ?? r.FailedAtUtc ?? r.RequestedAtUtc) < cutoff)
            .OrderBy(r => r.RequestedAtUtc)
            .Take(100)
            .ToListAsync(token)
            .ConfigureAwait(false);

        if (expired.Count == 0)
            return 0;

        foreach (var row in expired)
        {
            if (row.ArtifactId is { } artifactId)
                artifacts.TryDelete(artifactId);
        }

        context.RemoveRange(expired);
        var removed = await context.SaveChangesAsync(token).ConfigureAwait(false);
        logger.LogInformation("Report retention sweep removed {Count} expired terminal report record(s)", removed);
        return removed;
    }
}
