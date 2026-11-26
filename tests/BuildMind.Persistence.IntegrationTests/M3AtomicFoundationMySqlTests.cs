using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M3AtomicFoundationMySqlTests
{
    [Fact]
    public async Task Database_clock_returns_authoritative_utc_microseconds()
    {
        await using var db =
            await DisposableMySqlDatabase.CreateAsync();

        await using var context =
            BuildMindMigrationTests.CreateContext(
                db.ConnectionString);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var clock = new M3DatabaseUtcClock(context);

        var before = await clock.ReadAsync(
            CancellationToken.None);

        var actual = await clock.ReadAsync(
            CancellationToken.None);

        var after = await clock.ReadAsync(
            CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, actual.Offset);
        Assert.Equal(0L, actual.Ticks % 10);
        Assert.InRange(actual, before, after);

        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Revision_guards_and_candidate_reader_enforce_exact_scope()
    {
        await using var db =
            await DisposableMySqlDatabase.CreateAsync();

        await using var context =
            BuildMindMigrationTests.CreateContext(
                db.ConnectionString);

        await context.Database.MigrateAsync();

        var owner = Guid.NewGuid();
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var candidate = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var validation = Guid.NewGuid();
        var command = Guid.NewGuid();

        const string geometry = "{\"x\":1.00}";
        var hash = PlanRevisionService.ComputeGeometryHash(geometry);
        var digest = Convert.FromHexString(hash[7..]);

        var instant = new DateTimeOffset(
            2026, 11, 25, 0, 0, 0, TimeSpan.Zero);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users
                (id,email,normalized_email,password_hash,
                 is_active,created_at_utc)
            VALUES
                ({owner},'foundation@example.invalid',
                 'FOUNDATION@EXAMPLE.INVALID',
                 'synthetic',1,UTC_TIMESTAMP(6));
            """);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO projects
                (id,owner_id,name,status,revision,created_at_utc)
            VALUES
                ({project},{owner},'M3 foundation',
                 'Created',1,UTC_TIMESTAMP(6));
            """);

        context.Add(new PlanRecord
        {
            ProjectId = project,
            PlanId = plan
        });

        await context.SaveChangesAsync();

        context.Add(new PlanRevisionRecord
        {
            ProjectId = project,
            PlanId = plan,
            RevisionId = revision,
            VersionNumber = 1,
            GeometrySchemaVersion = "synthetic",
            GeometryJson = geometry,
            GeometryHash = hash,
            LandRevisionId = land,
            RequirementsRevisionId = requirements,
            CreatedBy = owner,
            CreatedAtUtc = instant,
            ValidationId = validation,
            ValidatorVersion = "synthetic",
            ValidationGeometryHash = hash,
            GeometryValid = true,
            RequirementsMatch = true,
            RegulatoryEvidenceStatus = "VERIFIED",
            HasBlockingIssues = false,
            ValidatedAtUtc = instant,
            ValidationIssueCodesJson = "[]"
        });

        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE plans
            SET head_revision_id = {revision}
            WHERE project_id = {project}
              AND plan_id = {plan};
            """);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO plan_edit_candidates
            (project_id,plan_id,candidate_id,owner_id,
             base_revision_id,land_revision_id,
             requirements_revision_id,command_id,
             geometry_json,geometry_hash,geometry_schema_version,
             validation_id,validator_version,validation_geometry_hash,
             geometry_valid,requirements_match,regulatory_evidence_status,
             has_blocking_issues,validation_issue_codes_json,
             validated_at_utc,created_at_utc,expires_at_utc,status)
            VALUES
            ({project},{plan},{candidate},{owner},
             {revision},{land},{requirements},{command},
             {geometry},{digest},'synthetic',
             {validation},'synthetic',{digest},
             1,1,'VERIFIED',0,'[]',
             UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),
             DATE_ADD(UTC_TIMESTAMP(6),INTERVAL 1 HOUR),
             'Pending');
            """);

        context.ChangeTracker.Clear();

        var scope = AtomicMutationScope.Create(
            project, plan, Guid.NewGuid(),
            ProvisionalMutationOperation.CandidateCreate,
            owner, new AuthorizationVersion(1));

        var boundary = new M3MutationTransactionBoundary(
            context,
            new TransactionRunner(
                new DbContextTransactionSource(context)));

        // Missing requirement head must not be accepted.
        await boundary.ExecuteAsync(scope, async token =>
        {
            var guard = new M3LockedRequirementsHeadGuard(context);

            Assert.Equal(
                M3LockedRequirementsHeadStatus.Missing,
                await guard.CheckAsync(project, requirements, token));

            return true;
        }, CancellationToken.None);

        // Seed the real requirements revision through the existing
        // repository, outside the M3 protected transaction.
        var requirementRevision = new RequirementRevision(
            requirements,
            project,
            1,
            "requirements-v1",
            "catalogue-2026.11",
            new RequirementContent(
                2,
                [new RoomCount("bedroom", 3),
                 new RoomCount("kitchen", 1)],
                relationships:
                [new RoomRelationshipPreference(
                    "kitchen", "bedroom", "not-adjacent")]),
            instant);

        await using (var requirementContext =
            BuildMindMigrationTests.CreateContext(db.ConnectionString))
        {
            var repository = new RequirementRevisionRepository(
                requirementContext,
                new TransactionRunner(
                    new DbContextTransactionSource(requirementContext)));

            var saved = await repository.TrySaveAuthorizedAtomicallyAsync(
                owner, 1, null, requirementRevision,
                CancellationToken.None);

            Assert.Equal(RequirementSaveStatus.Saved, saved.Status);
        }

        // Verify the exact current requirements head.
        await boundary.ExecuteAsync(scope, async token =>
        {
            var guard = new M3LockedRequirementsHeadGuard(context);

            Assert.Equal(
                M3LockedRequirementsHeadStatus.Matches,
                await guard.CheckAsync(project, requirements, token));

            Assert.Equal(
                M3LockedRequirementsHeadStatus.Stale,
                await guard.CheckAsync(project, Guid.NewGuid(), token));

            return true;
        }, CancellationToken.None);

        // Verify plan and base-input binding independently.
        await boundary.ExecuteAsync(scope, async token =>
        {
            var guard = new M3LockedPlanHeadGuard(context);

            Assert.Equal(
                M3LockedPlanHeadStatus.Matches,
                await guard.CheckAsync(
                    scope, revision, land, requirements, token));

            Assert.Equal(
                M3LockedPlanHeadStatus.StaleHead,
                await guard.CheckAsync(
                    scope, Guid.NewGuid(), land, requirements, token));

            Assert.Equal(
                M3LockedPlanHeadStatus.BaseInputMismatch,
                await guard.CheckAsync(
                    scope, revision, Guid.NewGuid(), requirements, token));

            Assert.Equal(
                M3LockedPlanHeadStatus.BaseInputMismatch,
                await guard.CheckAsync(
                    scope, revision, land, Guid.NewGuid(), token));

            return true;
        }, CancellationToken.None);

        await boundary.ExecuteAsync(scope, async token =>
        {
            var reader = new M3LockedCandidateReader(context);

            var result = await reader.ReadAsync(
                project, plan, candidate, owner, token);

            Assert.NotNull(result);

            Assert.Equal(project, result.ProjectId);
            Assert.Equal(plan, result.PlanId);
            Assert.Equal(candidate, result.CandidateId);
            Assert.Equal(owner, result.OwnerId);
            Assert.Equal(revision, result.BaseRevisionId);
            Assert.Equal(land, result.LandRevisionId);
            Assert.Equal(requirements, result.RequirementsRevisionId);
            Assert.Equal(hash, result.GeometryHash);
            Assert.Equal(geometry, result.GeometryJson);
            Assert.Equal("Pending", result.Status.ToString());
            Assert.Equal(EntityState.Detached,
                context.Entry(result).State);

            var authoritativeNow = await new M3DatabaseUtcClock(context)
                .ReadAsync(token);

            Assert.Equal(
                M3PersistedCandidateState.Eligible,
                M3PersistedCandidateGuard.Evaluate(
                    result,
                    new M3PersistedCandidateExpectation(
                        project,
                        plan,
                        candidate,
                        owner,
                        revision,
                        land,
                        requirements,
                        hash,
                        validation),
                    authoritativeNow));

            Assert.Equal(
                M3PersistedCandidateState.BindingMismatch,
                M3PersistedCandidateGuard.Evaluate(
                    result,
                    new M3PersistedCandidateExpectation(
                        project,
                        plan,
                        candidate,
                        owner,
                        revision,
                        land,
                        requirements,
                        hash,
                        Guid.NewGuid()),
                    authoritativeNow));

            Assert.Null(await reader.ReadAsync(
                project, plan, candidate,
                Guid.NewGuid(), token));

            Assert.Null(await reader.ReadAsync(
                Guid.NewGuid(), plan, candidate,
                owner, token));

            Assert.Null(await reader.ReadAsync(
                project, Guid.NewGuid(), candidate,
                owner, token));

            Assert.Null(await reader.ReadAsync(
                project, plan, Guid.NewGuid(),
                owner, token));

            // Independent connection attempts to modify the
            // candidate while the protected reader holds its lock.
            await using var contender =
                BuildMindMigrationTests.CreateContext(
                    db.ConnectionString);

            await contender.Database.OpenConnectionAsync(token);

            await contender.Database.ExecuteSqlRawAsync(
                "SET SESSION innodb_lock_wait_timeout = 1",
                token);

            var lockFailure = await Assert.ThrowsAsync<
                MySql.Data.MySqlClient.MySqlException>(
                async () =>
                {
                    await contender.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE plan_edit_candidates
                        SET expires_at_utc =
                            DATE_ADD(expires_at_utc, INTERVAL 1 HOUR)
                        WHERE project_id = {project}
                          AND plan_id = {plan}
                          AND candidate_id = {candidate}
                          AND owner_id = {owner};
                        """, token);
                });

            Assert.Equal(1205, lockFailure.Number);

            var unchanged = await reader.ReadAsync(
                project, plan, candidate, owner, token);

            Assert.NotNull(unchanged);
            Assert.Equal(result.ExpiresAtUtc, unchanged.ExpiresAtUtc);

            return true;
        }, CancellationToken.None);

        // The protected transaction has completed.
        // An independent connection must now be able to write.
        await using var afterRelease =
            BuildMindMigrationTests.CreateContext(
                db.ConnectionString);

        var affected = await afterRelease.Database
            .ExecuteSqlInterpolatedAsync($"""
                UPDATE plan_edit_candidates
                SET expires_at_utc =
                    DATE_ADD(expires_at_utc, INTERVAL 1 HOUR)
                WHERE project_id = {project}
                  AND plan_id = {plan}
                  AND candidate_id = {candidate}
                  AND owner_id = {owner};
                """);

        Assert.Equal(1, affected);
    }
}
