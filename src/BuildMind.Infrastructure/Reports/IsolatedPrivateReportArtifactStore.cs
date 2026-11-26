using BuildMind.Application.Features.Reports.Services;
using BuildMind.Domain.ValueObjects;

namespace BuildMind.Infrastructure.Reports;

/// <summary>
/// M5 isolated local storage adapter for already-authorized preliminary report bytes.
/// NOT registered in DI, NOT a report repository, and NOT a replacement for M4's
/// authoritative transaction or authorization boundary. The provisioner must own
/// an exclusive private directory inaccessible to untrusted processes/users.
/// </summary>
public sealed class IsolatedPrivateReportArtifactStore
{
    private readonly string directory;
    private readonly int maximumBytes;

    public IsolatedPrivateReportArtifactStore(
        string provisionedPrivateDirectory,
        int maximumBytes = ReportPrivatePdfReadVerifier.AbsoluteMaximumBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provisionedPrivateDirectory);
        if (!Path.IsPathFullyQualified(provisionedPrivateDirectory))
            throw new ArgumentException("Storage directory must be absolute.", nameof(provisionedPrivateDirectory));
        if (maximumBytes is < 1 or > ReportPrivatePdfReadVerifier.AbsoluteMaximumBytes)
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));

        directory = Path.GetFullPath(provisionedPrivateDirectory);
        this.maximumBytes = maximumBytes;
        CheckPrivateDirectory();
    }

    /// <summary>
    /// Creates a new opaque artifact on disk. The caller must first authenticate and
    /// authorize the exact report/project/version, and must NOT transition Report to
    /// Ready solely because this method returns. A recovery-aware M4 transaction
    /// boundary must atomically reconcile the artifact and the report state.
    /// </summary>
    public async Task<ReportArtifact> StoreAsync(
        ReadOnlyMemory<byte> pdf,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pdf.IsEmpty || pdf.Length > maximumBytes || !pdf.Span.StartsWith("%PDF-"u8))
            throw new InvalidDataException("Invalid or oversized preliminary PDF.");

        CheckPrivateDirectory();
        var id = Guid.NewGuid();
        var stage = StagePath(id);
        var finalPath = BlobPath(id);
        var stageOwned = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
                BufferSize = 81920
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            await using (var stream = new FileStream(stage, options))
            {
                stageOwned = true;
                await stream.WriteAsync(pdf, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            CheckPrivateDirectory();
            // Same-directory rename prevents readers observing a partially-written final file.
            // Filesystem directory metadata durability is NOT guaranteed across power loss.
            File.Move(stage, finalPath);
            stageOwned = false;

            var metadata = new ReportArtifact(id, "application/pdf", pdf.Length,
                ReportArtifactIntegrity.Hash(pdf.Span), DateTimeOffset.UtcNow);
            // Verify bounded on-disk read-back before returning any metadata.
            var verified = await ReadVerifiedAsync(metadata, cancellationToken).ConfigureAwait(false);
            if (verified is null)
                throw new IOException("Private report artifact verification failed.");
            return metadata;
        }
        finally
        {
            if (stageOwned)
                TryDelete(stage);
            // If failure happens after final rename, keep the opaque final file for
            // explicit reconciliation; never silently retry or declare it published.
        }
    }

    /// <summary>
    /// The calling boundary must authorize current access BEFORE invoking this method.
    /// Missing, malformed, corrupt, oversized or symlinked artifacts never return bytes.
    /// </summary>
    public async Task<byte[]?> ReadVerifiedAsync(
        ReportArtifact metadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        cancellationToken.ThrowIfCancellationRequested();
        if (metadata.ArtifactId == Guid.Empty || metadata.ByteLength > maximumBytes ||
            metadata.MediaType != "application/pdf")
            return null;

        CheckPrivateDirectory();
        var path = BlobPath(metadata.ArtifactId);
        if (!File.Exists(path)) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return null;

        await using var input = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        });
        if (input.Length != metadata.ByteLength) return null;
        return await ReportPrivatePdfReadVerifier.ReadVerifiedAsync(
            input, metadata, maximumBytes, cancellationToken).ConfigureAwait(false);
    }

    private string StagePath(Guid id) => Path.Combine(directory, $"{id:N}.partial");
    private string BlobPath(Guid id) => Path.Combine(directory, $"{id:N}.pdf");

    private void CheckPrivateDirectory()
    {
        var root = new DirectoryInfo(directory);
        root.Refresh();
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Provisioned private report directory is unavailable or redirected.");
        // The creator/provisioner is responsible for restrictive ACLs and ensuring
        // untrusted processes cannot modify this directory. .NET's cross-platform
        // path APIs alone do not provide a race-free no-follow file descriptor.
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
