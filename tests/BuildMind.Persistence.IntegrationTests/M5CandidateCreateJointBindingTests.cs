using System.Data;
using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5CandidateCreateJointBindingTests
{
    [Theory]
    [InlineData(0)] // persisted confirmation, strict same validation ID
    [InlineData(1)] // required but missing
    [InlineData(2)] // optional by explicit synthetic policy, missing
    [InlineData(3)] // revoked confirmation
    [InlineData(4)] // superseded requirements
    [InlineData(5)] // different validation ID
    [InlineData(6)] // policy bound to wrong operation
    [InlineData(7)] // external authority unavailable
    [InlineData(8)] // wrong prepared owner
    [InlineData(9)] // wrong prepared base
    [InlineData(10)] // readiness false
    [InlineData(11)] // stale trusted session (denied before callback)
    [InlineData(12)] // wrong prepared requirements revision
    [InlineData(13)] // missing explicit operation policy
    public async Task CC157_prepared_candidate_requirements_binding(int scenario)
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10));
        var owner = Guid.NewGuid(); var project = Guid.NewGuid(); var plan = Guid.NewGuid();
        var land = Guid.NewGuid(); var baseId = Guid.NewGuid(); var candidate = Guid.NewGuid();
        var validationId = Guid.NewGuid(); var confirmationId = Guid.NewGuid();
        var revision = new RequirementRevision(Guid.NewGuid(), project, 1, "requirements-v1", "synthetic-step157-v1",
            new RequirementContent(1, [new RoomCount("bedroom", 1)], designMethod: "METHOD"), now.AddMinutes(-10));
        var scope = new ProjectAuthorizationSnapshot(project, owner, new AuthorizationVersion(1));
        await using (var setup = Context(db))
        {
            await setup.Database.MigrateAsync();
            // Only this fixture's unique disposable DB, never an application database.
            await setup.Database.ExecuteSqlRawAsync(M5PersistedConfirmationCandidate.ProposedSchema);
            var email = $"{owner:N}@example.invalid";
            setup.AddRange(new UserRecord { Id = owner, Email = email, NormalizedEmail = email.ToUpperInvariant(),
                PasswordHash = "synthetic", IsActive = true, TokenVersion = 1, CreatedAtUtc = now },
                new ProjectRecord { Id = project, OwnerId = owner, Name = "isolated CC157", Status = "Created", Revision = 1, CreatedAtUtc = now });
            await setup.SaveChangesAsync();
            var repository = new RequirementRevisionRepository(setup, new TransactionRunner(new DbContextTransactionSource(setup)));
            Assert.Equal(RequirementSaveStatus.Saved, (await repository.TrySaveAuthorizedAtomicallyAsync(owner, 1, null, revision, default)).Status);
        }
        if (scenario is not (1 or 2))
        {
            await using var c = Context(db);
            await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var persisted = new M5PersistedConfirmationCandidate(c);
            Assert.Equal(M5ConfirmationStatus.Confirmed, (await persisted.ConfirmAsync(scope, 1, revision.Id, confirmationId, default)).Status);
            if (scenario == 3)
                Assert.Equal(M5ConfirmationStatus.Revoked, (await persisted.RevokeAsync(scope, 1, revision.Id, confirmationId, Guid.NewGuid(), default)).Status);
            await tx.CommitAsync();
        }
        if (scenario == 4)
        {
            await using var writer = Context(db);
            var next = new RequirementRevision(Guid.NewGuid(), project, 2, revision.SchemaVersion, revision.CatalogueVersion,
                new RequirementContent(1, [new RoomCount("bedroom", 2)], designMethod: "METHOD"), now.AddMinutes(-1));
            var repository = new RequirementRevisionRepository(writer, new TransactionRunner(new DbContextTransactionSource(writer)));
            Assert.Equal(RequirementSaveStatus.Saved, (await repository.TrySaveAuthorizedAtomicallyAsync(owner, 1, revision.Id, next, default)).Status);
        }
        const string schema = "0.1-draft";
        var geometryRevision = scenario == 12 ? Guid.NewGuid() : revision.Id;
        // Reuse the exact M3 contract fixture; replace only its four scope IDs.
        var json = File.ReadAllText(GeometryFixture())
            .Replace("00000000-0000-4000-8000-000000000001", project.ToString(), StringComparison.Ordinal)
            .Replace("00000000-0000-4000-8000-000000000002", plan.ToString(), StringComparison.Ordinal)
            .Replace("00000000-0000-4000-8000-000000000003", land.ToString(), StringComparison.Ordinal)
            .Replace("00000000-0000-4000-8000-000000000004", geometryRevision.ToString(), StringComparison.Ordinal);
        var geometry = FrozenGeometrySnapshot.Create(schema, json, PlanRevisionService.ComputeGeometryHash(json));
        var validation = FrozenValidationEvidence.Create(validationId, "synthetic-step157-v1", geometry.GeometryHash,
            land, geometryRevision, true, true, "VERIFIED", false, now);
        var prepared = PreparedCandidateSnapshot.Create(candidate, scenario == 8 ? Guid.NewGuid() : owner,
            scenario == 9 ? Guid.NewGuid() : baseId, land, geometryRevision, geometry, validation, now, now.AddMinutes(5));
        var mutation = AtomicMutationScope.Create(project, plan, Guid.NewGuid(), ProvisionalMutationOperation.CandidateCreate, owner, scope.Version);
        using var payload = JsonDocument.Parse("{\"deltaX\":1.25,\"deltaY\":-0.5}");
        var command = new PlanEditCommandDto { CommandId = Guid.NewGuid(), CommandType = PlanEditCommandTypes.MoveRoom,
            FloorId = Guid.Parse("00000000-0000-4000-8000-000000000005"), TargetId = Guid.Parse("00000000-0000-4000-8000-000000000006"), Payload = payload.RootElement.Clone() };
        var fingerprint = MutationFingerprintProfileV1.Compute(new CandidateCreateFingerprintInput(
            new MutationFingerprintScope(project, plan, mutation.OperationId, owner, scope.Version), baseId, land, revision.Id, schema, command));
        var request = CandidateCreateMutationRequest.Create(mutation, new AuthorizationBinding(project, owner, scope.Version),
            new MutationIdentity(mutation.OperationId, mutation.Operation, MutationFingerprintProfileV1.ProfileNumber, fingerprint),
            baseId, land, revision.Id, schema, command);
        await using var joint = Context(db);
        var boundary = new M3MutationTransactionBoundary(joint, new TransactionRunner(new DbContextTransactionSource(joint)));
        var calls = 0;
        // Reuse the existing terminal session-aware boundary as a test harness ONLY.
        // This does not implement Candidate Create or establish a general operation contract.
        Task<M5JointAuthorityResult> Check() => boundary.ExecuteCandidateTerminalAsync(mutation, scenario == 11 ? 2 : 1, async token =>
        {
            calls++;
            var tx = joint.Database.CurrentTransaction;
            Assert.NotNull(tx);
            Assert.Equal(IsolationLevel.ReadCommitted, tx!.GetDbTransaction().IsolationLevel);
            var provider = new M5RequirementsRevisionProviderCandidate(joint);
            var current = await provider.GetCurrentAsync(scope, token);
            Assert.Equal(M5ApplicableRequirementsStatus.Current, current.Status);
            var historical = await provider.GetExactAsync(scope, revision.Id, token);
            Assert.Equal(M5ExactRequirementsStatus.Found, historical.Status);
            Assert.Equal(revision.Id, historical.Snapshot!.Id);
            Assert.Equal(scenario == 4 ? M3LockedRequirementsHeadStatus.Stale : M3LockedRequirementsHeadStatus.Matches,
                await new M3LockedRequirementsHeadGuard(joint).CheckAsync(project, revision.Id, token));
            var dependencies = new FixtureDependencies(scenario, validationId);
            var authority = new M5PersistedRequirementsAuthorityCandidate(joint, 1, dependencies);
            var result = await new M5PreparedCandidateRequirementsBindingCandidate(joint, authority, TimeProvider.System)
                .VerifyAsync(request, prepared, "synthetic-step157-catalogue", revision.CatalogueVersion, token);
            Assert.Same(tx, joint.Database.CurrentTransaction);
            if (scenario is 4 or 8 or 9 or 12) Assert.Equal(0, dependencies.Calls);
            return result;
        }, default);
        if (scenario == 11)
        {
            await Assert.ThrowsAsync<M3MutationAuthorizationDeniedException>(async () => { await Check(); });
            Assert.Equal(0, calls); return;
        }
        var actual = await Check();
        Assert.Equal(1, calls);
        var expected = scenario switch
        {
            0 or 2 => M5JointAuthorityStatus.AuthorityChecksMatch,
            1 => M5JointAuthorityStatus.ConfirmationRequired,
            3 or 7 or 13 => M5JointAuthorityStatus.AuthorityUnavailable,
            4 => M5JointAuthorityStatus.Stale,
            5 or 8 or 9 or 12 => M5JointAuthorityStatus.BindingMismatch,
            6 => M5JointAuthorityStatus.AuthorityMismatch,
            10 => M5JointAuthorityStatus.ReadinessRejected,
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        Assert.Equal(expected, actual.Status);
        if (scenario is 0 or 2)
        {
            Assert.Equal(revision.Id, actual.Snapshot!.RequirementsRevisionId);
            Assert.Equal(validationId, actual.ValidationId);
            Assert.Equal(scenario == 0 ? (Guid?)confirmationId : null, actual.ConfirmationId);
        }
        else Assert.Null(actual.Snapshot);
        // No candidate or receipt was written by the requirements-only composition.
    }

    private sealed class FixtureDependencies(int scenario, Guid validationId) : IM5PersistedAuthorityDependenciesCandidate
    {
        public int Calls { get; private set; }
        public Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope,
            M5AuthorityRequest request, RequirementRevision revision, M5ConfirmationObservation? confirmation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls++;
            if (scenario == 7) return Task.FromResult<M5AuthorityObservation?>(null);
            // Synthetic observations only: no claimed M1/M2/M6/M7 authority.
            var binding = M5RequirementsEvidenceBinding.Capture(revision, scope.ProjectId, request.PlanId, request.CandidateId,
                scope.Version.Value, request.CatalogueIdentity, request.CatalogueVersion, request.GeometrySha256);
            var catalogue = new RequirementCatalogue(revision.CatalogueVersion, revision.SchemaVersion, new(1,2),
                [new("bedroom",new(1,3),true)], [], [], ["METHOD"], true);
            var readiness = new RequirementReadinessContext(scope.ProjectId, scope.ActorId, request.LandRevisionId, revision, catalogue, scenario != 10);
            var policy = new M5ConfirmationPolicyObservation(request.OperationId,
                scenario == 6 ? M5ConsumingOperation.CandidateApply : request.Operation, revision.Id, "synthetic-step157-v1",
                scenario == 2 ? M5ConfirmationRequirement.NotRequired : M5ConfirmationRequirement.Required);
            var validation = new M5TrustedValidationObservation(scenario == 5 ? Guid.NewGuid() : validationId,
                "synthetic", "fixture", "v1", request.OperationId, request.Operation, request.LandRevisionId,
                confirmation?.ConfirmationId, RequirementReadinessStatus.Ready, binding, true, DateTimeOffset.UtcNow);
            return Task.FromResult<M5AuthorityObservation?>(new(scope.Version.Value, request.CatalogueIdentity, readiness,
                null, validation, scenario == 13 ? null : policy));
        }
    }
    private static string GeometryFixture()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "docs", "proposals", "m3-plan-editor", "PLAN-GEOMETRY-SAMPLE.json");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Exact M3 geometry fixture required.");
    }
    private static BuildMindDbContext Context(DisposableMySqlDatabase db)
    {
        var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(builder, db.ConnectionString, 30);
        return new(builder.Options);
    }
}