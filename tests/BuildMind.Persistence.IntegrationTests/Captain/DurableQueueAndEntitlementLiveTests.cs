using System.Text.Json;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Reports.Services;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Identity;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.Planning;
using Microsoft.EntityFrameworkCore;
using static BuildMind.Persistence.IntegrationTests.Captain.CaptainLiveSupport;

namespace BuildMind.Persistence.IntegrationTests.Captain;

public sealed class DurableQueueAndEntitlementLiveTests
{
    [Fact]
    public async Task G11_durable_generation_job_claims_atomically_and_recovers_only_stale_running_jobs()
    {
        await using var db = await SchemaAsync();
        var (owner, project) = await SeedAsync(db);
        var landId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using (var setup = Context(db))
        {
            var landDto = new MetricLandDto
            {
                SchemaVersion = "metric-land/0.1-draft",
                CoordinateSystem = new CoordinateSystemDto { Type = "localCartesian", Unit = "m", Origin = new() { X = 0, Y = 0 }, XDirection = "right", YDirection = "up" },
                Boundary = new PolygonBoundaryDto { Exterior = [new() { X = 0, Y = 0 }, new() { X = 12, Y = 0 }, new() { X = 12, Y = 10 }, new() { X = 0, Y = 10 }, new() { X = 0, Y = 0 }] },
            };
            setup.Add(new LandRevisionRecord
            {
                Id = landId, ProjectId = project, RevisionNumber = 1,
                LandJson = JsonSerializer.Serialize(landDto),
                BoundaryGeometryJson = "{}",
                GeometryHash = "sha256:" + new string('a', 64),
                GeometryDigest = new string('a', 64),
                GeometrySchemaVersion = "metric-land/0.1-draft",
                AreaM2 = 120, EdgeCount = 4, CreatedBy = owner, CreatedAtUtc = now,
            });
            await setup.SaveChangesAsync();
        }

        var jobId = Guid.NewGuid();
        var input = new GenerationInputDto
        {
            SchemaVersion = GenerationSchemas.Input,
            ProjectId = project,
            LandRevisionId = landId,
            RequirementsRevisionId = reqId,
            Land = new MetricLandDto
            {
                SchemaVersion = "metric-land/0.1-draft",
                CoordinateSystem = new CoordinateSystemDto { Type = "localCartesian", Unit = "m", Origin = new() { X = 0, Y = 0 }, XDirection = "right", YDirection = "up" },
                Boundary = new PolygonBoundaryDto { Exterior = [new() { X = 0, Y = 0 }, new() { X = 12, Y = 0 }, new() { X = 12, Y = 10 }, new() { X = 0, Y = 10 }, new() { X = 0, Y = 0 }] },
            },
            RoomProgram = new RoomProgramDto { Level = 0, CatalogueVersion = GenerationSchemas.RoomCatalogue, Rooms = [] },
            AdjacencyPreferences = [],
            RegulatoryEvidence = new RegulatoryEvidenceDto
            {
                Status = RegulatoryEvidenceStatuses.Reviewed,
                RuleSetVersion = "synthetic-v1",
                Constraints = [],
                Gaps = [],
            },
            Seed = 1,
        };
        var workItem = new GenerationWorkItem(project, jobId, owner, 1, input, true);
        var queuedJob = new GenerationJob(jobId, project, owner, "durable-queue-key-01", landId, reqId,
            GenerationJobStatus.Queued, null, null, null, PlanningSchemas.EvidenceModeSynthetic, 1, now, null, [],
            null, JsonSerializer.Serialize(workItem, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        await using (var writerCtx = Context(db))
        {
            var store = new MySqlGenerationJobStore(writerCtx, Transactions(writerCtx));
            Assert.Equal(ProtectedWriteStatus.Written, await store.TryStartAsync(queuedJob, 1, default));

            // Surviving Queued jobs are NOT marked failed on startup recovery.
            Assert.Equal(0, await store.RecoverStaleRunningJobsAsync("WORKER_INTERRUPTED", now.AddMinutes(-5), now, default));
        }

        // First worker atomically claims Queued -> Running; second worker receives null.
        await using var w1 = Context(db);
        await using var w2 = Context(db);
        var s1 = new MySqlGenerationJobStore(w1, Transactions(w1));
        var s2 = new MySqlGenerationJobStore(w2, Transactions(w2));
        var claimed1 = await s1.ClaimNextQueuedAsync("worker-a", now, default);
        var claimed2 = await s2.ClaimNextQueuedAsync("worker-b", now, default);
        Assert.NotNull(claimed1);
        Assert.Equal(jobId, claimed1!.JobId);
        Assert.Null(claimed2);

        // Only stale Running jobs whose lease expired are recovered as Failed.
        Assert.Equal(0, await s1.RecoverStaleRunningJobsAsync("WORKER_INTERRUPTED", now.AddMinutes(-1), now, default));
        Assert.Equal(1, await s1.RecoverStaleRunningJobsAsync("WORKER_INTERRUPTED", now.AddMinutes(1), now.AddMinutes(2), default));
        var final = await s1.GetAsync(project, jobId, default);
        Assert.Equal(GenerationJobStatus.Failed, final!.Status);
        Assert.Equal("WORKER_INTERRUPTED", final.ReasonCode);
    }

    [Fact]
    public async Task Staff_temporary_password_sets_MustChangePassword_and_ChangePassword_clears_it()
    {
        await using var db = await SchemaAsync();
        var (adminId, _) = await SeedAsync(db);
        await using (var c = Context(db))
        {
            var email = (await c.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == adminId)).NormalizedEmail;
            await new MySqlAdministrationStore(c, Transactions(c), [], TimeProvider.System).BootstrapAdminAsync(email, default);
        }

        Guid staffId;
        await using (var c = Context(db))
        {
            var store = new MySqlAdministrationStore(c, Transactions(c), [], TimeProvider.System);
            var created = await store.CreateStaffAsync(adminId, $"staff-tmp-{Guid.NewGuid():N}@example.invalid",
                "Temp Pw Staff", [AdminModules.Projects], new PasswordHashService().HashPassword("UnusedInitialSecret-123456"), default);
            Assert.Equal(AdminStatus.Success, created.Status);
            staffId = created.Value;
        }

        string tempPassword;
        await using (var c = Context(db))
        {
            var svc = new StaffInvitationService(
                new MySqlAdministrationStore(c, Transactions(c), [], TimeProvider.System),
                new PasswordHashService(),
                new PasswordResetRepository(c, Transactions(c)),
                new PasswordResetTokenProvider(),
                new SmtpEmailSender(
                    new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpEmailSender>.Instance),
                TimeProvider.System);
            var issued = await svc.IssueTemporaryPasswordAsync(adminId, staffId, default);
            Assert.Equal(AdminStatus.Success, issued.Status);
            Assert.True(issued.Value!.MustChangePassword);
            tempPassword = issued.Value.TemporaryPassword;
        }

        await using (var c = Context(db))
        {
            var state = await new UserSessionStore(c, Transactions(c)).GetAsync(staffId, default);
            Assert.True(state!.MustChangePassword);
            var ok = await new MySqlAccountSecurityStore(c, Transactions(c)).ChangePasswordAsync(
                staffId,
                (await c.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == staffId)).PasswordHash,
                new PasswordHashService().HashPassword("RotatedPermanentPassword!99"),
                DateTimeOffset.UtcNow,
                default);
            Assert.True(ok);
            var after = await new UserSessionStore(c, Transactions(c)).GetAsync(staffId, default);
            Assert.False(after!.MustChangePassword);
            Assert.NotEqual(state.TokenVersion, after.TokenVersion);
            Assert.False(string.IsNullOrEmpty(tempPassword));
        }
    }

    [Fact]
    public async Task D314_entitlement_checkout_idempotency_and_download_credit_consumption_work_in_mysql()
    {
        await using var db = await SchemaAsync();
        var (owner, _) = await SeedAsync(db);
        var now = DateTimeOffset.UtcNow;

        await using var ctx = Context(db);
        var service = new EntitlementService(
            new MySqlEntitlementStore(ctx, Transactions(ctx)),
            new EntitlementOptions { EnforceReportDownloadGate = true, Provider = "sandbox-verified" },
            TimeProvider.System);

        Assert.Equal(EntitlementActionStatus.PaymentRequired,
            await service.AuthorizeReportDownloadAsync(owner, Guid.NewGuid(), default));

        var first = await service.CheckoutAsync(owner, "SINGLE_REPORT", "pay-ref-mysql-001", default);
        var replay = await service.CheckoutAsync(owner, "SINGLE_REPORT", "pay-ref-mysql-001", default);
        Assert.Equal(EntitlementActionStatus.Success, first.Status);
        Assert.Equal(first.Value!.EntitlementId, replay.Value!.EntitlementId);

        Assert.Equal(EntitlementActionStatus.Success,
            await service.AuthorizeReportDownloadAsync(owner, Guid.NewGuid(), default));
        Assert.Equal(EntitlementActionStatus.PaymentRequired,
            await service.AuthorizeReportDownloadAsync(owner, Guid.NewGuid(), default));

        var pro = await service.CheckoutAsync(owner, "PRO_MONTHLY", "pay-ref-mysql-002", default);
        Assert.True(pro.Value!.Unlimited);
        Assert.Equal(EntitlementActionStatus.Success,
            await service.AuthorizeReportDownloadAsync(owner, Guid.NewGuid(), default));
        Assert.Equal(EntitlementActionStatus.Success,
            await service.AuthorizeReportDownloadAsync(owner, Guid.NewGuid(), default));
    }
}
