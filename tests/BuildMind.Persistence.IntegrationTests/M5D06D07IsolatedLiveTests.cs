using System.Data.Common;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Reports.Abstractions;
using BuildMind.Application.Features.ArchitectRequests.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.M5Isolated;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5D06D07IsolatedLiveTests
{
    private static readonly DateTimeOffset Now=new(2026,11,25,12,0,0,TimeSpan.Zero);
    private static readonly byte[] Pdf="%PDF-1.4\nsynthetic integrity fixture\n%%EOF\n"u8.ToArray();
    [Fact] public async Task D06_01_create_duplicate_and_fresh_context_reconciliation()
    {
        await using var f=await Fixture.CreateAsync();
        await using(var c=f.Context())
        {
            var repo=f.Report(c); Assert.Equal(ReportWriteStatus.Created,(await repo.TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
            Assert.Equal(ReportWriteStatus.ReportAlreadyExists,(await repo.TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        }
        await using var read=f.Context(); Assert.True(await f.Report(read).ReconcileAsync(f.Pending,default));
        Assert.Equal(1,await f.CountAsync("report"));
    }
    [Fact] public async Task D06_02_no_source_authority_or_wrong_actor_no_write()
    {
        await using var f=await Fixture.CreateAsync(); await using var c=f.Context();
        Assert.Equal(ReportWriteStatus.SourceUnavailable,(await f.Report(c,enabled:false).TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        Assert.Equal(ReportWriteStatus.ReportNotFound,(await f.Report(c,actor:Guid.NewGuid()).TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        Assert.Equal(0,await f.CountAsync("report"));
    }
    [Fact] public async Task D06_03_stale_persisted_plan_head_blocks_create()
    {
        await using var f=await Fixture.CreateAsync(); await using var c=f.Context();
        await c.Set<PlanRecord>().Where(p=>p.ProjectId==f.Project).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.HeadRevisionId,(Guid?)null));
        Assert.Equal(ReportWriteStatus.SourceConflict,(await f.Report(c).TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        Assert.Equal(0,await f.CountAsync("report"));
    }
    [Fact] public async Task D06_04_durable_reservation_then_verified_recovery_after_context_restart()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync();
        await using(var c=f.Context())
        {
            var repo=f.Report(c); var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,Pdf,default));
            Assert.Null(await repo.ReserveAsync(f.Project,f.Pending.Id,Pdf,default));
            await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,Pdf,default);
        }
        await using var recovery=f.Context(); var result=await f.Report(recovery).RecoverAsync(f.Project,f.Pending.Id,default);
        Assert.Equal(ReportWriteStatus.Transitioned,result.Status); Assert.Equal(ReportStatus.Ready,result.SavedReport!.Status);
        await using var read=f.Context(); Assert.True(await f.Report(read).ReconcileAsync(result.SavedReport,default));
        Assert.Equal(Pdf,await f.Report(read).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Null(await f.Report(read,actor:Guid.NewGuid()).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Equal(1,await f.CountAsync("report"));
    }
    [Fact] public async Task D06_05_missing_and_corrupt_bytes_never_publish()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync(); await using var c=f.Context();
        var repo=f.Report(c); var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,Pdf,default));
        Assert.Equal(ReportWriteStatus.StateConflict,(await repo.RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,Pdf,default);
        await File.WriteAllBytesAsync(Path.Combine(f.Directory,$"{stage.ArtifactId:N}.pdf"),"%PDF-bad"u8.ToArray());
        Assert.Equal(ReportWriteStatus.StateConflict,(await repo.RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        Assert.Equal(ReportStatus.Pending,(await repo.GetAsync(f.Project,f.Pending.Id,default))!.Status);
    }
    [Fact] public async Task D06_06_concurrent_terminal_cas_has_one_winner()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync();
        var failure=f.Pending.Fail(1,"REPORT_RENDER_FAILED",Now.AddMinutes(1));
        async Task<ReportWriteStatus> Save(){await using var c=f.Context(); return (await f.Report(c).TryTransitionAtomicallyAsync(1,failure,default)).Status;}
        var outcomes=await Task.WhenAll(Save(),Save()); Assert.Single(outcomes,x=>x==ReportWriteStatus.Transitioned); Assert.Single(outcomes,x=>x==ReportWriteStatus.StateConflict);
        await using var read=f.Context(); Assert.True(await f.Report(read).ReconcileAsync(failure,default));
    }
    [Fact] public async Task D06_07_simulated_lost_commit_acknowledgement_reconciles_real_row()
    {
        await using var f=await Fixture.CreateAsync();
        await using(var c=f.Context(new LostAck()))
            await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(()=>f.Report(c).TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default));
        await using var read=f.Context(); Assert.True(await f.Report(read).ReconcileAsync(f.Pending,default)); Assert.Equal(1,await f.CountAsync("report"));
    }
    [Fact] public async Task D06_08_stale_authority_blocks_publication_and_reads()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync(); await using var c=f.Context();
        var stage=Assert.IsType<M5D06ReportRepository.Stage>(await f.Report(c).ReserveAsync(f.Project,f.Pending.Id,Pdf,default));
        await f.Report(c).WriteReservedAsync(f.Project,f.Pending.Id,stage,Pdf,default);
        await c.Set<ProjectRecord>().Where(p=>p.Id==f.Project).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.AuthorizationVersion,2L));
        Assert.Equal(ReportWriteStatus.ReportNotFound,(await f.Report(c).RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        Assert.Null(await f.Report(c).GetAsync(f.Project,f.Pending.Id,default));
        Assert.Equal(ReportStatus.Pending,(await f.Report(c,version:2).GetAsync(f.Project,f.Pending.Id,default))!.Status);
    }
    [Fact] public async Task D07_01_create_consent_atomic_and_restart_receipt()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync();
        await using var c=f.Context(); Assert.Equal(2,await f.VersionAsync());
        Assert.Null(await f.Architect(c).GetAsync(f.Project,f.Request.Id,default));
        Assert.True(await f.Architect(c,2).ReconcileAsync(f.Request,default));
        Assert.Single(await f.Architect(c,2).ListAsync(f.Project,default)); Assert.Equal(1,await f.CountAsync("architect"));
        Assert.Null(await f.Architect(c,2,actor:f.Request.RecipientId).GetAsync(f.Project,f.Request.Id,default));
        Assert.Equal(ArchitectRequestWriteStatus.AlreadyExists,(await f.Architect(c,2).TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
    }
    [Fact] public async Task D07_02_missing_policy_and_wrong_actor_fail_closed()
    {
        await using var f=await Fixture.CreateAsync(); await using var c=f.Context();
        Assert.Equal(ArchitectRequestWriteStatus.PolicyUnavailable,(await f.Architect(c,enabled:false).TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
        Assert.Equal(ArchitectRequestWriteStatus.NotFound,(await f.Architect(c,actor:Guid.NewGuid()).TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
        Assert.Equal(0,await f.CountAsync("architect")); Assert.Equal(1,await f.VersionAsync());
    }
    [Fact] public async Task D07_03_exact_selection_wrong_recipient_and_expiry()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); await using var c=f.Context();
        var r=f.Request; var repo=f.Architect(c,2);
        Assert.True(await repo.IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,r.Consent.DocumentIds[0],false,default));
        Assert.False(await repo.IsSelectionCurrentAsync(f.Project,r.Id,Guid.NewGuid(),r.Consent.DocumentIds[0],false,default));
        Assert.False(await repo.IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,Guid.NewGuid(),false,default));
        f.Clock.Now=Now.AddHours(2);
        Assert.False(await repo.IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,r.Consent.DocumentIds[0],false,default));
    }
    [Fact] public async Task D07_04_withdrawal_revokes_and_receipt_survives_new_context()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); var withdrawn=f.Request.ProposeWithdrawal(1,Now);
        await using(var c=f.Context()) Assert.Equal(ArchitectRequestWriteStatus.Withdrawn,(await f.Architect(c,2).TryWithdrawAtomicallyAsync(1,withdrawn,default)).Status);
        await using var read=f.Context(); var repo=f.Architect(read,3);
        Assert.Equal(3,await f.VersionAsync()); Assert.True(await repo.ReconcileAsync(withdrawn,default));
        Assert.False(await repo.IsSelectionCurrentAsync(f.Project,withdrawn.Id,withdrawn.RecipientId,withdrawn.Consent.DocumentIds[0],false,default));
        Assert.Equal(ArchitectRequestWriteStatus.StateConflict,(await repo.TryWithdrawAtomicallyAsync(1,withdrawn,default)).Status);
    }
    [Fact] public async Task D07_05_simulated_precommit_fault_rolls_back_consent_and_version()
    {
        await using var f=await Fixture.CreateAsync(); await using(var c=f.Context(new BeforeCommit()))
            await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(()=>f.Architect(c).TryCreatePendingAtomicallyAsync(f.Request,default));
        Assert.Equal(0,await f.CountAsync("architect")); Assert.Equal(1,await f.VersionAsync());
    }
    [Fact] public async Task D07_06_simulated_lost_acknowledgement_reconciles_real_consent()
    {
        await using var f=await Fixture.CreateAsync(); await using(var c=f.Context(new LostAck()))
            await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(()=>f.Architect(c).TryCreatePendingAtomicallyAsync(f.Request,default));
        await using var read=f.Context(); Assert.True(await f.Architect(read,2).ReconcileAsync(f.Request,default));
        Assert.Equal(2,await f.VersionAsync()); Assert.Equal(1,await f.CountAsync("architect"));
    }
    [Fact] public async Task D07_07_concurrent_withdrawals_and_selection_fail_closed()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); var proposed=f.Request.ProposeWithdrawal(1,Now);
        async Task<ArchitectRequestWriteStatus> Save(){await using var c=f.Context(); return (await f.Architect(c,2).TryWithdrawAtomicallyAsync(1,proposed,default)).Status;}
        var outcomes=await Task.WhenAll(Save(),Save()); Assert.Single(outcomes,x=>x==ArchitectRequestWriteStatus.Withdrawn); Assert.Single(outcomes,x=>x==ArchitectRequestWriteStatus.NotFound);
        await using var c=f.Context(); Assert.False(await f.Architect(c,3).IsSelectionCurrentAsync(f.Project,proposed.Id,proposed.RecipientId,proposed.Consent.DocumentIds[0],false,default));
        Assert.Equal(3,await f.VersionAsync());
    }
    [Fact] public async Task D07_08_stale_requirements_blocks_consent()
    {
        await using var f=await Fixture.CreateAsync(); await using var c=f.Context();
        await c.Set<RequirementHeadRecord>().Where(h=>h.ProjectId==f.Project).ExecuteDeleteAsync();
        Assert.Equal(ArchitectRequestWriteStatus.SourceConflict,(await f.Architect(c).TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
        Assert.Equal(1,await f.VersionAsync()); Assert.Equal(0,await f.CountAsync("architect"));
    }
    // STEP64: isolated synthetic authority; no recipient dispatch or production G12 decision.
    private static ArchitectRequest ChangedConsent(Fixture f,Guid recipient,string policy,Guid? report=null)
    {
        var c=f.Request.Consent;
        return ArchitectRequest.CreatePending(new ShareConsent(c.Id,c.RequestId,c.ProjectId,c.GrantedBy,recipient,
            report,c.DocumentIds,policy,c.GrantedAtUtc,true),f.Request.RequestedAtUtc);
    }
    private static async Task GrantExactAsync(Fixture f,BuildMindDbContext c,ArchitectRequest proposal)
    {
        var hash=M5Payload.Hash(M5D07ArchitectRepository.Encode(proposal));
        var id=M5WorkflowStore.Key(proposal.Id);
        Assert.Equal(1,await c.Database.ExecuteSqlInterpolatedAsync($"UPDATE m5_isolated_authority_fixture SET proposal_hash={hash} WHERE feature_key='architect' AND item_key={id}"));
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task D07_G12_01_changed_recipient_or_policy_invalidates_exact_grant(bool recipient)
    {
        await using var f=await Fixture.CreateAsync(); await using var c=f.Context();
        var proposal=ChangedConsent(f,recipient?Guid.NewGuid():f.Request.RecipientId,
            recipient?f.Request.Consent.PolicyVersion:"synthetic-other-policy");
        Assert.Equal(ArchitectRequestWriteStatus.PolicyUnavailable,(await f.Architect(c).TryCreatePendingAtomicallyAsync(proposal,default)).Status);
        Assert.Equal(0L,await f.CountAsync("architect")); Assert.Equal(1L,await f.VersionAsync());
    }
    [Fact] public async Task D07_G12_02_expiry_at_exact_boundary_denies_creation()
    {
        await using var f=await Fixture.CreateAsync(); f.Clock.Now=Now.AddHours(1); await using var c=f.Context();
        Assert.Equal(ArchitectRequestWriteStatus.NotEligible,(await f.Architect(c).TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
        Assert.Equal(0L,await f.CountAsync("architect")); Assert.Equal(1L,await f.VersionAsync());
    }
    [Fact] public async Task D07_G12_03_self_recipient_denied_even_with_exact_fixture_grant()
    {
        await using var f=await Fixture.CreateAsync(); await using var c=f.Context();
        var proposal=ChangedConsent(f,f.Owner,f.Request.Consent.PolicyVersion);
        await GrantExactAsync(f,c,proposal);
        Assert.Equal(ArchitectRequestWriteStatus.NotEligible,(await f.Architect(c).TryCreatePendingAtomicallyAsync(proposal,default)).Status);
        Assert.Equal(0L,await f.CountAsync("architect")); Assert.Equal(1L,await f.VersionAsync());
    }
    [Fact] public async Task D07_G12_04_ready_report_never_implies_recipient_share_authority()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync(); await using var c=f.Context();
        var repo=f.Report(c); var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,Pdf,default));
        await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,Pdf,default);
        Assert.Equal(ReportWriteStatus.Transitioned,(await repo.RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        Assert.Equal(ReportStatus.Ready,(await repo.GetAsync(f.Project,f.Pending.Id,default))!.Status);
        var proposal=ChangedConsent(f,f.Request.RecipientId,f.Request.Consent.PolicyVersion,f.Pending.Id);
        await GrantExactAsync(f,c,proposal);
        Assert.Equal(ArchitectRequestWriteStatus.PolicyUnavailable,(await f.Architect(c).TryCreatePendingAtomicallyAsync(proposal,default)).Status);
        Assert.Equal(0L,await f.CountAsync("architect")); Assert.Equal(1L,await f.VersionAsync());
        Assert.Null(await f.Report(c,actor:proposal.RecipientId).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
    }
    [Fact] public async Task D07_G12_05_requirement_change_after_consent_invalidates_selection()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); await using var c=f.Context();
        var r=f.Request; var repo=f.Architect(c,2);
        Assert.True(await repo.IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,r.Consent.DocumentIds[0],false,default));
        await c.Set<RequirementHeadRecord>().Where(h=>h.ProjectId==f.Project).ExecuteDeleteAsync();
        Assert.False(await repo.IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,r.Consent.DocumentIds[0],false,default));
        Assert.Equal(ArchitectRequestStatus.Pending,(await repo.GetAsync(f.Project,r.Id,default))!.Status);
        Assert.Equal(2L,await f.VersionAsync());
    }
    [Fact] public async Task D07_G12_06_future_withdrawal_rejected_without_state_change()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); await using var c=f.Context();
        var proposal=f.Request.ProposeWithdrawal(1,Now.AddSeconds(1)); var repo=f.Architect(c,2);
        Assert.Equal(ArchitectRequestWriteStatus.StateConflict,(await repo.TryWithdrawAtomicallyAsync(1,proposal,default)).Status);
        Assert.True(await repo.ReconcileAsync(f.Request,default)); Assert.Equal(2L,await f.VersionAsync());
    }
    [Fact] public async Task D07_G12_07_new_authorization_version_denies_old_scope_and_selection()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); await using var c=f.Context();
        var r=f.Request; var old=f.Architect(c,2);
        await c.Set<ProjectRecord>().Where(p=>p.Id==f.Project).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.AuthorizationVersion,3L));
        Assert.Null(await old.GetAsync(f.Project,r.Id,default)); Assert.Empty(await old.ListAsync(f.Project,default));
        Assert.False(await old.IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,r.Consent.DocumentIds[0],false,default));
        Assert.False(await f.Architect(c,3).IsSelectionCurrentAsync(f.Project,r.Id,r.RecipientId,r.Consent.DocumentIds[0],false,default));
        Assert.True(await f.Architect(c,3).ReconcileAsync(r,default));
    }
    [Fact] public async Task D07_G12_08_corrupt_durable_receipt_never_returns_consent()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateRequestAsync(); await using var c=f.Context();
        var id=M5WorkflowStore.Key(f.Request.Id); var bad=new string('0',64);
        Assert.Equal(1,await c.Database.ExecuteSqlInterpolatedAsync($"UPDATE m5_isolated_workflow SET create_hash={bad} WHERE feature_key='architect' AND item_key={id}"));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Architect(c,2).GetAsync(f.Project,f.Request.Id,default));
        Assert.Equal(2L,await f.VersionAsync()); Assert.Equal(1L,await f.CountAsync("architect"));
    }
    private sealed class TestUser(Guid actor):ICurrentUser
    { public bool IsAuthenticated=>true; public Guid? UserId=>actor; public IReadOnlySet<string> Roles {get;}=new HashSet<string>(); public Guid GetRequiredUserId()=>actor; }
    private sealed class FixedClock:TimeProvider { public DateTimeOffset Now {get;set;}=M5D06D07IsolatedLiveTests.Now; public override DateTimeOffset GetUtcNow()=>Now; }
    private sealed class LostAck:DbTransactionInterceptor
    { public override Task TransactionCommittedAsync(DbTransaction transaction,TransactionEndEventData eventData,CancellationToken cancellationToken=default)=>throw new IOException("Synthetic lost commit acknowledgement."); }
    private sealed class BeforeCommit:DbTransactionInterceptor
    { public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,TransactionEventData eventData,InterceptionResult result,CancellationToken cancellationToken=default)=>throw new IOException("Synthetic precommit fault."); }
    private sealed class Fixture(DisposableMySqlDatabase db,string directory):IAsyncDisposable
    {
        public string Directory=>directory; public Guid Project {get;}=Guid.NewGuid(); public Guid Owner {get;}=Guid.NewGuid();
        public Report Pending {get;private set;}=null!; public ArchitectRequest Request {get;private set;}=null!;
        public FixedClock Clock {get;}=new(); public ReportSourceExpectation Expectation=>new(Pending.InputSnapshot);
        public BuildMindDbContext Context(IInterceptor? interceptor=null)
        { var b=new DbContextOptionsBuilder<BuildMindDbContext>(); MySqlContextOptions.Apply(b,new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(db.ConnectionString) { Pooling = false }.ConnectionString,30); if(interceptor is not null)b.AddInterceptors(interceptor);return new(b.Options); }
        private M5WorkflowStore Store(BuildMindDbContext c,long version,Guid? actor,bool enabled)=>new(c,new TransactionRunner(new DbContextTransactionSource(c)),new TestUser(actor??Owner),new ProjectAuthorizationSnapshot(Project,Owner,new AuthorizationVersion(version)),enabled);
        public M5D06ReportRepository Report(BuildMindDbContext c,long version=1,Guid? actor=null,bool enabled=true)=>new(Store(c,version,actor,enabled),directory,Clock);
        public M5D07ArchitectRepository Architect(BuildMindDbContext c,long version=1,Guid? actor=null,bool enabled=true)=>new(Store(c,version,actor,enabled),Clock);
        public async Task<long> VersionAsync(){await using var c=Context();return await c.Set<ProjectRecord>().Where(x=>x.Id==Project).Select(x=>x.AuthorizationVersion).SingleAsync();}
        public async Task<long> CountAsync(string feature){await using var c=Context();var rows=await c.Database.SqlQuery<long>($"SELECT COUNT(*) AS Value FROM m5_isolated_workflow WHERE feature_key={feature}").ToListAsync();return rows.Single();}
        public async Task CreateReportAsync(){await using var c=Context();Assert.Equal(ReportWriteStatus.Created,(await Report(c).TryCreatePendingAtomicallyAsync(Pending,Expectation,default)).Status);}
        public async Task CreateRequestAsync(){await using var c=Context();Assert.Equal(ArchitectRequestWriteStatus.Created,(await Architect(c).TryCreatePendingAtomicallyAsync(Request,default)).Status);}
        public static async Task<Fixture> CreateAsync()
        {
            var root=Environment.GetEnvironmentVariable("M5_D06D07_PRIVATE_TEST_ROOT");
            var db=await DisposableMySqlDatabase.CreateAsync();
            string? dir=null;
            try
            {
                // Synthetic test data only. CI can use a unique OS temporary directory.
                // Explicit local test-root configuration remains supported.
                dir=string.IsNullOrWhiteSpace(root)
                    ? System.IO.Directory.CreateTempSubdirectory("buildmind-m5-").FullName
                    : System.IO.Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
                var f=new Fixture(db,dir);
                await f.SeedAsync();
                return f;
            }
            catch
            {
                try{await db.DisposeAsync();}
                finally{if(dir is not null && System.IO.Directory.Exists(dir))System.IO.Directory.Delete(dir,true);}
                throw;
            }
        }
        private async Task SeedAsync()
        {
            await using var c=Context();await c.Database.MigrateAsync();foreach(var sql in M5D06D07Schema.Statements)await c.Database.ExecuteSqlRawAsync(sql);
            var email=$"{Owner:N}@example.invalid";c.Add(new UserRecord{Id=Owner,Email=email,NormalizedEmail=email.ToUpperInvariant(),PasswordHash="synthetic-hash",IsActive=true,CreatedAtUtc=Now});
            c.Add(new ProjectRecord{Id=Project,OwnerId=Owner,Name="synthetic",Status="Created",Revision=1,AuthorizationVersion=1,CreatedAtUtc=Now});await c.SaveChangesAsync();
            var req=new RequirementRevision(Guid.NewGuid(),Project,1,"requirements-v1","catalogue-test",new RequirementContent(1,[new RoomCount("bedroom",1)]),Now);
            c.Add(RequirementRevisionMapper.ToRecord(req));await c.SaveChangesAsync();c.Add(new RequirementHeadRecord{ProjectId=Project,CurrentRevisionId=req.Id,CurrentRevisionNumber=1});
            var plan=new PlanRecord{ProjectId=Project,PlanId=Guid.NewGuid()};c.Add(plan);await c.SaveChangesAsync();
            var json="{\"synthetic\":true}";var hash=PlanRevisionService.ComputeGeometryHash(json);var land=Guid.NewGuid();var validation=Guid.NewGuid();
            var pr=new PlanRevisionRecord{ProjectId=Project,PlanId=plan.PlanId,RevisionId=Guid.NewGuid(),VersionNumber=1,GeometrySchemaVersion="synthetic-v1",GeometryJson=json,GeometryHash=hash,LandRevisionId=land,RequirementsRevisionId=req.Id,CreatedBy=Owner,CreatedAtUtc=Now,ValidationId=validation,ValidatorVersion="test-v1",ValidationGeometryHash=hash,GeometryValid=true,RequirementsMatch=true,RegulatoryEvidenceStatus="VERIFIED",HasBlockingIssues=false,ValidatedAtUtc=Now};
            c.Add(pr);await c.SaveChangesAsync();plan.HeadRevisionId=pr.RevisionId;await c.SaveChangesAsync();
            var ps=new ReportPlanSnapshot(Project,plan.PlanId,pr.RevisionId,1,pr.GeometrySchemaVersion,json,hash,land,req.Id,Owner,Now,new ReportValidationSnapshot(validation,"test-v1",hash,true,true,"VERIFIED",false,Now));
            var confirmation=new ReportConfirmationSnapshot(Guid.NewGuid(),Project,plan.PlanId,pr.RevisionId,hash,validation,Owner,Now,true);
            Pending=BuildMind.Domain.Entities.Report.CreatePending(Guid.NewGuid(),Project,Owner,Now,new ReportSnapshot("synthetic-v1",Now,req,ps,confirmation,new ReportDisclaimer("test-v1","Synthetic test only")));
            Request=ArchitectRequest.CreatePending(new ShareConsent(Guid.NewGuid(),Guid.NewGuid(),Project,Owner,Guid.NewGuid(),null,[Guid.NewGuid()],"synthetic-policy",Now,true),Now);
            await Grant("report",Pending.Id,M5Payload.Hash(M5ReportCodec.Encode(Pending)));await Grant("architect",Request.Id,M5Payload.Hash(M5D07ArchitectRepository.Encode(Request)));
            async Task Grant(string feature,Guid item,string fingerprint)
            { await c.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO m5_isolated_authority_fixture (feature_key,item_key,project_key,actor_key,auth_version,proposal_hash,source_key,expiry_ticks)
                VALUES ({feature},{M5WorkflowStore.Key(item)},{M5WorkflowStore.Key(Project)},{M5WorkflowStore.Key(Owner)},1,{fingerprint},{M5WorkflowStore.Key(req.Id)},{Now.AddHours(1).UtcTicks})
                """); }
        }
        public async ValueTask DisposeAsync(){try{await db.DisposeAsync();}finally{if(System.IO.Directory.Exists(directory))System.IO.Directory.Delete(directory,true);}}
    }
}
