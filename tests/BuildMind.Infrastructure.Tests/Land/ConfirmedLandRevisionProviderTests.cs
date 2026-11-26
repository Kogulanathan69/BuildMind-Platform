using BuildMind.Infrastructure.Integration.Land;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Tests.Land;

public sealed class ConfirmedLandRevisionProviderTests
{
    private static BuildMindDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<BuildMindDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new BuildMindDbContext(options);
    }

    private static LandRevisionRecord Revision(
        Guid projectId,
        Guid revisionId,
        long number) => new()
    {
        Id = revisionId,
        ProjectId = projectId,
        RevisionNumber = number,
        GeometrySchemaVersion = "1.0",
        BoundaryGeometryJson = """{"type":"Polygon","coordinates":[]}""",
        GeometryHash = "sha256:" + new string('a', 64),
        AreaM2 = 100,
        PerimeterM = 40,
        CreatedAtUtc = DateTimeOffset.UtcNow
    };

    private static LandConfirmationRecord Confirmation(
        Guid projectId,
        Guid revisionId) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = projectId,
        LandRevisionId = revisionId,
        ConfirmedByUserId = Guid.NewGuid(),
        ConfirmedAtUtc = DateTimeOffset.UtcNow
    };

    [Fact]
    public async Task GetAsync_ReturnsLatestConfirmedRevision()
    {
        await using var context = CreateContext();
        var projectId = Guid.NewGuid();
        var oldId = Guid.NewGuid();
        var latestId = Guid.NewGuid();

        context.AddRange(
            Revision(projectId, oldId, 1),
            Revision(projectId, latestId, 2));

        context.Add(Confirmation(projectId, latestId));
        await context.SaveChangesAsync();

        var result = await new ConfirmedLandRevisionProvider(context)
            .GetAsync(projectId, latestId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(projectId, result.ProjectId);
        Assert.Equal(latestId, result.RevisionId);
        Assert.Equal("1.0", result.GeometrySchemaVersion);
        Assert.Equal("Polygon", result.BoundaryGeometry.GetProperty("type").GetString());
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenRevisionIsNotConfirmed()
    {
        await using var context = CreateContext();
        var projectId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();

        context.Add(Revision(projectId, revisionId, 1));
        await context.SaveChangesAsync();

        var result = await new ConfirmedLandRevisionProvider(context)
            .GetAsync(projectId, revisionId, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenConfirmedRevisionIsStale()
    {
        await using var context = CreateContext();
        var projectId = Guid.NewGuid();
        var oldId = Guid.NewGuid();
        var latestId = Guid.NewGuid();

        context.AddRange(
            Revision(projectId, oldId, 1),
            Revision(projectId, latestId, 2));

        context.Add(Confirmation(projectId, oldId));
        await context.SaveChangesAsync();

        var result = await new ConfirmedLandRevisionProvider(context)
            .GetAsync(projectId, oldId, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenRevisionBelongsToAnotherProject()
    {
        await using var context = CreateContext();
        var actualProjectId = Guid.NewGuid();
        var requestedProjectId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();

        context.Add(Revision(actualProjectId, revisionId, 1));
        context.Add(Confirmation(actualProjectId, revisionId));
        await context.SaveChangesAsync();

        var result = await new ConfirmedLandRevisionProvider(context)
            .GetAsync(requestedProjectId, revisionId, CancellationToken.None);

        Assert.Null(result);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task GetAsync_ReturnsNull_WhenAnIdentifierIsEmpty(
        bool emptyProjectId,
        bool emptyRevisionId)
    {
        await using var context = CreateContext();

        var projectId = emptyProjectId ? Guid.Empty : Guid.NewGuid();
        var revisionId = emptyRevisionId ? Guid.Empty : Guid.NewGuid();

        var result = await new ConfirmedLandRevisionProvider(context)
            .GetAsync(projectId, revisionId, CancellationToken.None);

        Assert.Null(result);
    }

    [Theory]
    [InlineData("{ invalid json")]
    [InlineData("[1,2,3]")]
    public async Task GetAsync_ReturnsNull_WhenPersistedGeometryJsonIsInvalid(
        string invalidJson)
    {
        await using var context = CreateContext();
        var projectId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var revision = Revision(projectId, revisionId, 1);
        revision.BoundaryGeometryJson = invalidJson;

        context.Add(revision);
        context.Add(Confirmation(projectId, revisionId));
        await context.SaveChangesAsync();

        var result = await new ConfirmedLandRevisionProvider(context)
            .GetAsync(projectId, revisionId, CancellationToken.None);

        Assert.Null(result);
    }

}



