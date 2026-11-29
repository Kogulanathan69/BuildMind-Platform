using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using Microsoft.EntityFrameworkCore;
using static BuildMind.Persistence.IntegrationTests.Captain.CaptainLiveSupport;

namespace BuildMind.Persistence.IntegrationTests.Captain;

/// <summary>Admin/staff RBAC, proposal queue, tasks and audit chain on disposable MySQL 8.4.</summary>
public sealed class AdministrationLiveTests
{
    private static MySqlAdministrationStore Store(BuildMindDbContext context) =>
        new(context, Transactions(context), [new SystemPolicyProposalApplier()], TimeProvider.System);

    private static async Task<long> TokenVersionAsync(Support.DisposableMySqlDatabase db, Guid user)
    {
        await using var c = Context(db);
        return (await c.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == user)).TokenVersion;
    }

    private static async Task<Guid> AdminAsync(Support.DisposableMySqlDatabase db)
    {
        var (user, _) = await SeedAsync(db);
        await using var c = Context(db);
        var email = (await c.Set<UserRecord>().SingleAsync(u => u.Id == user)).NormalizedEmail;
        await using var c2 = Context(db);
        var result = await Store(c2).BootstrapAdminAsync(email, default);
        Assert.Equal(AdminStatus.Success, result.Status);
        return user;
    }

    private static async Task<Guid> StaffAsync(Support.DisposableMySqlDatabase db, Guid admin, params string[] modules)
    {
        await using var c = Context(db);
        var r = await Store(c).CreateStaffAsync(admin, $"staff-{Guid.NewGuid():N}@example.invalid", "Synthetic Staff", modules, "unusable-hash", default);
        Assert.Equal(AdminStatus.Success, r.Status);
        return r.Value;
    }

    [Fact]
    public async Task A01_bootstrap_grants_admin_once_and_only_to_an_existing_active_account()
    {
        await using var db = await SchemaAsync();
        await using (var c = Context(db))
            Assert.Equal("BOOTSTRAP_ACCOUNT_NOT_FOUND", (await Store(c).BootstrapAdminAsync("NOBODY@EXAMPLE.INVALID", default)).Code);
        var admin = await AdminAsync(db);
        var (other, _) = await SeedAsync(db);
        await using var c2 = Context(db);
        var email = (await c2.Set<UserRecord>().SingleAsync(u => u.Id == other)).NormalizedEmail;
        Assert.Equal("ADMIN_ALREADY_EXISTS", (await Store(c2).BootstrapAdminAsync(email, default)).Code);
        await using var c3 = Context(db);
        Assert.True((await new MySqlPrincipalDirectory(c3).GetAsync(admin, default))!.IsAdmin);
        Assert.False((await new MySqlPrincipalDirectory(c3).GetAsync(other, default))!.IsAdmin);
    }

    [Fact]
    public async Task A02_role_changes_revoke_sessions_and_protect_the_last_admin()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var (user, _) = await SeedAsync(db);
        var before = await TokenVersionAsync(db, user);
        await using (var c = Context(db))
        {
            Assert.Equal("CANNOT_CHANGE_OWN_ROLES", (await Store(c).SetRoleAsync(admin, admin, PrincipalRoles.Admin, false, default)).Code);
            Assert.Equal("ROLE_NOT_ASSIGNABLE", (await Store(c).SetRoleAsync(admin, user, PrincipalRoles.Staff, true, default)).Code);
            Assert.True((await Store(c).SetRoleAsync(admin, user, PrincipalRoles.Admin, true, default)).Value);
            Assert.False((await Store(c).SetRoleAsync(admin, user, PrincipalRoles.Admin, true, default)).Value); // idempotent
        }
        Assert.Equal(before + 1, await TokenVersionAsync(db, user));
        await using (var c = Context(db))
        {
            Assert.Equal(AdminStatus.Success, (await Store(c).SetRoleAsync(user, admin, PrincipalRoles.Admin, false, default)).Status);
            // user is now the only admin; the former admin cannot remove them, and they cannot remove themselves
            Assert.Equal("CANNOT_CHANGE_OWN_ROLES", (await Store(c).SetRoleAsync(user, user, PrincipalRoles.Admin, false, default)).Code);
            Assert.Equal("LAST_ADMIN", (await Store(c).SetAccountActiveAsync(admin, user, false, "test suspension", default)).Code);
        }
    }

    [Fact]
    public async Task A03_concurrent_mutual_admin_revocation_never_leaves_zero_admins()
    {
        await using var db = await SchemaAsync();
        var a = await AdminAsync(db);
        var (b, _) = await SeedAsync(db);
        // Repeated rounds: the race is timing dependent (a single passing round once hid a deadlock cycle).
        for (var round = 0; round < 8; round++)
        {
            await using (var c = Context(db))
            {
                var survivor = (await c.Set<PrincipalRoleRecord>().AsNoTracking().SingleAsync(r => r.Role == PrincipalRoles.Admin && r.IsActive)).UserId;
                var other = survivor == a ? b : a;
                Assert.Equal(AdminStatus.Success, (await Store(c).SetRoleAsync(survivor, other, PrincipalRoles.Admin, true, default)).Status);
            }
            var results = await Task.WhenAll(
                Task.Run(async () => { await using var c = Context(db); return await Store(c).SetRoleAsync(a, b, PrincipalRoles.Admin, false, default); }),
                Task.Run(async () => { await using var c = Context(db); return await Store(c).SetRoleAsync(b, a, PrincipalRoles.Admin, false, default); }));
            Assert.Single(results, r => r.Status == AdminStatus.Success);
            Assert.Single(results, r => r.Code is "LAST_ADMIN" or "CANNOT_CHANGE_OWN_ROLES" || r.Status == AdminStatus.Forbidden
                || (r.Status == AdminStatus.Conflict));
            await using var check = Context(db);
            Assert.Equal(1, await check.Set<PrincipalRoleRecord>().CountAsync(r => r.Role == PrincipalRoles.Admin && r.IsActive));
        }
    }

    [Fact]
    public async Task A04_suspension_revokes_sessions_and_removes_privileges_immediately()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var staff = await StaffAsync(db, admin, AdminModules.Surveys);
        var before = await TokenVersionAsync(db, staff);
        await using (var c = Context(db))
        {
            Assert.Equal("REASON_REQUIRED", (await Store(c).SetAccountActiveAsync(admin, staff, false, " ", default)).Code);
            Assert.Equal("CANNOT_CHANGE_OWN_ACCOUNT", (await Store(c).SetAccountActiveAsync(admin, admin, false, "self", default)).Code);
            Assert.False((await Store(c).SetAccountActiveAsync(admin, staff, false, "synthetic suspension", default)).Value!.IsActive);
        }
        Assert.True(await TokenVersionAsync(db, staff) > before);
        await using var c2 = Context(db);
        var principal = (await new MySqlPrincipalDirectory(c2).GetAsync(staff, default))!;
        Assert.False(principal.IsStaff);
        Assert.False(principal.CanView(AdminModules.Surveys));
    }

    [Fact]
    public async Task A05_staff_scope_changes_are_versioned_and_revoke_sessions()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var staff = await StaffAsync(db, admin, AdminModules.Surveys);
        await using var c = Context(db);
        Assert.Equal("MODULES_INVALID", (await Store(c).SetStaffModulesAsync(admin, staff, ["ROOT"], 1, default)).Code);
        Assert.Equal("STALE_SCOPE_VERSION", (await Store(c).SetStaffModulesAsync(admin, staff, [AdminModules.Reports], 7, default)).Code);
        var before = await TokenVersionAsync(db, staff);
        var updated = await Store(c).SetStaffModulesAsync(admin, staff, [AdminModules.Reports, AdminModules.SystemPolicies], 1, default);
        Assert.Equal(2, updated.Value!.ScopeVersion);
        Assert.Equal(before + 1, await TokenVersionAsync(db, staff));
        await using var c2 = Context(db);
        var principal = (await new MySqlPrincipalDirectory(c2).GetAsync(staff, default))!;
        Assert.False(principal.CanView(AdminModules.Surveys));
        Assert.True(principal.CanView(AdminModules.SystemPolicies));
        Assert.Equal("EMAIL_ALREADY_REGISTERED", (await Store(c2).CreateStaffAsync(admin,
            (await c2.Set<UserRecord>().SingleAsync(u => u.Id == staff)).Email, null, [AdminModules.Reports], "x", default)).Code);
    }

    [Fact]
    public async Task A06_staff_proposals_never_change_live_state_until_admin_approval_and_stale_ones_are_refused()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var staff = await StaffAsync(db, admin, AdminModules.SystemPolicies);
        await using var c = Context(db);
        var s = Store(c);
        Assert.Equal("TARGET_TYPE_UNSUPPORTED", (await s.SubmitProposalAsync(staff, AdminModules.Surveys,
            new SubmitProposalCommand("SYSTEM_POLICY", "a.b", "CREATE", null, "1"), default)).Code);
        Assert.Equal("POLICY_KEY_INVALID", (await s.SubmitProposalAsync(staff, AdminModules.SystemPolicies,
            new SubmitProposalCommand("SYSTEM_POLICY", "Bad Key", "CREATE", null, "1"), default)).Code);
        var create = (await s.SubmitProposalAsync(staff, AdminModules.SystemPolicies,
            new SubmitProposalCommand("SYSTEM_POLICY", "report.retention_days", "CREATE", null, "{\"days\":30}"), default)).Value!;
        Assert.Empty(await s.ListPoliciesAsync(default)); // pending: live unchanged

        var rejected = await s.ReviewProposalAsync(admin, create.ProposalId, false, 1, "not yet", default);
        Assert.Equal(ProposalStatuses.Rejected, rejected.Value!.Status);
        Assert.Empty(await s.ListPoliciesAsync(default));
        Assert.Equal("PROPOSAL_NOT_PENDING", (await s.ReviewProposalAsync(admin, create.ProposalId, true, 2, null, default)).Code);

        var again = (await s.SubmitProposalAsync(staff, AdminModules.SystemPolicies,
            new SubmitProposalCommand("SYSTEM_POLICY", "report.retention_days", "CREATE", null, "{\"days\":30}"), default)).Value!;
        Assert.Equal("STALE_PROPOSAL_VERSION", (await s.ReviewProposalAsync(admin, again.ProposalId, true, 9, null, default)).Code);
        Assert.Equal(ProposalStatuses.Applied, (await s.ReviewProposalAsync(admin, again.ProposalId, true, 1, null, default)).Value!.Status);
        var policy = Assert.Single(await s.ListPoliciesAsync(default));
        Assert.Equal(1, policy.Version);

        // Two updates from the same base: the first applies, the second is STALE and changes nothing.
        var u1 = (await s.SubmitProposalAsync(staff, AdminModules.SystemPolicies,
            new SubmitProposalCommand("SYSTEM_POLICY", "report.retention_days", "UPDATE", 1, "{\"days\":60}"), default)).Value!;
        var u2 = (await s.SubmitProposalAsync(staff, AdminModules.SystemPolicies,
            new SubmitProposalCommand("SYSTEM_POLICY", "report.retention_days", "UPDATE", 1, "{\"days\":90}"), default)).Value!;
        Assert.Equal(ProposalStatuses.Applied, (await s.ReviewProposalAsync(admin, u1.ProposalId, true, 1, null, default)).Value!.Status);
        Assert.Equal(ProposalStatuses.Stale, (await s.ReviewProposalAsync(admin, u2.ProposalId, true, 1, null, default)).Value!.Status);
        Assert.Contains("60", Assert.Single(await s.ListPoliciesAsync(default)).ValueJson);

        // Staff cannot review (the store refuses self-review; the API refuses non-admins).
        var own = (await s.SubmitProposalAsync(admin, AdminModules.SystemPolicies,
            new SubmitProposalCommand("SYSTEM_POLICY", "x.own", "CREATE", null, "1"), default)).Value!;
        Assert.Equal("CANNOT_REVIEW_OWN_PROPOSAL", (await s.ReviewProposalAsync(admin, own.ProposalId, true, 1, null, default)).Code);
        Assert.Equal(ProposalStatuses.Withdrawn, (await s.WithdrawProposalAsync(admin, own.ProposalId, 1, default)).Value!.Status);
    }

    [Fact]
    public async Task A07_tasks_enforce_assignment_transitions_versions_and_purpose_bound_audited_review()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var (_, project) = await SeedAsync(db);
        var staff = await StaffAsync(db, admin, AdminModules.Surveys);
        var other = await StaffAsync(db, admin, AdminModules.Surveys);
        await using var c = Context(db);
        var s = Store(c);
        Assert.Equal("ASSIGNEE_NOT_IN_MODULE", (await s.CreateTaskAsync(admin, staff, "Review", null, AdminModules.Reports, project, default)).Code);
        var task = (await s.CreateTaskAsync(admin, staff, "Review survey", "check OCR", AdminModules.Surveys, project, default)).Value!;

        Assert.Equal("NOT_FOUND", (await s.ReviewTaskProjectAsync(other, task.TaskId, "unrelated staff attempt", default)).Code);
        Assert.Equal("PURPOSE_REQUIRED", (await s.ReviewTaskProjectAsync(staff, task.TaskId, "short", default)).Code);
        var view = await s.ReviewTaskProjectAsync(staff, task.TaskId, "verify extraction quality for assigned task", default);
        Assert.Equal(project, view.Value!.ProjectId);

        Assert.Equal("TASK_TRANSITION_NOT_ALLOWED", (await s.MoveTaskAsync(staff, task.TaskId, TaskStatuses.Open, 1, null, default)).Code);
        Assert.Equal("ESCALATION_REASON_REQUIRED", (await s.MoveTaskAsync(staff, task.TaskId, TaskStatuses.Escalated, 1, null, default)).Code);
        var moved = await s.MoveTaskAsync(staff, task.TaskId, TaskStatuses.InProgress, 1, null, default);
        Assert.Equal(2, moved.Value!.Version);
        Assert.Equal("STALE_TASK_VERSION", (await s.MoveTaskAsync(staff, task.TaskId, TaskStatuses.Done, 1, null, default)).Code);
        Assert.Equal(TaskStatuses.Done, (await s.MoveTaskAsync(staff, task.TaskId, TaskStatuses.Done, 2, "finished", default)).Value!.Status);
        Assert.Equal("TASK_NOT_ACTIVE", (await s.ReviewTaskProjectAsync(staff, task.TaskId, "after completion access attempt", default)).Code);

        var audit = await s.ListAuditAsync(PageRequest.Normalize(1, 100, "PROJECT_REVIEW_ACCESS", null, null), default);
        var access = Assert.Single(audit.Items);
        Assert.Equal(staff, access.ActorId);
        Assert.Equal("verify extraction quality for assigned task", access.Purpose);
    }

    [Fact]
    public async Task A08_audit_chain_verifies_and_detects_tampering()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        await StaffAsync(db, admin, AdminModules.Reports);
        await using var c = Context(db);
        var ok = await Store(c).VerifyAuditChainAsync(default);
        Assert.True(ok.Intact);
        Assert.Equal(2, ok.EventsChecked);
        await c.Database.ExecuteSqlRawAsync("UPDATE admin_audit_events SET details_json = '{{\"modules\":[\"ALL\"]}}' WHERE sequence = 2");
        var broken = await Store(c).VerifyAuditChainAsync(default);
        Assert.False(broken.Intact);
        Assert.Equal(2, broken.FirstBrokenSequence);
    }

    [Fact]
    public async Task A09_customer_listing_excludes_privileged_accounts_and_supports_search_and_paging()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        await StaffAsync(db, admin, AdminModules.Reports);
        var (customer, _) = await SeedAsync(db);
        await using var c = Context(db);
        var page = await Store(c).ListAccountsAsync(PageRequest.Normalize(1, 500, null, null, null), true, default);
        Assert.Equal(100, page.PageSize);
        Assert.Equal(customer, Assert.Single(page.Items).UserId);
        var all = await Store(c).ListAccountsAsync(PageRequest.Normalize(1, 10, null, null, "email"), false, default);
        Assert.Equal(3, all.Total);
        var search = await Store(c).ListAccountsAsync(PageRequest.Normalize(1, 10, customer.ToString("N")[..12], null, null), false, default);
        Assert.Equal(customer, Assert.Single(search.Items).UserId);
    }

    [Fact]
    public async Task A10_regulation_rule_candidate_review_and_publication_proposal_lifecycle()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var staff = await StaffAsync(db, admin, AdminModules.RegulatoryConstraints);

        var package = new ExtractionJobPackage(
            ExternalJobId: "ext-" + Guid.NewGuid().ToString("N")[..16],
            DocumentId: new string('a', 64),
            DocumentName: "synthetic_uda.pdf",
            Synthetic: true,
            PendingReviewCount: 1,
            QuarantinedCount: 0,
            ConflictCount: 0,
            DuplicateCount: 0,
            SummaryJson: """{"pendingReviewCount":1}""",
            Candidates:
            [
                new ExtractedRuleCandidate(
                    RuleId: "CAND-SYN-01",
                    Category: "REG-04",
                    RuleType: "MAX_PLOT_COVERAGE",
                    Description: "Maximum plot coverage synthetic test rule",
                    Constraint: new ExtractedConstraintSpec("<=", 65.0, "percent"),
                    OriginalMeasurement: new ExtractedMeasurement(65.0, "%"),
                    JurisdictionId: null,
                    JurisdictionStatus: "UNRESOLVED",
                    Zone: "Residential",
                    Authority: "Synthetic North Council",
                    BuildingType: "residential",
                    ConditionsJson: "[]",
                    ExceptionsJson: "[]",
                    ConflictIdsJson: "[]",
                    Source: new ExtractedRuleSource(
                        new string('a', 64), "synthetic_uda.pdf", new string('a', 64),
                        1, "1", "Clause 12", null, null, null, 10, 48, "Max coverage 65%."),
                    ExtractionMethod: "synthetic-parser",
                    Synthetic: true,
                    RequiresManualReview: true,
                    Warnings: []),
            ]);

        Guid candidateId;
        await using (var c = Context(db))
        {
            var adminStore = new MySqlAdministrationStore(c, Transactions(c), [new RegulatoryConstraintProposalApplier()], TimeProvider.System);
            var regStore = new RegulationRuleCandidateStore(c, Transactions(c), new StubExtractionClient(package), adminStore, TimeProvider.System);

            var started = await regStore.StartExtractionAsync(staff, package.DocumentId, 20, default);
            Assert.Equal(RegulationReviewStatus.Success, started.Status);
            var candidate = Assert.Single(started.Value.Candidates);
            Assert.Equal("PENDING_REVIEW", candidate.ReviewStatus);
            Assert.False(candidate.LegalStatusVerified);
            Assert.False(candidate.Active);
            candidateId = candidate.Id;

            // Cannot verify while jurisdiction is unresolved, nor submit proposal before EXPERT_VERIFIED.
            Assert.Equal("REGULATION_JURISDICTION_UNRESOLVED",
                (await regStore.VerifyCandidateAsync(staff, candidateId, 1, "REV-1", null, default)).Code);
            Assert.Equal("REGULATION_REVIEW_REQUIRED",
                (await regStore.SubmitPublicationProposalAsync(staff, candidateId, "syn-north-cov", "syn-v1", null, default)).Code);

            // Staff corrects jurisdiction & normalized value -> NEEDS_CORRECTION (RowVersion becomes 2).
            var corrected = await regStore.CorrectCandidateAsync(
                staff, candidateId,
                new CorrectRuleCandidateCommand("<=", 60.0, "percent", "Synthetic North Council", "Residential", null, null, "Adjusted from synthetic table", 1),
                default);
            Assert.Equal(RegulationReviewStatus.Success, corrected.Status);
            Assert.Equal("NEEDS_CORRECTION", corrected.Value!.ReviewStatus);
            Assert.Equal(2L, corrected.Value.RowVersion);
            Assert.Equal(2L, corrected.Value.Version);
            Assert.False(corrected.Value.LegalStatusVerified);
            Assert.False(corrected.Value.Active);

            // Expert verifies -> EXPERT_VERIFIED (still inactive until published via Admin proposal).
            var verified = await regStore.VerifyCandidateAsync(staff, candidateId, 2, "SYN-REV-2026-01", "Verified against synthetic doc", default);
            Assert.Equal(RegulationReviewStatus.Success, verified.Status);
            Assert.Equal("EXPERT_VERIFIED", verified.Value!.ReviewStatus);
            Assert.False(verified.Value.Active);

            // Submit publication proposal -> Admin approves -> creates published RegulatoryConstraintSetRecord.
            var proposal = await regStore.SubmitPublicationProposalAsync(staff, candidateId, "syn-north-cov", "syn-v1", "Publish synthetic coverage rule", default);
            Assert.Equal(RegulationReviewStatus.Success, proposal.Status);

            var approved = await adminStore.ReviewProposalAsync(admin, proposal.Value, true, 1, "Approved synthetic rule set", default);
            Assert.Equal(AdminStatus.Success, approved.Status);
            Assert.Equal(ProposalStatuses.Applied, approved.Value!.Status);
        }

        await using (var verify = Context(db))
        {
            var published = await verify.Set<RegulatoryConstraintSetRecord>().AsNoTracking()
                .SingleAsync(r => r.ConstraintKey == "syn-north-cov");
            Assert.Equal("Synthetic North Council", published.Jurisdiction);
            Assert.Equal("syn-v1", published.RuleSetVersion);
            Assert.Contains("\"maxPlotCoveragePercent\":60", published.DocumentJson);
        }
    }

    [Fact]
    public async Task A11_regulation_extraction_retry_list_and_retire_lifecycle()
    {
        await using var db = await SchemaAsync();
        var admin = await AdminAsync(db);
        var staff = await StaffAsync(db, admin, AdminModules.RegulatoryConstraints);

        var package = new ExtractionJobPackage(
            ExternalJobId: "ext-" + Guid.NewGuid().ToString("N")[..16],
            DocumentId: new string('b', 64),
            DocumentName: "synthetic_south.pdf",
            Synthetic: true,
            PendingReviewCount: 1,
            QuarantinedCount: 0,
            ConflictCount: 0,
            DuplicateCount: 0,
            SummaryJson: """{"pendingReviewCount":1}""",
            Candidates:
            [
                new ExtractedRuleCandidate(
                    RuleId: "CAND-SYN-02",
                    Category: "REG-06",
                    RuleType: "MAX_BUILDING_HEIGHT",
                    Description: "Max height synthetic rule",
                    Constraint: new ExtractedConstraintSpec("<=", 12.0, "m"),
                    OriginalMeasurement: new ExtractedMeasurement(12.0, "metres"),
                    JurisdictionId: "Synthetic South Council",
                    JurisdictionStatus: "DOCUMENT_SUPPORTED",
                    Zone: "Residential",
                    Authority: "Synthetic South Council",
                    BuildingType: "residential",
                    ConditionsJson: "[]",
                    ExceptionsJson: "[]",
                    ConflictIdsJson: "[]",
                    Source: new ExtractedRuleSource(new string('b', 64), "synthetic_south.pdf", new string('b', 64),
                        2, "2", "Clause 8", null, null, null, 0, 20, "Max height 12 metres."),
                    ExtractionMethod: "synthetic-parser",
                    Synthetic: true,
                    RequiresManualReview: true,
                    Warnings: []),
            ]);

        await using var c = Context(db);
        var adminStore = new MySqlAdministrationStore(c, Transactions(c), [new RegulatoryConstraintProposalApplier()], TimeProvider.System);
        var regStore = new RegulationRuleCandidateStore(c, Transactions(c), new StubExtractionClient(package), adminStore, TimeProvider.System);

        var started = await regStore.StartExtractionAsync(staff, package.DocumentId, 20, default);
        Assert.Equal(RegulationReviewStatus.Success, started.Status);
        var jobs = await regStore.ListExtractionJobsAsync(1, 20, default);
        var job = Assert.Single(jobs);
        var retried = await regStore.RetryExtractionJobAsync(staff, job.Id, 20, default);
        Assert.Equal(RegulationReviewStatus.Success, retried.Status);
        Assert.Equal(job.Id, retried.Value.Job.Id);

        var cand = Assert.Single(await regStore.ListJobCandidatesAsync(job.Id, default));
        await regStore.VerifyCandidateAsync(staff, cand.Id, cand.RowVersion, "SYN-REV-2", "ok", default);
        var prop = await regStore.SubmitPublicationProposalAsync(staff, cand.Id, "syn-south-ht", "v1", null, default);
        await adminStore.ReviewProposalAsync(admin, prop.Value, true, 1, null, default);

        var retireProp = await adminStore.SubmitProposalAsync(staff, AdminModules.RegulatoryConstraints,
            new SubmitProposalCommand("REGULATORY_CONSTRAINTS", "syn-south-ht", "DELETE", 1, null), default);
        Assert.Equal(AdminStatus.Success, retireProp.Status);
        var retiredReview = await adminStore.ReviewProposalAsync(admin, retireProp.Value!.ProposalId, true, 1, "Retired synthetic table", default);
        Assert.Equal(ProposalStatuses.Applied, retiredReview.Value!.Status);

        var set = await new MySqlRegulatoryConstraintReader(c).GetAsync("syn-south-ht", default);
        Assert.NotNull(set);
        Assert.Equal("RETIRED", set!.Status);
        Assert.Equal(2L, set.Version);
    }

    [Fact]
    public async Task A12_project_lifecycle_archive_restore_and_ownership_transfer_in_mysql()
    {
        await using var db = await SchemaAsync();
        var (owner, projectId) = await SeedAsync(db);
        var (newOwner, _) = await SeedAsync(db);

        await using (var c = Context(db))
        {
            var writer = new MySqlProjectLifecycleWriter(c, Transactions(c));
            var archived = await writer.TransitionAsync(projectId, owner, 1, "Archived", null, DateTimeOffset.UtcNow, default);
            Assert.Equal(BuildMind.Application.Features.Projects.Services.ProjectOperationStatus.Success, archived.Status);
            Assert.Equal("Archived", archived.Value!.Status);
            Assert.Equal(2L, archived.Value.Revision);
            Assert.Equal(2L, archived.Value.AuthorizationVersion);

            var stale = await writer.TransitionAsync(projectId, owner, 1, "Created", null, DateTimeOffset.UtcNow, default);
            Assert.Equal(BuildMind.Application.Features.Projects.Services.ProjectOperationStatus.RevisionConflict, stale.Status);

            var transferred = await writer.TransitionAsync(projectId, owner, 2, "Archived", newOwner, DateTimeOffset.UtcNow, default);
            Assert.Equal(BuildMind.Application.Features.Projects.Services.ProjectOperationStatus.Success, transferred.Status);
            Assert.Equal(newOwner, transferred.Value!.OwnerId);
            Assert.Equal(3L, transferred.Value.Revision);
            Assert.Equal(3L, transferred.Value.AuthorizationVersion);

            var oldOwnerDenied = await writer.TransitionAsync(projectId, owner, 3, "Created", null, DateTimeOffset.UtcNow, default);
            Assert.Equal(BuildMind.Application.Features.Projects.Services.ProjectOperationStatus.NotFound, oldOwnerDenied.Status);
        }
    }

    private sealed class StubExtractionClient(ExtractionJobPackage package) : IRegulationExtractionClient
    {
        public Task<ExtractionJobPackage> StartExtractionAsync(string documentId, int maxCandidates, CancellationToken token) =>
            Task.FromResult(package);

        public Task<ExtractionJobPackage?> GetExtractionJobAsync(string externalJobId, CancellationToken cancellationToken) =>
            Task.FromResult(externalJobId == package.ExternalJobId ? package : null);
    }
}
