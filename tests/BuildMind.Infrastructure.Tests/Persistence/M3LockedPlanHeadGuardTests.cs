using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.DesignTime;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3LockedPlanHeadGuardTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void Base_input_binding_is_exact(bool wrongLand, bool wrongRequirements, bool matches)
    {
        var request = CreateRequest();
        var result = M3LockedPlanHeadGuard.CompareBaseInputs(request,
            wrongLand ? Guid.NewGuid() : request.LandRevisionId,
            wrongRequirements ? Guid.NewGuid() : request.RequirementsRevisionId);

        Assert.Equal(matches ? M3LockedPlanHeadStatus.Matches :
            M3LockedPlanHeadStatus.BaseInputMismatch, result);
    }

    [Fact]
    public async Task Missing_transaction_fails_closed_before_database_access()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(DatabaseOptionsTests.ValidConnection);
        var guard = new M3LockedPlanHeadGuard(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.CheckAsync(CreateRequest(), CancellationToken.None));
    }

    [Fact]
    public async Task Cancelled_check_fails_before_database_access()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(DatabaseOptionsTests.ValidConnection);
        var guard = new M3LockedPlanHeadGuard(context);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            guard.CheckAsync(CreateRequest(), new CancellationToken(true)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Reusable_guard_rejects_empty_revision_identity(int index)
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        var request = CreateRequest();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new M3LockedPlanHeadGuard(context).CheckAsync(
                request.Scope,
                index == 0 ? Guid.Empty : request.ExpectedBaseRevisionId,
                index == 1 ? Guid.Empty : request.LandRevisionId,
                index == 2 ? Guid.Empty : request.RequirementsRevisionId,
                CancellationToken.None));
    }

    [Fact]
    public async Task Reusable_guard_rejects_null_scope()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            new M3LockedPlanHeadGuard(context).CheckAsync(
                null!, Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Reusable_guard_requires_transaction()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        var request = CreateRequest();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M3LockedPlanHeadGuard(context).CheckAsync(
                request.Scope, request.ExpectedBaseRevisionId,
                request.LandRevisionId, request.RequirementsRevisionId,
                CancellationToken.None));
    }

    [Fact]
    public async Task Reusable_guard_preserves_cancellation()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        var request = CreateRequest();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M3LockedPlanHeadGuard(context).CheckAsync(
                request.Scope, request.ExpectedBaseRevisionId,
                request.LandRevisionId, request.RequirementsRevisionId,
                new CancellationToken(true)));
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
