using BuildMind.API.Health;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Survey;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BuildMind.Infrastructure.Tests.Api;

/// <summary>
/// Private storage readiness: a missing or unwritable operator-provisioned directory is reported by logical name
/// only (never a path) and surfaces as a controlled 503-class dependency failure, not an unhandled exception.
/// </summary>
public sealed class StorageReadinessTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("bm-storage-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string Make(string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static IConfiguration Config(string? survey, string? reports, string? artifacts) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaptainIntegration:SurveyStorageDirectory"] = survey,
            ["CaptainIntegration:ReportStorageDirectory"] = reports,
            ["BuildMind:V3:Artifacts:StorageRoot"] = artifacts,
        }).Build();

    [Fact]
    public async Task Provisioned_writable_directories_are_healthy_and_leave_no_probe_files()
    {
        var (s, r, a) = (Make("surveys"), Make("reports"), Make("artifacts"));

        var result = await new StorageReadinessCheck(Config(s, r, a)).CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Empty(Directory.GetFileSystemEntries(s));
        Assert.Empty(Directory.GetFileSystemEntries(r));
        Assert.Empty(Directory.GetFileSystemEntries(a));
    }

    [Fact]
    public async Task A_missing_directory_is_unhealthy_and_names_the_store_but_never_the_path()
    {
        var (s, r) = (Make("surveys"), Make("reports"));
        var missing = Path.Combine(root, "artifacts-missing");

        var result = await new StorageReadinessCheck(Config(s, r, missing)).CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("artifacts", result.Data["unavailable"]);
        Assert.Equal("unavailable", result.Data["reason"]);
        Assert.DoesNotContain(root, result.Description ?? "", StringComparison.Ordinal);
        Assert.Contains("artifacts", result.Description!, StringComparison.Ordinal);
        Assert.DoesNotContain(root, result.Data["unavailable"]?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_that_is_not_configured_is_skipped()
    {
        var result = await new StorageReadinessCheck(Config(Make("surveys"), null, null)).CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public void Survey_storage_over_a_missing_directory_is_a_dependency_failure_not_an_argument_error()
    {
        var failure = Assert.Throws<DependencyFailureException>(() => new PrivateSurveyFileStorage(Path.Combine(root, "nope")));

        Assert.Equal(DependencyFailureKind.Unavailable, failure.Kind);
        Assert.Equal("private-storage", failure.Dependency);
        Assert.DoesNotContain(root, failure.Message, StringComparison.Ordinal);
    }
}
