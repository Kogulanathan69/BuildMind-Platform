using System.Data.Common;
using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.Reports.Contracts;
using BuildMind.Application.Features.Reports.Services;
using BuildMind.Infrastructure.Reports;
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

public sealed class M5D06D07IsolatedLiveTestsRealPdf
{
    private static readonly DateTimeOffset Now=new(2026,11,25,12,0,0,TimeSpan.Zero);
    private static readonly byte[] Pdf="%PDF-1.4\nsynthetic integrity fixture\n%%EOF\n"u8.ToArray();
    // STEP63: synthetic M3 authority fixture, actual renderer, actual isolated MySQL and private files.
    private static async Task<byte[]> RealPdfAsync(Fixture f)
    {
        var data=ReportDataBuilder.Build(f.Pending.InputSnapshot);
        Assert.Equal(12d,data.SumRoomAreaSquareMetres);
        var bytes=await new PreliminaryPdfRenderer().RenderAsync(data,default);
        Assert.InRange(bytes.Length,1001,10*1024*1024);
        Assert.StartsWith("%PDF-",System.Text.Encoding.ASCII.GetString(bytes,0,5));
        return bytes;
    }
    [Fact] public async Task D06_PDF_01_actual_render_reservation_recovery_and_owner_download()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync();
        var bytes=await RealPdfAsync(f);
        await using(var c=f.Context())
        {
            var repo=f.Report(c); var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,bytes,default));
            Assert.Null(await repo.ReserveAsync(f.Project,f.Pending.Id,bytes,default));
            Assert.Null(await repo.ReadVerifiedAsync(f.Project,f.Pending.Id,default));
            await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,bytes,default);
        }
        await using var recovery=f.Context(); var ready=await f.Report(recovery).RecoverAsync(f.Project,f.Pending.Id,default);
        Assert.Equal(ReportWriteStatus.Transitioned,ready.Status); Assert.Equal(ReportStatus.Ready,ready.SavedReport!.Status);
        await using var read=f.Context(); var repo2=f.Report(read);
        Assert.True(await repo2.ReconcileAsync(ready.SavedReport,default));
        var downloaded=Assert.IsType<byte[]>(await repo2.ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Equal(bytes,downloaded);
        Assert.Equal(ReportArtifactIntegrity.Hash(bytes),ready.SavedReport.Artifact!.ContentHash);
        Assert.Null(await f.Report(read,actor:Guid.NewGuid()).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Equal(1L,await f.CountAsync("report"));
        var evidence=Environment.GetEnvironmentVariable("M5_STEP63_PDF_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(evidence))
            await File.WriteAllBytesAsync(Path.Combine(evidence,"Synthetic-Report.pdf"),downloaded);
    }
    [Fact] public async Task D06_PDF_02_same_length_tampering_denies_ready_download()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync(); var bytes=await RealPdfAsync(f);
        await using var c=f.Context(); var repo=f.Report(c);
        var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,bytes,default));
        await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,bytes,default);
        Assert.Equal(ReportWriteStatus.Transitioned,(await repo.RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        var tampered=bytes.ToArray();tampered[tampered.Length/2]^=1;
        await File.WriteAllBytesAsync(Path.Combine(f.Directory,$"{stage.ArtifactId:N}.pdf"),tampered);
        await using var read=f.Context(); Assert.Null(await f.Report(read).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Equal(ReportStatus.Ready,(await f.Report(read).GetAsync(f.Project,f.Pending.Id,default))!.Status);
    }
    [Fact] public async Task D06_PDF_03_stale_plan_after_file_write_blocks_publication()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync(); var bytes=await RealPdfAsync(f);
        await using var c=f.Context(); var repo=f.Report(c);
        var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,bytes,default));
        await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,bytes,default);
        await c.Set<PlanRecord>().Where(p=>p.ProjectId==f.Project).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.HeadRevisionId,(Guid?)null));
        await using var read=f.Context(); var fresh=f.Report(read);
        Assert.Equal(ReportWriteStatus.SourceConflict,(await fresh.RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        Assert.Equal(ReportStatus.Pending,(await fresh.GetAsync(f.Project,f.Pending.Id,default))!.Status);
        Assert.Null(await fresh.ReadVerifiedAsync(f.Project,f.Pending.Id,default));
    }
    [Fact] public async Task D06_PDF_04_render_limit_failure_records_failed_without_artifact()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new PreliminaryPdfRenderer(maximumOutputBytes:1000).RenderAsync(ReportDataBuilder.Build(f.Pending.InputSnapshot),default));
        await using var c=f.Context(); var repo=f.Report(c);
        var failed=f.Pending.Fail(1,"REPORT_RENDER_FAILED",Now.AddMinutes(1));
        Assert.Equal(ReportWriteStatus.Transitioned,(await repo.TryTransitionAtomicallyAsync(1,failed,default)).Status);
        await using var read=f.Context(); Assert.True(await f.Report(read).ReconcileAsync(failed,default));
        Assert.Null(await f.Report(read).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Empty(System.IO.Directory.EnumerateFileSystemEntries(f.Directory));
    }
    [Fact] public async Task D06_PDF_05_mismatched_M3_confirmation_rejected_before_report_write()
    {
        await using var f=await Fixture.CreateAsync();
        var bad=f.M3Confirmation with { ConfirmedRevisionId=Guid.NewGuid() };
        Assert.Throws<ArgumentException>(()=>ReportInputSnapshot.FromResolvedSources("synthetic-v1",Now,f.Pending.InputSnapshot.Requirements,f.M3Plan,bad,f.Pending.InputSnapshot.Disclaimer));
        Assert.Equal(0L,await f.CountAsync("report"));
        Assert.Empty(System.IO.Directory.EnumerateFileSystemEntries(f.Directory));
    }
    [Fact] public async Task D06_PDF_06_revocation_after_verified_file_write_denies_old_authority()
    {
        await using var f=await Fixture.CreateAsync(); await f.CreateReportAsync(); var bytes=await RealPdfAsync(f);
        await using var c=f.Context(); var repo=f.Report(c);
        var stage=Assert.IsType<M5D06ReportRepository.Stage>(await repo.ReserveAsync(f.Project,f.Pending.Id,bytes,default));
        await repo.WriteReservedAsync(f.Project,f.Pending.Id,stage,bytes,default);
        await c.Set<ProjectRecord>().Where(p=>p.Id==f.Project).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.AuthorizationVersion,2L));
        await using var read=f.Context();
        Assert.Equal(ReportWriteStatus.ReportNotFound,(await f.Report(read).RecoverAsync(f.Project,f.Pending.Id,default)).Status);
        Assert.Null(await f.Report(read).ReadVerifiedAsync(f.Project,f.Pending.Id,default));
        Assert.Equal(ReportStatus.Pending,(await f.Report(read,version:2).GetAsync(f.Project,f.Pending.Id,default))!.Status);
    }
    private sealed class TestUser(Guid actor):ICurrentUser
    { public bool IsAuthenticated=>true; public Guid? UserId=>actor; public IReadOnlySet<string> Roles {get;}=new HashSet<string>(); public Guid GetRequiredUserId()=>actor; }
    private sealed class FixedClock:TimeProvider { public DateTimeOffset Now {get;set;}=M5D06D07IsolatedLiveTestsRealPdf.Now; public override DateTimeOffset GetUtcNow()=>Now; }
    private sealed class LostAck:DbTransactionInterceptor
    { public override Task TransactionCommittedAsync(DbTransaction transaction,TransactionEndEventData eventData,CancellationToken cancellationToken=default)=>throw new IOException("Synthetic lost commit acknowledgement."); }
    private sealed class BeforeCommit:DbTransactionInterceptor
    { public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,TransactionEventData eventData,InterceptionResult result,CancellationToken cancellationToken=default)=>throw new IOException("Synthetic precommit fault."); }
    private sealed class Fixture(DisposableMySqlDatabase db,string directory):IAsyncDisposable
    {
        public string Directory=>directory; public Guid Project {get;}=Guid.NewGuid(); public Guid Owner {get;}=Guid.NewGuid();
        public Report Pending {get;private set;}=null!; public ArchitectRequest Request {get;private set;}=null!;
        public PlanRevisionSnapshot M3Plan {get;private set;}=null!;
        public PlanConfirmationSnapshot M3Confirmation {get;private set;}=null!;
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
            var land=Guid.NewGuid(); var validation=Guid.NewGuid();
            CoordinatePointDto[] corners=[new(){X=0,Y=0},new(){X=4,Y=0},new(){X=4,Y=3},new(){X=0,Y=3}];
            var walls=Enumerable.Range(0,4).Select(i=>new WallDto{Id=Guid.NewGuid(),Start=corners[i],End=corners[(i+1)%4],Thickness=0.2}).ToArray();
            var room=new RoomDto{Id=Guid.NewGuid(),Name="SYNTHETIC bedroom",Type="bedroom",Polygon=corners.Append(corners[0]).ToArray(),WallIds=walls.Select(w=>w.Id).ToArray()};
            var geometry=new PlanGeometryDto{SchemaVersion=GeometrySchemaInfo.DraftVersion,ProjectId=Project,PlanId=plan.PlanId,LandRevisionId=land,RequirementsRevisionId=req.Id,
                CoordinateSystem=new(){Type="localCartesian",Unit="m",Origin=new(){X=0,Y=0},XDirection="right",YDirection="up"},
                Floors=[new FloorDto{Id=Guid.NewGuid(),Level=0,Rooms=[room],Walls=walls,Openings=[new OpeningDto{Id=Guid.NewGuid(),Type="door",WallId=walls[0].Id,Offset=1,Width=0.9}]}]};
            var json=JsonSerializer.Serialize(geometry); var hash=PlanRevisionService.ComputeGeometryHash(json);
            var pr=new PlanRevisionRecord{ProjectId=Project,PlanId=plan.PlanId,RevisionId=Guid.NewGuid(),VersionNumber=1,GeometrySchemaVersion=GeometrySchemaInfo.DraftVersion,GeometryJson=json,GeometryHash=hash,LandRevisionId=land,RequirementsRevisionId=req.Id,CreatedBy=Owner,CreatedAtUtc=Now,ValidationId=validation,ValidatorVersion="test-v1",ValidationGeometryHash=hash,GeometryValid=true,RequirementsMatch=true,RegulatoryEvidenceStatus="VERIFIED",HasBlockingIssues=false,ValidatedAtUtc=Now};
            c.Add(pr);await c.SaveChangesAsync();plan.HeadRevisionId=pr.RevisionId;await c.SaveChangesAsync();
            M3Plan=new PlanRevisionSnapshot(pr.RevisionId,plan.PlanId,Project,null,1,pr.GeometrySchemaVersion,json,hash,land,req.Id,
                new PlanValidationReferenceDto{ValidationId=validation,ValidatorVersion="test-v1",GeometryHash=hash,GeometryValid=true,RequirementsMatch=true,RegulatoryEvidenceStatus="VERIFIED",HasBlockingIssues=false,ValidatedAtUtc=Now},null,Owner,Now,null);
            M3Confirmation=new PlanConfirmationSnapshot(Guid.NewGuid(),Project,plan.PlanId,pr.RevisionId,hash,validation,Owner,Now,true);
            var snapshot=ReportInputSnapshot.FromResolvedSources("synthetic-v1",Now,req,M3Plan,M3Confirmation,new ReportDisclaimer("test-v1","Synthetic test only")).Snapshot;
            Pending=BuildMind.Domain.Entities.Report.CreatePending(Guid.NewGuid(),Project,Owner,Now,snapshot);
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
