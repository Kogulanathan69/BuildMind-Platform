using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Xunit;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class AtomicPlanMutationSchemaTests
{
    [Fact]
    public async Task Atomic_schema_enforces_scope_state_receipts_and_rollback()
    {
        await using var database = await DisposableMySqlDatabase.CreateAsync();
        await using var context = BuildMindMigrationTests.CreateContext(database.ConnectionString);
        await context.Database.MigrateAsync();

        var owner = Guid.NewGuid();
        var project = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var otherPlan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var candidate = Guid.NewGuid();
        var confirmation = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();
        var validation = Guid.NewGuid();
        var command = Guid.NewGuid();

        const string geometry = "{\"x\":1.00}";
        var hash = PlanRevisionService.ComputeGeometryHash(geometry);
        var digest = Convert.FromHexString(hash[7..]);
        var instant = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);

        await Execute($"""
            INSERT INTO users
                (id,email,normalized_email,password_hash,is_active,created_at_utc)
            VALUES
                ({owner},'atomic@example.invalid','ATOMIC@EXAMPLE.INVALID','synthetic',1,UTC_TIMESTAMP(6));
            """);

        await Execute($"""
            INSERT INTO projects
                (id,owner_id,name,status,revision,created_at_utc)
            VALUES
                ({project},{owner},'Atomic synthetic','Created',1,UTC_TIMESTAMP(6));
            """);

        context.AddRange(
            new PlanRecord { ProjectId = project, PlanId = plan },
            new PlanRecord { ProjectId = project, PlanId = otherPlan });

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
            ValidatedAtUtc = instant,
            ValidationIssueCodesJson = "[]"
        });

        await context.SaveChangesAsync();

        await Execute($"""
            UPDATE plans SET head_revision_id = {revision}
            WHERE project_id = {project} AND plan_id = {plan};
            """);

        await InsertCandidate(plan, candidate);

        await Reject(1452, () => InsertCandidate(otherPlan, Guid.NewGuid()));

        await Reject(3819, () => Execute($"""
            UPDATE plan_edit_candidates SET status = 'Invalid'
            WHERE project_id = {project} AND plan_id = {plan} AND candidate_id = {candidate};
            """));

        await Reject(3819, () => Execute($"""
            UPDATE plan_edit_candidates SET status = 'Applied'
            WHERE project_id = {project} AND plan_id = {plan} AND candidate_id = {candidate};
            """));

        await Reject(3819, () => Execute($"""
            UPDATE plan_edit_candidates SET expires_at_utc = created_at_utc
            WHERE project_id = {project} AND plan_id = {plan} AND candidate_id = {candidate};
            """));

        await Reject(3819, () => Execute($"""
            UPDATE plan_edit_candidates SET validation_geometry_hash = {new byte[32]}
            WHERE project_id = {project} AND plan_id = {plan} AND candidate_id = {candidate};
            """));

        await Reject(3819, () => Execute($"""
            UPDATE plan_edit_candidates SET has_blocking_issues = 1
            WHERE project_id = {project} AND plan_id = {plan} AND candidate_id = {candidate};
            """));

        await Reject(3819, () => Execute($"""
            UPDATE plan_edit_candidates SET validation_issue_codes_json = 'invalid-json'
            WHERE project_id = {project} AND plan_id = {plan} AND candidate_id = {candidate};
            """));

        await InsertConfirmation(plan, confirmation);
        await Reject(1452, () => InsertConfirmation(otherPlan, Guid.NewGuid()));

        await InsertReceipt(operation, digest, "{}");
        await Reject(1062, () => InsertReceipt(operation, digest, "{}"));
        await Reject(3819, () => InsertReceipt(Guid.NewGuid(), new byte[31], "{}"));
        await Reject(3819, () => InsertReceipt(Guid.NewGuid(), digest, "invalid-json"));

        var rollbackCandidate = Guid.NewGuid();
        var rollbackOperation = Guid.NewGuid();

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await InsertCandidate(plan, rollbackCandidate);
            await InsertReceipt(rollbackOperation, digest, "{}");

            Assert.Equal(2L, await Count("plan_edit_candidates"));
            Assert.Equal(2L, await Count("atomic_plan_mutation_receipts"));

            await transaction.RollbackAsync();
        }

        Assert.Equal(1L, await Count("plan_edit_candidates"));
        Assert.Equal(1L, await Count("final_plan_confirmations"));
        Assert.Equal(1L, await Count("atomic_plan_mutation_receipts"));

        Task<int> Execute(FormattableString sql) =>
            context.Database.ExecuteSqlInterpolatedAsync(sql);

        Task<int> InsertCandidate(Guid targetPlan, Guid id) =>
            Execute($"""
                INSERT INTO plan_edit_candidates
                (project_id,plan_id,candidate_id,owner_id,base_revision_id,
                 land_revision_id,requirements_revision_id,command_id,
                 geometry_json,geometry_hash,geometry_schema_version,
                 validation_id,validator_version,validation_geometry_hash,
                 geometry_valid,requirements_match,regulatory_evidence_status,
                 has_blocking_issues,validation_issue_codes_json,
                 validated_at_utc,created_at_utc,expires_at_utc,status)
                VALUES
                ({project},{targetPlan},{id},{owner},{revision},
                 {land},{requirements},{command},
                 {geometry},{digest},'synthetic',
                 {validation},'synthetic',{digest},
                 1,1,'VERIFIED',0,'[]',
                 UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),
                 DATE_ADD(UTC_TIMESTAMP(6),INTERVAL 1 HOUR),'Pending');
                """);

        Task<int> InsertConfirmation(Guid targetPlan, Guid id) =>
            Execute($"""
                INSERT INTO final_plan_confirmations
                (project_id,plan_id,confirmation_id,exact_revision_id,
                 land_revision_id,requirements_revision_id,geometry_hash,
                 validation_evidence_id,confirmed_by,warning_acknowledged,confirmed_at_utc)
                VALUES
                ({project},{targetPlan},{id},{revision},
                 {land},{requirements},{digest},{validation},{owner},0,UTC_TIMESTAMP(6));
                """);

        Task<int> InsertReceipt(Guid id, byte[] fingerprint, string payload) =>
            Execute($"""
                INSERT INTO atomic_plan_mutation_receipts
                (project_id,plan_id,operation_id,operation,
                 fingerprint_profile_version,fingerprint,authenticated_actor_id,
                 authorization_version,durable_outcome_id,outcome_payload_version,
                 outcome_payload_json,recorded_at_utc)
                VALUES
                ({project},{plan},{id},'CandidateCreate',1,{fingerprint},
                 {owner},1,{candidate},1,{payload},UTC_TIMESTAMP(6));
                """);

        async Task<long> Count(string table)
        {
            Assert.Contains(table, new[]
            {
                "plan_edit_candidates",
                "final_plan_confirmations",
                "atomic_plan_mutation_receipts"
            });

            var query = table switch
            {
                "plan_edit_candidates" =>
                    context.Database.SqlQueryRaw<long>(
                        "SELECT COUNT(*) AS Value FROM plan_edit_candidates"),
                "final_plan_confirmations" =>
                    context.Database.SqlQueryRaw<long>(
                        "SELECT COUNT(*) AS Value FROM final_plan_confirmations"),
                "atomic_plan_mutation_receipts" =>
                    context.Database.SqlQueryRaw<long>(
                        "SELECT COUNT(*) AS Value FROM atomic_plan_mutation_receipts"),
                _ => throw new ArgumentOutOfRangeException(nameof(table))
            };

            return await query.SingleAsync();
        }

        async Task Reject(int number, Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<MySqlException>(action);
            Assert.Equal(number, error.Number);
        }
    }
}
