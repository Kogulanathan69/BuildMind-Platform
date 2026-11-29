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
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5CanonicalWorkflowMySqlTests
{
    private static readonly DateTimeOffset Now=new(2026,11,25,12,0,0,TimeSpan.Zero);
    // Test-only policy injection. Does not certify a production policy or a private artifact.
    private sealed class TestPolicy: IM5CanonicalReportPolicy, IM5CanonicalArchitectPolicy
    {
        public Task<bool> AllowSourcesAsync(BuildMindDbContext c,ProjectAuthorizationSnapshot scope,Report report,CancellationToken ct)=>Task.FromResult(true);
        public Task<bool> HasVerifiedArtifactReservationAsync(BuildMindDbContext c,ProjectAuthorizationSnapshot scope,Report report,CancellationToken ct)=>Task.FromResult(false);
        public Task<bool> AllowCreateAsync(BuildMindDbContext c,ProjectAuthorizationSnapshot scope,ArchitectRequest request,CancellationToken ct)=>Task.FromResult(true);
        public Task<bool> AllowWithdrawalAsync(BuildMindDbContext c,ProjectAuthorizationSnapshot scope,ArchitectRequest request,CancellationToken ct)=>Task.FromResult(true);
    }
    [Fact] public async Task Canonical_report_create_read_duplicate_and_terminal_failure()
    {
        await using var f=await Fixture.CreateAsync();await f.CreateReportAsync();
        await using var c=f.Context();var repo=f.Report(c);
        Assert.Equal(ReportWriteStatus.ReportAlreadyExists,(await repo.TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        Assert.Equal(M5ReportCodec.Encode(f.Pending),M5ReportCodec.Encode((await repo.GetAsync(f.Project,f.Pending.Id,default))!));
        Assert.Null(await f.Report(c,actor:Guid.NewGuid()).GetAsync(f.Project,f.Pending.Id,default));
        var failed=f.Pending.Fail(1,"REPORT_RENDER_FAILED",Now);
        Assert.Equal(ReportWriteStatus.Transitioned,(await repo.TryTransitionAtomicallyAsync(1,failed,default)).Status);
        Assert.Equal(ReportWriteStatus.StateConflict,(await repo.TryTransitionAtomicallyAsync(1,failed,default)).Status);
        await using var fresh=f.Context();Assert.Equal(M5ReportCodec.Encode(failed),M5ReportCodec.Encode((await f.Report(fresh).GetAsync(f.Project,f.Pending.Id,default))!));
    }
    [Fact] public async Task Canonical_report_missing_policy_and_stale_source_reject()
    {
        await using var f=await Fixture.CreateAsync();await using var c=f.Context();
        Assert.Equal(ReportWriteStatus.SourceUnavailable,(await f.Report(c,enabled:false).TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        await c.Set<PlanRecord>().Where(x=>x.ProjectId==f.Project).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.HeadRevisionId,(Guid?)null));
        Assert.Equal(ReportWriteStatus.SourceConflict,(await f.Report(c).TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default)).Status);
        Assert.Equal(0,await f.CountAsync("report"));
    }
    [Fact] public async Task Canonical_report_no_verified_artifact_does_not_publish()
    {
        await using var f=await Fixture.CreateAsync();await f.CreateReportAsync();await using var c=f.Context();
        var ready=f.Pending.Complete(1,new ReportArtifact(Guid.NewGuid(),"application/pdf",100,"sha256:"+new string('a',64),Now),Now);
        Assert.Equal(ReportWriteStatus.StateConflict,(await f.Report(c).TryTransitionAtomicallyAsync(1,ready,default)).Status);
        Assert.Equal(ReportStatus.Pending,(await f.Report(c).GetAsync(f.Project,f.Pending.Id,default))!.Status);
    }
    [Fact] public async Task Canonical_consent_create_read_and_withdraw_atomically()
    {
        await using var f=await Fixture.CreateAsync();await f.CreateRequestAsync();await using var c=f.Context();var repo=f.Architect(c);
        Assert.Equal(2,await f.VersionAsync());Assert.Single(await repo.ListAsync(f.Project,default));
        Assert.Null(await f.Architect(c,actor:f.Request.RecipientId).GetAsync(f.Project,f.Request.Id,default));
        Assert.Equal(ArchitectRequestWriteStatus.AlreadyExists,(await repo.TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
        Assert.Equal(1,await c.Set<M5ShareConsentRecord>().CountAsync());
        var proposed=f.Request.ProposeWithdrawal(1,Now);
        Assert.Equal(ArchitectRequestWriteStatus.Withdrawn,(await repo.TryWithdrawAtomicallyAsync(1,proposed,default)).Status);
        Assert.Equal(3,await f.VersionAsync());await using var fresh=f.Context();
        Assert.Equal(ArchitectRequestStatus.Withdrawn,(await f.Architect(fresh).GetAsync(f.Project,f.Request.Id,default))!.Status);
        Assert.Equal(f.Owner,(await fresh.Set<M5ShareConsentRecord>().SingleAsync()).WithdrawnBy);
    }
    [Fact] public async Task Canonical_consent_missing_policy_no_writes()
    {
        await using var f=await Fixture.CreateAsync();await using var c=f.Context();
        Assert.Equal(ArchitectRequestWriteStatus.PolicyUnavailable,(await f.Architect(c,enabled:false).TryCreatePendingAtomicallyAsync(f.Request,default)).Status);
        Assert.Equal(0,await c.Set<M5ShareConsentRecord>().CountAsync());Assert.Equal(0,await f.CountAsync("architect"));Assert.Equal(1,await f.VersionAsync());
    }
    [Fact] public async Task Canonical_requirements_reader_checks_current_and_exact_under_transaction()
    {
        await using var f=await Fixture.CreateAsync();await using var c=f.Context();
        await using var tx=await c.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        var scope=new ProjectAuthorizationSnapshot(f.Project,f.Owner,new AuthorizationVersion(1));
        var reader=new M5CanonicalRequirementsReader(c,new TestUser(f.Owner));
        Assert.Equal(M5ApplicableRequirementsStatus.Current,(await reader.GetCurrentAsync(scope,default)).Status);
        Assert.Equal(M5ExactRequirementsStatus.Found,(await reader.GetExactAsync(scope,f.Pending.InputSnapshot.Requirements.Id,default)).Status);
        Assert.Equal(M5ExactRequirementsStatus.Denied,(await new M5CanonicalRequirementsReader(c,new TestUser(Guid.NewGuid())).GetExactAsync(scope,f.Pending.InputSnapshot.Requirements.Id,default)).Status);
        await tx.RollbackAsync();
    }
    private sealed class TestUser(Guid actor):ICurrentUser
    { public bool IsAuthenticated=>true; public Guid? UserId=>actor; public long? SessionVersion=>1; public IReadOnlySet<string> Roles {get;}=new HashSet<string>(); public Guid GetRequiredUserId()=>actor; }
    private sealed class FixedClock:TimeProvider { public DateTimeOffset Now {get;set;}=M5CanonicalWorkflowMySqlTests.Now; public override DateTimeOffset GetUtcNow()=>Now; }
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
        public M5CanonicalReportRepository Report(BuildMindDbContext c,Guid? actor=null,bool enabled=true)=>new(c,new TransactionRunner(new DbContextTransactionSource(c)),new TestUser(actor??Owner),Clock,enabled?new TestPolicy():null);
        public M5CanonicalArchitectRequestRepository Architect(BuildMindDbContext c,Guid? actor=null,bool enabled=true)=>new(c,new TransactionRunner(new DbContextTransactionSource(c)),new TestUser(actor??Owner),Clock,enabled?new TestPolicy():null);
        public async Task<long> VersionAsync(){await using var c=Context();return await c.Set<ProjectRecord>().Where(x=>x.Id==Project).Select(x=>x.AuthorizationVersion).SingleAsync();}
        public async Task<long> CountAsync(string feature){await using var c=Context();return feature=="report"?await c.Set<M5ReportRecord>().LongCountAsync():await c.Set<M5ArchitectRequestRecord>().LongCountAsync();}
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
            await using var c=Context();await c.Database.MigrateAsync();
            var email=$"{Owner:N}@example.invalid";c.Add(new UserRecord{Id=Owner,Email=email,NormalizedEmail=email.ToUpperInvariant(),PasswordHash="synthetic-hash",IsActive=true,CreatedAtUtc=Now});
            c.Add(new ProjectRecord{Id=Project,OwnerId=Owner,Name="synthetic",Status="Created",Revision=1,AuthorizationVersion=1,CreatedAtUtc=Now});await c.SaveChangesAsync();
            var req=new RequirementRevision(Guid.NewGuid(),Project,1,"requirements-v1","catalogue-test",new RequirementContent(1,[new RoomCount("bedroom",1)]),Now);
            c.Add(RequirementRevisionMapper.ToRecord(req));await c.SaveChangesAsync();c.Add(new RequirementHeadRecord{ProjectId=Project,CurrentRevisionId=req.Id,CurrentRevisionNumber=1});
            var plan=new PlanRecord{ProjectId=Project,PlanId=Guid.NewGuid()};c.Add(plan);await c.SaveChangesAsync();
            var json="{\"synthetic\":true}";var hash=PlanRevisionService.ComputeGeometryHash(json);var land=Guid.NewGuid();var validation=Guid.NewGuid();
            c.Add(new LandRevisionRecord{Id=land,ProjectId=Project,RevisionNumber=1,GeometrySchemaVersion="synthetic-v1",BoundaryGeometryJson=json,GeometryHash=hash,AreaM2=100,PerimeterM=40,CreatedAtUtc=Now});await c.SaveChangesAsync();
            var pr=new PlanRevisionRecord{ProjectId=Project,PlanId=plan.PlanId,RevisionId=Guid.NewGuid(),VersionNumber=1,GeometrySchemaVersion="synthetic-v1",GeometryJson=json,GeometryHash=hash,LandRevisionId=land,RequirementsRevisionId=req.Id,CreatedBy=Owner,CreatedAtUtc=Now,ValidationId=validation,ValidatorVersion="test-v1",ValidationGeometryHash=hash,GeometryValid=true,RequirementsMatch=true,RegulatoryEvidenceStatus="VERIFIED",HasBlockingIssues=false,ValidatedAtUtc=Now};
            c.Add(pr);await c.SaveChangesAsync();plan.HeadRevisionId=pr.RevisionId;await c.SaveChangesAsync();
            var ps=new ReportPlanSnapshot(Project,plan.PlanId,pr.RevisionId,1,pr.GeometrySchemaVersion,json,hash,land,req.Id,Owner,Now,new ReportValidationSnapshot(validation,"test-v1",hash,true,true,"VERIFIED",false,Now));
            var confirmation=new ReportConfirmationSnapshot(Guid.NewGuid(),Project,plan.PlanId,pr.RevisionId,hash,validation,Owner,Now,true);
            c.Add(new FinalPlanConfirmationRecord{ProjectId=Project,PlanId=plan.PlanId,ConfirmationId=confirmation.ConfirmationId,ExactRevisionId=pr.RevisionId,LandRevisionId=land,RequirementsRevisionId=req.Id,GeometryHash=hash,ValidationEvidenceId=validation,ConfirmedBy=Owner,WarningAcknowledged=true,ConfirmedAtUtc=Now});await c.SaveChangesAsync();
            Pending=BuildMind.Domain.Entities.Report.CreatePending(Guid.NewGuid(),Project,Owner,Now,new ReportSnapshot("synthetic-v1",Now,req,ps,confirmation,new ReportDisclaimer("test-v1","Synthetic test only")));
            Request=ArchitectRequest.CreatePending(new ShareConsent(Guid.NewGuid(),Guid.NewGuid(),Project,Owner,Guid.NewGuid(),null,[Guid.NewGuid()],"synthetic-policy",Now,true),Now);
        }
        public async ValueTask DisposeAsync(){try{await db.DisposeAsync();}finally{if(System.IO.Directory.Exists(directory))System.IO.Directory.Delete(directory,true);}}
    }
}
