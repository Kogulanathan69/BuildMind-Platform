using Microsoft.Extensions.Configuration;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// Checks the operator-provisioned private stores (survey, report, artifact directories). A configured store must
/// exist, must not be a reparse point, and must accept a create/delete round trip. Results carry logical names only,
/// never paths. A store whose key is not configured is skipped: that feature is disabled, not broken.
/// </summary>
public static class PrivateStorageProbe
{
    private static readonly (string Name, string Key)[] Stores =
    [
        ("survey", CaptainIntegrationInfrastructure.SurveyStorageDirectoryKey),
        ("reports", "CaptainIntegration:ReportStorageDirectory"),
        ("artifacts", "BuildMind:V3:Artifacts:StorageRoot"),
    ];

    /// <summary>Logical names of configured stores that are not usable. Empty when everything configured is ready.</summary>
    public static IReadOnlyList<string> Unavailable(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var failed = new List<string>();
        foreach (var (name, key) in Stores)
        {
            var path = configuration[key];
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!IsUsable(path)) failed.Add(name);
        }

        return failed;
    }

    private static bool IsUsable(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (!Path.IsPathFullyQualified(path) || !directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            var probe = Path.Combine(directory.FullName, ".ready-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, [0]);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
