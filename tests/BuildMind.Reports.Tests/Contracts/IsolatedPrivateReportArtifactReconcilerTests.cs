using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Reports;

namespace BuildMind.Reports.Tests.Contracts;

public sealed class IsolatedPrivateReportArtifactReconcilerTests
{
    private static readonly byte[] Pdf = "%PDF-1.7 reconciliation fixture"u8.ToArray();

    [Fact]
    public async Task EmptyDirectoryAndEmptyClaimHasNoObservedDiscrepancy()
    {
        using var fixture = new PrivateDirectory();
        var result = await fixture.Reconciler().InspectAsync([]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.NoDiscrepancyObserved, result.Status);
        Assert.Empty(result.MissingPublishedIds);
        Assert.Empty(result.UnexpectedPublishedIds);
    }

    [Fact]
    public async Task ExactSavedArtifactPassesBoundedIntegrityReadBack()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        var result = await fixture.Reconciler().InspectAsync([stored]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.NoDiscrepancyObserved, result.Status);
        Assert.Empty(result.IntegrityFailureIds);
    }

    [Fact]
    public async Task OrphanPublishedFileRequiresReviewWithoutDeletion()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        var result = await fixture.Reconciler().InspectAsync([]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.ManualReviewRequired, result.Status);
        Assert.Equal(stored.ArtifactId, Assert.Single(result.UnexpectedPublishedIds));
        Assert.True(File.Exists(fixture.PdfPath(stored.ArtifactId)));
    }

    [Fact]
    public async Task MissingClaimedReadyFileRequiresReview()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        File.Delete(fixture.PdfPath(stored.ArtifactId));
        var result = await fixture.Reconciler().InspectAsync([stored]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.ManualReviewRequired, result.Status);
        Assert.Equal(stored.ArtifactId, Assert.Single(result.MissingPublishedIds));
    }

    [Fact]
    public async Task IncompleteStageIsReportedButNeverDeleted()
    {
        using var fixture = new PrivateDirectory();
        var stageId = Guid.NewGuid();
        var path = Path.Combine(fixture.Path, $"{stageId:N}.partial");
        File.WriteAllBytes(path, Pdf);
        var result = await fixture.Reconciler().InspectAsync([]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.ManualReviewRequired, result.Status);
        Assert.Equal(stageId, Assert.Single(result.IncompleteStageIds));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task CorruptBytesRequireReviewAndNeverEscape()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        File.WriteAllBytes(fixture.PdfPath(stored.ArtifactId), "%PDF-1.7 modified report text"u8.ToArray());
        var result = await fixture.Reconciler().InspectAsync([stored]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.ManualReviewRequired, result.Status);
        Assert.Equal(stored.ArtifactId, Assert.Single(result.IntegrityFailureIds));
    }

    [Fact]
    public async Task ForgedHashDoesNotPassReadBack()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        var forged = new ReportArtifact(stored.ArtifactId, stored.MediaType, stored.ByteLength,
            "sha256:" + new string('0', 64), stored.CreatedAtUtc);
        var result = await fixture.Reconciler().InspectAsync([forged]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.ManualReviewRequired, result.Status);
        Assert.Equal(stored.ArtifactId, Assert.Single(result.IntegrityFailureIds));
    }

    [Fact]
    public async Task DuplicateReadyClaimsFailClosedWithoutExposingPartialList()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        var result = await fixture.Reconciler().InspectAsync([stored, stored]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.Unavailable, result.Status);
        Assert.Empty(result.MissingPublishedIds);
        Assert.Empty(result.UnexpectedPublishedIds);
        Assert.Empty(result.IntegrityFailureIds);
    }

    [Fact]
    public async Task UnexpectedDirectoryEntryFailsClosed()
    {
        using var fixture = new PrivateDirectory();
        File.WriteAllText(Path.Combine(fixture.Path, "unexpected.log"), "not a report artifact");
        var result = await fixture.Reconciler().InspectAsync([]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.Unavailable, result.Status);
        Assert.Empty(result.UnexpectedPublishedIds);
    }

    [Fact]
    public async Task OversizedClaimFailsClosedBeforeAnyFileOperation()
    {
        using var fixture = new PrivateDirectory();
        var stored = await fixture.Store().StoreAsync(Pdf);
        var result = await fixture.Reconciler(maximumEntries: 1).InspectAsync([stored, stored]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.Unavailable, result.Status);
        Assert.True(File.Exists(fixture.PdfPath(stored.ArtifactId)));
    }

    [Fact]
    public async Task PreCancelledInspectionDoesNotReturnAResult()
    {
        using var fixture = new PrivateDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Reconciler().InspectAsync([], cancellation.Token));
    }

    [Fact]
    public async Task MultipleExactArtifactsAreCheckedWithoutReadingOtherFiles()
    {
        using var fixture = new PrivateDirectory();
        var first = await fixture.Store().StoreAsync(Pdf);
        var second = await fixture.Store().StoreAsync(Pdf);
        var result = await fixture.Reconciler().InspectAsync([second, first]);
        Assert.Equal(IsolatedPrivateArtifactReconciliationStatus.NoDiscrepancyObserved, result.Status);
        Assert.Empty(result.IntegrityFailureIds);
    }

    private sealed class PrivateDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"m5-reconcile-{Guid.NewGuid():N}");

        public PrivateDirectory() => Directory.CreateDirectory(Path);

        public IsolatedPrivateReportArtifactStore Store() => new(Path);
        public IsolatedPrivateReportArtifactReconciler Reconciler(int maximumEntries = 1024) =>
            new(Store(), new IsolatedPrivateReportArtifactRecoveryInventory(Path), maximumEntries);

        public string PdfPath(Guid id) => System.IO.Path.Combine(Path, $"{id:N}.pdf");
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
