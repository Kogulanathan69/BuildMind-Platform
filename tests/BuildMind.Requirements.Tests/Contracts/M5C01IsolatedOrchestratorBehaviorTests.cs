using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Requirements.Tests.Fixtures;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5C01IsolatedOrchestratorBehaviorTests
{
    private static readonly Guid Actor = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static RequirementRevision Current() => SyntheticRequirementFixtures.Revision();

    private static SaveRequirementsRequest FullRequest(RequirementRevisionDto dto) =>
        new(dto.RevisionId, dto.CatalogueVersion, dto.FloorCount, dto.GroundFloorRooms.ToArray(),
            dto.AdditionalSpaces.ToArray(), dto.Relationships.ToArray(), dto.DesignMethod);

    private static (M5C01IsolatedFullSectionOrchestrator Orchestrator, StubValidator Validator, StubWrite Writer, StubRead Reader)
        Setup(RequirementRevisionDto? snapshot, bool authorize = true, M5C01OutcomeKind writeKind = M5C01OutcomeKind.Saved)
    {
        var reader = new StubRead(snapshot);
        var validator = new StubValidator();
        var writer = new StubWrite(writeKind);
        var authorization = new StubAuthorization(authorize);
        var preparation = new IsolatedRequirementAuthorizationPreparation(new StubUser(), authorization);
        var workflow = new M5C01IsolatedWorkflow(preparation, writer);
        return (new M5C01IsolatedFullSectionOrchestrator(reader, validator, workflow), validator, writer, reader);
    }

    [Fact]
    public async Task StaleSection_StopsBeforeValidationOrProtectedWrite()
    {
        var current = new RequirementRevisionDto(Current());
        var (orchestrator, validator, writer, reader) = Setup(current);
        var outcome = await orchestrator.SaveSpacesAsync(current.ProjectId, Guid.NewGuid(),
            new SaveAdditionalSpacesRequest(Guid.NewGuid(), current.CatalogueVersion, []), default);
        Assert.Equal(M5C01OutcomeKind.RequirementRevisionConflict, outcome.Kind);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(0, validator.Calls);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task CrossProjectRead_StopsBeforeValidationOrProtectedWrite()
    {
        var current = new RequirementRevisionDto(Current());
        var (orchestrator, validator, writer, _) = Setup(current);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            orchestrator.SaveFullAsync(Guid.NewGuid(), Guid.NewGuid(), FullRequest(current), default));
        Assert.Equal(0, validator.Calls);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task DeniedAuthority_RejectsPreparedFullWriteWithoutCallingPersistence()
    {
        var current = new RequirementRevisionDto(Current());
        var (orchestrator, validator, writer, _) = Setup(current, authorize: false);
        var outcome = await orchestrator.SaveFullAsync(current.ProjectId, Guid.NewGuid(), FullRequest(current), default);
        Assert.Equal(M5C01OutcomeKind.AccessDenied, outcome.Kind);
        Assert.Equal(1, validator.Calls);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task AuthorizedFullWrite_DispatchesExactlyOneProtectedCommand()
    {
        var current = new RequirementRevisionDto(Current());
        var (orchestrator, validator, writer, _) = Setup(current);
        var outcome = await orchestrator.SaveFullAsync(current.ProjectId, Guid.NewGuid(), FullRequest(current), default);
        Assert.Equal(M5C01OutcomeKind.Saved, outcome.Kind);
        Assert.Equal(1, validator.Calls);
        Assert.Equal(1, writer.Calls);
        Assert.Equal(validator.Prepared!.Id, outcome.SavedRevisionId);
    }

    [Fact]
    public async Task UnknownCommit_RemainsUnknownAndNeverRetries()
    {
        var current = new RequirementRevisionDto(Current());
        var (orchestrator, _, writer, _) = Setup(current, writeKind: M5C01OutcomeKind.CommitOutcomeUnknown);
        var outcome = await orchestrator.SaveFullAsync(current.ProjectId, Guid.NewGuid(), FullRequest(current), default);
        Assert.Equal(M5C01OutcomeKind.CommitOutcomeUnknown, outcome.Kind);
        Assert.Null(outcome.SavedRevisionId);
        Assert.Equal(1, writer.Calls);
    }

    [Fact]
    public async Task CancellationBeforeRead_DoesNotReadOrWrite()
    {
        var current = new RequirementRevisionDto(Current());
        var (orchestrator, validator, writer, reader) = Setup(current);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            orchestrator.SaveFullAsync(current.ProjectId, Guid.NewGuid(), FullRequest(current), cts.Token));
        Assert.Equal(0, reader.Calls);
        Assert.Equal(0, validator.Calls);
        Assert.Equal(0, writer.Calls);
    }

    private sealed class StubRead(RequirementRevisionDto? value) : IM5C01AuthorizedSnapshotReadPort
    {
        public int Calls { get; private set; }
        public Task<RequirementRevisionDto?> ReadAuthorizedAsync(Guid projectId, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(value);
        }
    }

    private sealed class StubValidator : IM5C01ValidatedRevisionPreparationPort
    {
        public int Calls { get; private set; }
        public RequirementRevision? Prepared { get; private set; }
        public Task<RequirementRevision> PrepareValidatedAsync(Guid projectId, SaveRequirementsRequest request,
            long nextRevisionNumber, CancellationToken token)
        {
            Calls++;
            var original = Current();
            Prepared = new RequirementRevision(Guid.NewGuid(), projectId, nextRevisionNumber,
                original.SchemaVersion, original.CatalogueVersion, original.Content, original.CreatedAtUtc);
            return Task.FromResult(Prepared);
        }
    }

    private sealed class StubWrite(M5C01OutcomeKind kind) : IM5C01IsolatedProtectedWritePort
    {
        public int Calls { get; private set; }
        public Task<M5C01Outcome> ExecuteOnceAsync(M5C01PreparedCommand command, CancellationToken token)
        {
            Calls++;
            M5C01Outcome outcome = kind == M5C01OutcomeKind.Saved
                ? new(kind, command.Revision.Id)
                : new(kind);
            return Task.FromResult(outcome);
        }
        public Task<M5C01Outcome> ReconcileReadOnlyAsync(Guid projectId, Guid operationId,
            string fingerprint, CancellationToken token) =>
            throw new InvalidOperationException("Unrequested reconciliation must not occur.");
    }

    private sealed class StubUser : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => Actor;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public Guid GetRequiredUserId() => Actor;
    }

    private sealed class StubAuthorization(bool allowed) : IProjectAuthorizationPort
    {
        public Task<ProjectAuthorizationResult> AuthorizeOwnerAsync(Guid projectId,
            Guid authenticatedActorId, CancellationToken cancellationToken)
        {
            ProjectAuthorizationResult result = allowed
                ? new(ProjectAuthorizationStatus.Authorized,
                    new ProjectAuthorizationSnapshot(projectId, authenticatedActorId, new AuthorizationVersion(1)))
                : new(ProjectAuthorizationStatus.Denied);
            return Task.FromResult(result);
        }
    }
}