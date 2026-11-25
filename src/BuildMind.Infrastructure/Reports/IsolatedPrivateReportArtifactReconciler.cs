using System.Security.Cryptography;
using BuildMind.Domain.ValueObjects;

namespace BuildMind.Infrastructure.Reports;

/// <summary>
/// Diagnostic result only: never proves an authoritative database snapshot, access
/// authorization, a successful publication, or permission to delete any file.
/// </summary>
public enum IsolatedPrivateArtifactReconciliationStatus
{
    NoDiscrepancyObserved,
    ManualReviewRequired,
    Unavailable
}

public sealed record IsolatedPrivateArtifactReconciliationResult(
    IsolatedPrivateArtifactReconciliationStatus Status,
    IReadOnlyList<Guid> MissingPublishedIds,
    IReadOnlyList<Guid> UnexpectedPublishedIds,
    IReadOnlyList<Guid> IncompleteStageIds,
    IReadOnlyList<Guid> IntegrityFailureIds);

/// <summary>
/// M5 isolated, read-only diagnostic for private PDF recovery. The input is a
/// caller-provided set of purportedly Ready artifact metadata, not an authenticated
/// or transactionally consistent database view. M4 must independently establish
/// authorization, durable state, and reconciliation linearization before any
/// production workflow is allowed to use the observations.
/// </summary>
public sealed class IsolatedPrivateReportArtifactReconciler
{
    private readonly IsolatedPrivateReportArtifactStore store;
    private readonly IsolatedPrivateReportArtifactRecoveryInventory inventory;
    private readonly int maximumEntries;

    public IsolatedPrivateReportArtifactReconciler(
        IsolatedPrivateReportArtifactStore store,
        IsolatedPrivateReportArtifactRecoveryInventory inventory,
        int maximumEntries = 1024)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        if (maximumEntries is < 1 or > IsolatedPrivateReportArtifactRecoveryInventory.MaximumAllowedEntries)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        this.maximumEntries = maximumEntries;
    }

    /// <summary>
    /// No writes, deletes, status changes, automatic retries, or private PDF bytes
    /// returned. Unexpected state, ambiguous IDs, I/O errors and an oversized input
    /// fail closed. A clean result only means no discrepancy was seen during this
    /// non-atomic scan; it does not prove that a report may transition to Ready.
    /// </summary>
    public async Task<IsolatedPrivateArtifactReconciliationResult> InspectAsync(
        IReadOnlyList<ReportArtifact>? purportedReadyArtifacts,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (purportedReadyArtifacts is null || purportedReadyArtifacts.Count > maximumEntries)
            return Unavailable();

        ReportArtifact[] expected;
        try
        {
            expected = purportedReadyArtifacts.Take(maximumEntries + 1).ToArray();
            if (expected.Length > maximumEntries || expected.Any(artifact => !ValidMetadata(artifact)) ||
                expected.Select(artifact => artifact.ArtifactId).Distinct().Count() != expected.Length)
                return Unavailable();
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            return Unavailable();
        }

        try
        {
            var snapshot = inventory.Inspect(cancellationToken);
            if (snapshot.Status != IsolatedPrivateArtifactInventoryStatus.Available ||
                snapshot.PublishedArtifactIds.Count + snapshot.PartialStageIds.Count > maximumEntries)
                return Unavailable();

            var observed = snapshot.PublishedArtifactIds.ToHashSet();
            var claimed = expected.Select(artifact => artifact.ArtifactId).ToHashSet();

            var missing = claimed.Except(observed).OrderBy(id => id).ToArray();
            var unexpected = observed.Except(claimed).OrderBy(id => id).ToArray();
            var staged = snapshot.PartialStageIds.OrderBy(id => id).ToArray();
            var invalid = new List<Guid>();

            foreach (var artifact in expected.OrderBy(artifact => artifact.ArtifactId))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!observed.Contains(artifact.ArtifactId)) continue;

                byte[]? buffer = null;
                try
                {
                    buffer = await store.ReadVerifiedAsync(artifact, cancellationToken).ConfigureAwait(false);
                    if (buffer is null) invalid.Add(artifact.ArtifactId);
                }
                finally
                {
                    if (buffer is not null) CryptographicOperations.ZeroMemory(buffer);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var status = missing.Length + unexpected.Length + staged.Length + invalid.Count == 0
                ? IsolatedPrivateArtifactReconciliationStatus.NoDiscrepancyObserved
                : IsolatedPrivateArtifactReconciliationStatus.ManualReviewRequired;
            return new(status, Array.AsReadOnly(missing), Array.AsReadOnly(unexpected),
                Array.AsReadOnly(staged), Array.AsReadOnly(invalid.ToArray()));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            return Unavailable();
        }
    }

    private static bool ValidMetadata(ReportArtifact? artifact) =>
        artifact is not null && artifact.ByteLength is >= 1 and <= 10 * 1024 * 1024 &&
        artifact.MediaType == "application/pdf" &&
        artifact.ContentHash is { Length: 71 } &&
        artifact.ContentHash.StartsWith("sha256:", StringComparison.Ordinal) &&
        !artifact.ContentHash.AsSpan(7).ContainsAnyExcept("0123456789abcdef");

    private static IsolatedPrivateArtifactReconciliationResult Unavailable() => new(
        IsolatedPrivateArtifactReconciliationStatus.Unavailable, [], [], [], []);
}
