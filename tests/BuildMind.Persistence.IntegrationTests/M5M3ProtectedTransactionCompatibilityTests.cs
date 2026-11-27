using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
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

public sealed class M5M3ProtectedTransactionCompatibilityTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task JT01_shared_transaction_scenarios(int scenario)
    {
        await using var db =
            await DisposableMySqlDatabase.CreateAsync();

        await using (var migration = Context(db))
        {
            await migration.Database.MigrateAsync();
        }

        var project = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var candidateId = Guid.NewGuid();

        var first = Revision(project, 1);
        var second = Revision(project, 2);

        await using (var seed = Context(db))
        {
            var email = $"{owner:N}@example.invalid";

            seed.AddRange(
                new UserRecord
                {
                    Id = owner,
                    Email = email,
                    NormalizedEmail = email.ToUpperInvariant(),
                    PasswordHash = "synthetic",
                    IsActive = true,
                    CreatedAtUtc = Now
                },
                new ProjectRecord
                {
                    Id = project,
                    OwnerId = owner,
                    Name = "joint-transaction-test",
                    Status = "Created",
                    Revision = 1,
                    CreatedAtUtc = Now
                });

            await seed.SaveChangesAsync();

            var repository = new RequirementRevisionRepository(
                seed,
                new TransactionRunner(
                    new DbContextTransactionSource(seed)));

            var firstSave =
                await repository.TrySaveAuthorizedAtomicallyAsync(
                    owner, 1, null, first, default);

            Assert.Equal(
                RequirementSaveStatus.Saved,
                firstSave.Status);

            if (scenario == 4)
            {
                var secondSave =
                    await repository.TrySaveAuthorizedAtomicallyAsync(
                        owner, 1, first.Id, second, default);

                Assert.Equal(
                    RequirementSaveStatus.Saved,
                    secondSave.Status);
            }
        }

        var operation = scenario switch
        {
            0 => ProvisionalMutationOperation.CandidateCreate,
            1 => ProvisionalMutationOperation.CandidateApply,
            2 => ProvisionalMutationOperation.PlanRevisionAppend,
            3 => ProvisionalMutationOperation.FinalPlanConfirmation,
            _ => ProvisionalMutationOperation.CandidateCreate
        };

        var version = new AuthorizationVersion(
            scenario == 6 ? 2 : 1);

        var mutationScope = AtomicMutationScope.Create(
            project,
            plan,
            Guid.NewGuid(),
            operation,
            owner,
            version);

        var requirementsScope = new ProjectAuthorizationSnapshot(
            project, owner, version);

        await using var context = Context(db);

        var boundary = new M3MutationTransactionBoundary(
            context,
            new TransactionRunner(
                new DbContextTransactionSource(context)));

        var calls = 0;

        async Task<bool> Execute(CancellationToken token)
        {
            calls++;

            var transaction = context.Database.CurrentTransaction;

            Assert.NotNull(transaction);

            Assert.Equal(
                IsolationLevel.ReadCommitted,
                transaction!.GetDbTransaction().IsolationLevel);

            // Exercise the real M3 requirements guard.
            var m3 = await new M3LockedRequirementsHeadGuard(context)
                .CheckAsync(project, first.Id, token);

            // Exercise the real M5 persisted requirements verifier
            // inside exactly the same M3-owned transaction.
            var m5 = await new M5ApplicableRequirementsCandidate(context)
                .VerifyAsync(requirementsScope, first.Id, token);

            Assert.Same(
                transaction,
                context.Database.CurrentTransaction);

            if (scenario == 4)
            {
                Assert.Equal(
                    M3LockedRequirementsHeadStatus.Stale, m3);

                Assert.Equal(
                    M5ApplicableRequirementsStatus.Stale,
                    m5.Status);

                Assert.Null(m5.Snapshot);

                throw new InvalidOperationException(
                    "STALE_REQUIREMENTS_REJECTED");
            }

            Assert.Equal(
                M3LockedRequirementsHeadStatus.Matches, m3);

            Assert.Equal(
                M5ApplicableRequirementsStatus.Current,
                m5.Status);

            Assert.Equal(first.Id, m5.Snapshot!.Id);

            // Verify the explicit representation conversion only.
            // This does not establish M6 validator provenance.
            const string geometry = "{\"x\":1.00}";

            var canonicalHash =
                PlanRevisionService.ComputeGeometryHash(geometry);

            Assert.StartsWith("sha256:", canonicalHash);
            Assert.Equal(71, canonicalHash.Length);

            var digest = canonicalHash[7..];

            var binding =
                M5RequirementsEvidenceBinding.Capture(
                    m5.Snapshot!,
                    project,
                    plan,
                    candidateId,
                    version.Value,
                    "synthetic-catalogue",
                    m5.Snapshot!.CatalogueVersion,
                    digest);

            Assert.Equal(
                digest.ToUpperInvariant(),
                binding.GeometrySha256);

            var current =
                await new M5RequirementsRevisionProviderCandidate(context)
                    .GetCurrentAsync(requirementsScope, token);

            Assert.Equal(
                M5ApplicableRequirementsStatus.Current,
                current.Status);

            Assert.Equal(first.Id, current.Snapshot!.Id);

            var composition =
                await new M5RequirementsEvidenceCompositionCandidate(context)
                    .VerifyAsync(
                        requirementsScope,
                        first.Id,
                        plan,
                        candidateId,
                        "synthetic-catalogue",
                        first.CatalogueVersion,
                        digest,
                        binding,
                        token);

            Assert.Equal(
                M5EvidenceCompositionStatus.InputsMatch,
                composition);

            Assert.Same(
                transaction,
                context.Database.CurrentTransaction);

            if (scenario == 5)
            {
                // Exercise real database rollback under the actual
                // M3 boundary, using an isolated test-only update.
                var changed = await context.Set<ProjectRecord>()
                    .Where(p => p.Id == project)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(
                            p => p.Name,
                            "temporary-joint-update"),
                        token);

                Assert.Equal(1, changed);

                throw new InvalidOperationException(
                    "JOINT_ROLLBACK_PROBE");
            }

            return true;
        }

        if (scenario == 4 || scenario == 5)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => boundary.ExecuteAsync(
                    mutationScope, Execute, default));

            Assert.Equal(
                scenario == 4
                    ? "STALE_REQUIREMENTS_REJECTED"
                    : "JOINT_ROLLBACK_PROBE",
                error.Message);
        }
        else if (scenario == 6)
        {
            await Assert.ThrowsAsync<M3MutationAuthorizationDeniedException>(
                () => boundary.ExecuteAsync(
                    mutationScope, Execute, default));
        }
        else
        {
            Assert.True(await boundary.ExecuteAsync(
                mutationScope, Execute, default));
        }

        Assert.Equal(scenario == 6 ? 0 : 1, calls);
        Assert.Null(context.Database.CurrentTransaction);

        await using var check = Context(db);

        var name = await check.Set<ProjectRecord>()
            .Where(p => p.Id == project)
            .Select(p => p.Name)
            .SingleAsync();

        Assert.Equal("joint-transaction-test", name);
    }

    // Exercises the actual session-aware M3 boundary available on PR123.
    // This is a guard composition test, not a Candidate Reject/Create/Apply write.
    [Theory]
    [InlineData(0)] // correct session and current revision
    [InlineData(1)] // stale token version
    [InlineData(2)] // user disabled after requirements were stored
    [InlineData(3)] // invalid zero token version
    [InlineData(4)] // stale project authorization version
    [InlineData(5)] // stale requirements head
    [InlineData(6)] // wrong actor
    public async Task JT02_session_boundary_and_persisted_requirements(int scenario)
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        await using (var migration = Context(db))
            await migration.Database.MigrateAsync();

        var project = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var first = Revision(project, 1);
        var second = Revision(project, 2);
        await using (var seed = Context(db))
        {
            var email = $"{owner:N}@example.invalid";
            seed.AddRange(new UserRecord
            {
                Id = owner, Email = email, NormalizedEmail = email.ToUpperInvariant(),
                PasswordHash = "synthetic", IsActive = true, TokenVersion = 3,
                CreatedAtUtc = Now
            }, new ProjectRecord
            {
                Id = project, OwnerId = owner, Name = "session-boundary-test",
                Status = "Created", Revision = 1, CreatedAtUtc = Now
            });
            await seed.SaveChangesAsync();
            var repository = new RequirementRevisionRepository(seed,
                new TransactionRunner(new DbContextTransactionSource(seed)));
            var saved = await repository.TrySaveAuthorizedAtomicallyAsync(
                owner, 1, null, first, default);
            Assert.Equal(RequirementSaveStatus.Saved, saved.Status);
            if (scenario == 5)
            {
                var next = await repository.TrySaveAuthorizedAtomicallyAsync(
                    owner, 1, first.Id, second, default);
                Assert.Equal(RequirementSaveStatus.Saved, next.Status);
            }
        }
        if (scenario == 2)
        {
            await using var revoke = Context(db);
            Assert.Equal(1, await revoke.Set<UserRecord>().Where(u => u.Id == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        }

        var actor = scenario == 6 ? Guid.NewGuid() : owner;
        var version = new AuthorizationVersion(scenario == 4 ? 2 : 1);
        var expectedSession = scenario switch { 1 => 2L, 3 => 0L, _ => 3L };
        var scope = AtomicMutationScope.Create(project, Guid.NewGuid(), Guid.NewGuid(),
            ProvisionalMutationOperation.CandidateReject, actor, version);
        var requirementsScope = new ProjectAuthorizationSnapshot(project, actor, version);
        await using var context = Context(db);
        var boundary = new M3MutationTransactionBoundary(context,
            new TransactionRunner(new DbContextTransactionSource(context)));
        var calls = 0;
        async Task<bool> Observe(CancellationToken token)
        {
            calls++;
            var transaction = context.Database.CurrentTransaction;
            Assert.NotNull(transaction);
            Assert.Equal(IsolationLevel.ReadCommitted, transaction!.GetDbTransaction().IsolationLevel);
            var m3 = await new M3LockedRequirementsHeadGuard(context).CheckAsync(project, first.Id, token);
            var applicable = await new M5ApplicableRequirementsCandidate(context).VerifyAsync(requirementsScope, first.Id, token);
            var current = await new M5RequirementsRevisionProviderCandidate(context).GetCurrentAsync(requirementsScope, token);
            Assert.Same(transaction, context.Database.CurrentTransaction);
            if (scenario == 5)
            {
                Assert.Equal(M3LockedRequirementsHeadStatus.Stale, m3);
                Assert.Equal(M5ApplicableRequirementsStatus.Stale, applicable.Status);
                Assert.Null(applicable.Snapshot);
                Assert.Equal(M5ApplicableRequirementsStatus.Current, current.Status);
                Assert.Equal(second.Id, current.Snapshot!.Id);
                return false;
            }
            Assert.Equal(M3LockedRequirementsHeadStatus.Matches, m3);
            Assert.Equal(M5ApplicableRequirementsStatus.Current, applicable.Status);
            Assert.Equal(M5ApplicableRequirementsStatus.Current, current.Status);
            Assert.Equal(first.Id, applicable.Snapshot!.Id);
            Assert.Equal(first.Id, current.Snapshot!.Id);
            return true;
        }
        if (scenario is 0 or 5)
        {
            var observed = await boundary.ExecuteCandidateTerminalAsync(scope, expectedSession, Observe, default);
            Assert.Equal(scenario == 0, observed);
            Assert.Equal(1, calls);
        }
        else
        {
            await Assert.ThrowsAsync<M3MutationAuthorizationDeniedException>(() =>
                boundary.ExecuteCandidateTerminalAsync(scope, expectedSession, Observe, default));
            Assert.Equal(0, calls);
        }
        Assert.Null(context.Database.CurrentTransaction);
    }

    private static RequirementRevision Revision(
        Guid project, long number)
        => new(
            Guid.NewGuid(),
            project,
            number,
            "requirements-v1",
            "synthetic-joint-v1",
            new RequirementContent(
                2,
                [new RoomCount("bedroom", 3)]),
            Now);

    private static BuildMindDbContext Context(
        DisposableMySqlDatabase db)
    {
        var builder =
            new DbContextOptionsBuilder<BuildMindDbContext>();

        MySqlContextOptions.Apply(
            builder, db.ConnectionString, 30);

        return new(builder.Options);
    }
}