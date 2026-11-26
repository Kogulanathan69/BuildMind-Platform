using BuildMind.Infrastructure.Persistence.DesignTime;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3LockedCandidateReaderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Empty_identity_fails_before_database_access(
        int index)
    {
        using var context =
            BuildMindDesignTimeDbContextFactory.Create(
                DatabaseOptionsTests.ValidConnection);

        var reader = new M3LockedCandidateReader(context);

        var identities = new[]
        {
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid()
        };

        identities[index] = Guid.Empty;

        var names = new[]
        {
            "projectId",
            "planId",
            "candidateId",
            "trustedActorId"
        };

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => reader.ReadAsync(
                identities[0],
                identities[1],
                identities[2],
                identities[3],
                CancellationToken.None));

        Assert.Equal(names[index], exception.ParamName);
    }

    [Fact]
    public async Task Missing_transaction_fails_before_database_access()
    {
        using var context =
            BuildMindDesignTimeDbContextFactory.Create(
                DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M3LockedCandidateReader(context).ReadAsync(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_is_preserved()
    {
        using var context =
            BuildMindDesignTimeDbContextFactory.Create(
                DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M3LockedCandidateReader(context).ReadAsync(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new CancellationToken(true)));
    }
}
