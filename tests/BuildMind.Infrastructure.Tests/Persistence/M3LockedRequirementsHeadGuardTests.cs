using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.DesignTime;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3LockedRequirementsHeadGuardTests
{
    [Fact]
    public void Exact_revision_matches()
    {
        var id = Guid.NewGuid();
        Assert.Equal(M3LockedRequirementsHeadStatus.Matches,
            M3LockedRequirementsHeadGuard.Compare(id, id, 1));
    }

    [Fact]
    public void Different_revision_is_stale() =>
        Assert.Equal(M3LockedRequirementsHeadStatus.Stale,
            M3LockedRequirementsHeadGuard.Compare(Guid.NewGuid(), Guid.NewGuid(), 2));

    [Fact]
    public void Missing_head_is_not_a_match() =>
        Assert.Equal(M3LockedRequirementsHeadStatus.Missing,
            M3LockedRequirementsHeadGuard.Compare(Guid.NewGuid(), null, null));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Invalid_revision_number_fails_closed(long number) =>
        Assert.Throws<InvalidDataException>(() =>
            M3LockedRequirementsHeadGuard.Compare(Guid.NewGuid(), Guid.NewGuid(), number));

    [Fact]
    public void Empty_persisted_identity_fails_closed() =>
        Assert.Throws<InvalidDataException>(() =>
            M3LockedRequirementsHeadGuard.Compare(Guid.NewGuid(), Guid.Empty, 1));

    [Fact]
    public async Task Missing_transaction_fails_before_database_access()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(DatabaseOptionsTests.ValidConnection);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M3LockedRequirementsHeadGuard(context).CheckAsync(CreateRequest(), CancellationToken.None));
    }

    [Fact]
    public async Task Cancelled_check_fails_before_database_access()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(DatabaseOptionsTests.ValidConnection);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M3LockedRequirementsHeadGuard(context).CheckAsync(CreateRequest(), new CancellationToken(true)));
    }

    [Fact]
    public async Task Reusable_guard_rejects_empty_project()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new M3LockedRequirementsHeadGuard(context).CheckAsync(
                Guid.Empty, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Reusable_guard_rejects_empty_revision()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new M3LockedRequirementsHeadGuard(context).CheckAsync(
                Guid.NewGuid(), Guid.Empty, CancellationToken.None));
    }

    [Fact]
    public async Task Reusable_guard_requires_transaction()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M3LockedRequirementsHeadGuard(context).CheckAsync(
                Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Reusable_guard_preserves_cancellation()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M3LockedRequirementsHeadGuard(context).CheckAsync(
                Guid.NewGuid(), Guid.NewGuid(), new CancellationToken(true)));
    }

    private static CandidateCreateMutationRequest CreateRequest()
    {
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var baseRevision = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var version = new AuthorizationVersion(1);

        var scope = AtomicMutationScope.Create(
            project, plan, operation,
            ProvisionalMutationOperation.CandidateCreate,
            actor, version);

        using var payload = JsonDocument.Parse(
            "{\"deltaX\":1.25,\"deltaY\":-0.5}");

        var command = new PlanEditCommandDto
        {
            CommandId = Guid.NewGuid(),
            CommandType = PlanEditCommandTypes.MoveRoom,
            FloorId = Guid.NewGuid(),
            TargetId = Guid.NewGuid(),
            Payload = payload.RootElement.Clone()
        };

        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateCreateFingerprintInput(
                new MutationFingerprintScope(
                    project, plan, operation, actor, version),
                baseRevision, land, requirements,
                GeometrySchemaInfo.DraftVersion, command));

        var request = CandidateCreateMutationRequest.Create(
            scope,
            new AuthorizationBinding(project, actor, version),
            new MutationIdentity(
                operation,
                ProvisionalMutationOperation.CandidateCreate,
                MutationFingerprintProfileV1.ProfileNumber,
                fingerprint),
            baseRevision, land, requirements,
            GeometrySchemaInfo.DraftVersion,
            command);

        return request;
    }
}
