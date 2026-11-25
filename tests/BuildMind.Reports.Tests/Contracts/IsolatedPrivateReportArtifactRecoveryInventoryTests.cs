using BuildMind.Infrastructure.Reports;

namespace BuildMind.Reports.Tests.Contracts;

public sealed class IsolatedPrivateReportArtifactRecoveryInventoryTests
{
    private static readonly byte[] Pdf = "%PDF-1.4 synthetic report"u8.ToArray();

    [Fact]
    public void EmptyPrivateDirectoryHasNoRecoveryCandidates()
    {
        using var temp = new DirectoryFixture();
        var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect();
        Assert.Equal(IsolatedPrivateArtifactInventoryStatus.Available, result.Status);
        Assert.Empty(result.PublishedArtifactIds);
        Assert.Empty(result.PartialStageIds);
    }

    [Fact]
    public async Task StoredPdfIsInventoriedWithoutReturningItsPrivateBytes()
    {
        using var temp = new DirectoryFixture();
        var stored = await new IsolatedPrivateReportArtifactStore(temp.Path).StoreAsync(Pdf);
        var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect();
        Assert.Equal(IsolatedPrivateArtifactInventoryStatus.Available, result.Status);
        Assert.Equal(stored.ArtifactId, Assert.Single(result.PublishedArtifactIds));
        Assert.Empty(result.PartialStageIds);
    }

    [Fact]
    public void StageFileIsListedButNeverDeleted()
    {
        using var temp = new DirectoryFixture();
        var id = Guid.NewGuid();
        var path = System.IO.Path.Combine(temp.Path, $"{id:N}.partial");
        File.WriteAllBytes(path, Pdf);
        var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect();
        Assert.Equal(IsolatedPrivateArtifactInventoryStatus.Available, result.Status);
        Assert.Equal(id, Assert.Single(result.PartialStageIds));
        Assert.Empty(result.PublishedArtifactIds);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void UnexpectedFilenameFailsClosedAndReturnsNoPartialInventory()
    {
        using var temp = new DirectoryFixture();
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, $"{Guid.NewGuid():N}.pdf"), Pdf);
        File.WriteAllText(System.IO.Path.Combine(temp.Path, "unexpected.txt"), "irrelevant");
        var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect();
        Assert.Equal(IsolatedPrivateArtifactInventoryStatus.Unavailable, result.Status);
        Assert.Empty(result.PublishedArtifactIds);
        Assert.Empty(result.PartialStageIds);
    }

    [Fact]
    public void MaximumEntryLimitFailsClosedInsteadOfTruncating()
    {
        using var temp = new DirectoryFixture();
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, $"{Guid.NewGuid():N}.pdf"), Pdf);
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, $"{Guid.NewGuid():N}.pdf"), Pdf);
        var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path, maximumEntries: 1).Inspect();
        Assert.Equal(IsolatedPrivateArtifactInventoryStatus.TooManyEntries, result.Status);
        Assert.Empty(result.PublishedArtifactIds);
        Assert.Empty(result.PartialStageIds);
    }

    [Fact]
    public void SameIdForStageAndPublishedIsAmbiguousAndRejected()
    {
        using var temp = new DirectoryFixture();
        var id = Guid.NewGuid();
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, $"{id:N}.pdf"), Pdf);
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, $"{id:N}.partial"), Pdf);
        var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect();
        Assert.Equal(IsolatedPrivateArtifactInventoryStatus.Unavailable, result.Status);
        Assert.Empty(result.PublishedArtifactIds);
        Assert.Empty(result.PartialStageIds);
    }

    [Fact]
    public void CancelledScanDoesNotReturnAnyInventory()
    {
        using var temp = new DirectoryFixture();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect(cancelled.Token));
    }

    [Fact]
    public void ConstructorRejectsUnprovisionedDirectoryAndUnsafeLimit()
    {
        Assert.Throws<ArgumentException>(() =>
            new IsolatedPrivateReportArtifactRecoveryInventory("relative-path"));
        Assert.Throws<IOException>(() =>
            new IsolatedPrivateReportArtifactRecoveryInventory(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"missing-m5-{Guid.NewGuid():N}")));
        using var temp = new DirectoryFixture();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path, 0));
    }

    [Fact]
    public void RedirectedArtifactIsRejectedWithoutReadingItsContentsOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temp = new DirectoryFixture();
        var outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"outside-{Guid.NewGuid():N}");
        var link = System.IO.Path.Combine(temp.Path, $"{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(outside, Pdf);
            File.CreateSymbolicLink(link, outside);
            var result = new IsolatedPrivateReportArtifactRecoveryInventory(temp.Path).Inspect();
            Assert.Equal(IsolatedPrivateArtifactInventoryStatus.Unavailable, result.Status);
            Assert.Empty(result.PublishedArtifactIds);
        }
        finally
        {
            File.Delete(link);
            File.Delete(outside);
        }
    }

    private sealed class DirectoryFixture : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"buildmind-recovery-{Guid.NewGuid():N}");
        public DirectoryFixture() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
