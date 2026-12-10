namespace BuildMind.Infrastructure.Reports;

/// <summary>
/// Operator-only diagnostic snapshot of a provisioned private report directory.
/// This does not establish database/report ownership or grant artifact access.
/// A .pdf entry is NOT proof that an authoritative report has reached Ready.
/// A .partial entry is NOT automatically safe to delete.
/// </summary>
public enum IsolatedPrivateArtifactInventoryStatus
{
    Available,
    TooManyEntries,
    Unavailable
}

public sealed record IsolatedPrivateArtifactInventoryResult(
    IsolatedPrivateArtifactInventoryStatus Status,
    IReadOnlyList<Guid> PublishedArtifactIds,
    IReadOnlyList<Guid> PartialStageIds);

/// <summary>
/// Bounded, read-only inventory for manual M4 recovery reconciliation.
/// This class MUST NOT be registered as a customer-facing API or authorization boundary.
/// The directory must be provisioned with restrictive OS permissions.
/// </summary>
public sealed class IsolatedPrivateReportArtifactRecoveryInventory
{
    public const int MaximumAllowedEntries = 4096;

    private readonly string directory;
    private readonly int maximumEntries;

    public IsolatedPrivateReportArtifactRecoveryInventory(
        string provisionedPrivateDirectory,
        int maximumEntries = 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provisionedPrivateDirectory);
        if (!Path.IsPathFullyQualified(provisionedPrivateDirectory))
            throw new ArgumentException("Directory must be absolute.", nameof(provisionedPrivateDirectory));
        if (maximumEntries is < 1 or > MaximumAllowedEntries)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));

        directory = Path.GetFullPath(provisionedPrivateDirectory);
        this.maximumEntries = maximumEntries;
        CheckDirectory();
    }

    /// <summary>
    /// Returns only opaque GUIDs. Never reads PDF bytes, exposes full file paths,
    /// modifies entries, retries uncertain writes, or changes persisted report states.
    /// Unknown entries, duplicates, redirections and I/O faults fail closed with empty lists.
    /// The observation is not atomic with concurrent storage writes or the database.
    /// </summary>
    public IsolatedPrivateArtifactInventoryResult Inspect(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var published = new HashSet<Guid>();
        var stages = new HashSet<Guid>();
        var all = new HashSet<Guid>();
        var count = 0;

        try
        {
            CheckDirectory();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > maximumEntries)
                    return Empty(IsolatedPrivateArtifactInventoryStatus.TooManyEntries);

                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    return Empty(IsolatedPrivateArtifactInventoryStatus.Unavailable);

                var filename = Path.GetFileName(path);
                var isPdf = filename.EndsWith(".pdf", StringComparison.Ordinal);
                var isStage = filename.EndsWith(".partial", StringComparison.Ordinal);
                if (!isPdf && !isStage)
                    return Empty(IsolatedPrivateArtifactInventoryStatus.Unavailable);

                var suffix = isPdf ? ".pdf" : ".partial";
                var idText = filename[..^suffix.Length];
                if (idText.Length != 32 || !Guid.TryParseExact(idText, "N", out var id) ||
                    !string.Equals(id.ToString("N"), idText, StringComparison.Ordinal) ||
                    !all.Add(id))
                    return Empty(IsolatedPrivateArtifactInventoryStatus.Unavailable);

                if (isPdf) published.Add(id);
                else stages.Add(id);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(
                IsolatedPrivateArtifactInventoryStatus.Available,
                Array.AsReadOnly(published.OrderBy(id => id).ToArray()),
                Array.AsReadOnly(stages.OrderBy(id => id).ToArray()));
        }
        catch (IOException)
        {
            return Empty(IsolatedPrivateArtifactInventoryStatus.Unavailable);
        }
        catch (UnauthorizedAccessException)
        {
            return Empty(IsolatedPrivateArtifactInventoryStatus.Unavailable);
        }
    }

    private void CheckDirectory()
    {
        var root = new DirectoryInfo(directory);
        root.Refresh();
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Private report directory unavailable or redirected.");
    }

    private static IsolatedPrivateArtifactInventoryResult Empty(
        IsolatedPrivateArtifactInventoryStatus status) => new(status, [], []);
}
