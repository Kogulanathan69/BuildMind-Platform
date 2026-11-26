using BuildMind.Application.Features.Reports.Services;
using BuildMind.Infrastructure.Reports;

namespace BuildMind.Reports.Tests.Contracts;

public sealed class IsolatedPrivateReportArtifactStoreTests
{
    private static readonly byte[] Pdf = "%PDF-1.4 synthetic private document"u8.ToArray();

    [Fact]
    public async Task StoresOpaqueArtifactAndVerifiesExactOnDiskBytes()
    {
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path);

        var metadata = await store.StoreAsync(Pdf);
        var actual = await store.ReadVerifiedAsync(metadata);

        Assert.Equal(Pdf, actual);
        Assert.Equal(Pdf.Length, metadata.ByteLength);
        Assert.Equal("application/pdf", metadata.MediaType);
        Assert.Equal(ReportArtifactIntegrity.Hash(Pdf), metadata.ContentHash);
        Assert.Single(Directory.GetFiles(fixture.Path, "*.pdf"));
        Assert.Empty(Directory.GetFiles(fixture.Path, "*.partial"));
    }

    [Fact]
    public async Task CorruptedFileIsRejectedWithoutReturningPrivateBytes()
    {
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path);
        var metadata = await store.StoreAsync(Pdf);
        var path = Assert.Single(Directory.GetFiles(fixture.Path, "*.pdf"));
        var broken = Pdf.ToArray();
        broken[^1] ^= 1;
        await File.WriteAllBytesAsync(path, broken);

        Assert.Null(await store.ReadVerifiedAsync(metadata));
    }

    [Fact]
    public async Task MissingArtifactReturnsNoBytes()
    {
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path);
        var metadata = await store.StoreAsync(Pdf);
        File.Delete(Assert.Single(Directory.GetFiles(fixture.Path, "*.pdf")));

        Assert.Null(await store.ReadVerifiedAsync(metadata));
    }

    [Fact]
    public async Task CancelledWriteLeavesNoStageOrPublishedArtifact()
    {
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.StoreAsync(Pdf, cancelled.Token));
        Assert.Empty(Directory.GetFiles(fixture.Path));
    }

    [Fact]
    public async Task InvalidPdfAndOverLimitBytesNeverReachDisk()
    {
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path, maximumBytes: Pdf.Length);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => store.StoreAsync("not-a-pdf"u8.ToArray()));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => store.StoreAsync(Pdf.Concat(new byte[] { 0 }).ToArray()));
        Assert.Empty(Directory.GetFiles(fixture.Path));
    }

    [Fact]
    public void RejectsRelativeDirectoryAndMissingDirectory()
    {
        Assert.Throws<ArgumentException>(() =>
            new IsolatedPrivateReportArtifactStore("relative-path"));
        Assert.Throws<IOException>(() =>
            new IsolatedPrivateReportArtifactStore(
                Path.Combine(Path.GetTempPath(), $"missing-m5-{Guid.NewGuid():N}")));
    }

    [Fact]
    public async Task NewArtifactsAlwaysUseDistinctUnpredictableNames()
    {
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path);
        var first = await store.StoreAsync(Pdf);
        var second = await store.StoreAsync(Pdf);

        Assert.NotEqual(first.ArtifactId, second.ArtifactId);
        Assert.Equal(2, Directory.GetFiles(fixture.Path, "*.pdf").Length);
    }

    [Fact]
    public async Task SymlinkedArtifactIsNeverReadOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new PrivateDirectory();
        var store = new IsolatedPrivateReportArtifactStore(fixture.Path);
        var metadata = await store.StoreAsync(Pdf);
        var original = Assert.Single(Directory.GetFiles(fixture.Path, "*.pdf"));
        var outside = Path.Combine(Path.GetTempPath(), $"m5-private-target-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(outside, Pdf);
            File.Delete(original);
            File.CreateSymbolicLink(original, outside);
            Assert.Null(await store.ReadVerifiedAsync(metadata));
        }
        finally
        {
            File.Delete(original);
            File.Delete(outside);
        }
    }

    private sealed class PrivateDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"buildmind-m5-report-{Guid.NewGuid():N}");

        public PrivateDirectory() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
