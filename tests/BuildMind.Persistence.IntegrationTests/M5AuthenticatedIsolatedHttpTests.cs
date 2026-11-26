using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using BuildMind.API.Endpoints.Requirements;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Infrastructure.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Application.Features.Requirements.Services;
using BuildMind.Application.Features.Reports.Abstractions;
using BuildMind.Application.Features.ArchitectRequests.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.M5Isolated;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace BuildMind.Persistence.IntegrationTests;

// Test-only host. No production registration, external delivery or final policy assertions.
public sealed class M5AuthenticatedIsolatedHttpTests
{
    private static readonly DateTimeOffset Now=new(2026,11,25,12,0,0,TimeSpan.Zero);
    private static readonly byte[] Pdf="%PDF-1.4\nsynthetic integrity fixture\n%%EOF\n"u8.ToArray();
    private sealed class TestUser(Guid actor):ICurrentUser
    { public bool IsAuthenticated=>true; public Guid? UserId=>actor; public IReadOnlySet<string> Roles {get;}=new HashSet<string>(); public Guid GetRequiredUserId()=>actor; }
    private sealed class FixedClock:TimeProvider { public override DateTimeOffset GetUtcNow()=>Now; }
    private static TransactionRunner Runner(BuildMindDbContext c)=>new(new DbContextTransactionSource(c));
    private static Task<ProjectAuthorizationResult> Auth(BuildMindDbContext c,ICurrentUser user,Guid project,CancellationToken ct)=>new ProjectAuthorizationReader(c).AuthorizeOwnerAsync(project,user.GetRequiredUserId(),ct);
    private static RequirementCatalogue Catalogue()=>new("catalogue-test","requirements-v1",new(1,3),[new RoomCountPolicy("bedroom",new(1,4),true)],[],[],["manual"],false);
    private sealed class FixtureCatalogue(bool available):IRequirementCatalogueProvider
    {
        public Task<RequirementCatalogue?> GetForProjectAsync(Guid projectId,CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult<RequirementCatalogue?>(available?Catalogue():null); }
    }
    private sealed class MissingReadiness:IRequirementReadinessContextProvider
    { public Task<RequirementReadinessContext?> GetAsync(Guid projectId,Guid authenticatedUserId,CancellationToken cancellationToken)=>Task.FromResult<RequirementReadinessContext?>(null); }
    private sealed class Host(WebApplication app,SymmetricSecurityKey key):IAsyncDisposable
    {
        public HttpClient Client(Guid? actor=null,bool invalid=false,long tokenVersion=1,bool omitVersion=false)
        {
            var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(30)};
            if(actor is {} id)
            {
                string access;
                if(!invalid && !omitVersion)
                {
                    var user=User.Restore(id,"token@example.invalid","TOKEN@EXAMPLE.INVALID","synthetic",null,null,true,DateTimeOffset.UtcNow,tokenVersion);
                    access=new JwtAccessTokenIssuer(Options(key),TimeProvider.System).Issue(user).AccessToken;
                }
                else
                {
                    var claims=new List<Claim>{new("sub",id.ToString())};
                    if(!omitVersion)claims.Add(new Claim(JwtAccessTokenIssuer.TokenVersionClaim,tokenVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    var token=new JwtSecurityToken("m5-isolated","m5-tests",claims,DateTime.UtcNow.AddMinutes(-1),DateTime.UtcNow.AddMinutes(5),new SigningCredentials(invalid?new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)):key,SecurityAlgorithms.HmacSha256));
                    access=new JwtSecurityTokenHandler().WriteToken(token);
                }
                client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",access);
            }
            return client;
        }
        public async ValueTask DisposeAsync(){await app.StopAsync();await app.DisposeAsync();}
    }
    private static JwtOptions Options(SymmetricSecurityKey key)=>new(){Issuer="m5-isolated",Audience="m5-tests",SigningKey=Convert.ToBase64String(key.Key)};
    private static async Task<Host> Start(Fixture f,bool catalogueAvailable=true,IRequirementCatalogueProvider? catalogueOverride=null)
    {
        var b=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Testing",Args=[]});
        b.WebHost.ConfigureKestrel(k=>{k.Listen(IPAddress.Loopback,0);k.Limits.MaxRequestBodySize=1024*1024;k.AddServerHeader=false;});
        b.Logging.ClearProviders(); // test host only; no JWT / DB secret logging
        var key=new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        b.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>{
            o.MapInboundClaims=false;o.IncludeErrorDetails=false;o.SaveToken=false;
            o.TokenValidationParameters=JwtValidationParametersFactory.Create(Options(key));
            o.Events=new JwtBearerEvents{OnTokenValidated=ctx=>{if(!JwtSubjectValidator.IsValid(ctx.Principal))ctx.Fail("Invalid authentication identity.");return Task.CompletedTask;}};
        });
        b.Services.AddScoped<IDbTransactionSource,DbContextTransactionSource>();
        b.Services.AddScoped<TransactionRunner>();
        b.Services.AddScoped<IUserSecurityStateReader,UserSessionStore>();
        b.Services.AddAuthorization(); b.Services.AddHttpContextAccessor();b.Services.AddScoped<ICurrentUser,HttpContextCurrentUser>();
        b.Services.AddScoped<BuildMindDbContext>(_=>f.Context());b.Services.AddScoped<IProjectRepository,ProjectRepository>();
        b.Services.AddDashboardFeature();
        b.Services.AddScoped<IRequirementCatalogueProvider>(_=>catalogueOverride??new FixtureCatalogue(catalogueAvailable));
        b.Services.AddSingleton<TimeProvider>(f.Clock);
        b.Services.AddScoped<M5AtomicRequirementsServiceCandidate>();
        b.Services.AddScoped<IRequirementsApplicationService>(s=>s.GetRequiredService<M5AtomicRequirementsServiceCandidate>());
        b.Services.AddScoped<IRequirementsSectionApplicationService>(s=>s.GetRequiredService<M5AtomicRequirementsServiceCandidate>());
        b.Services.AddProblemDetails(o=>o.CustomizeProblemDetails=ProblemDetailsDefaults.Apply);b.Services.AddExceptionHandler<GlobalExceptionHandler>();
        var app=b.Build();app.UseMiddleware<SecurityHeadersMiddleware>();app.UseExceptionHandler();app.UseStatusCodePages();app.UseAuthentication();
        // Actual M1 per-request active account and token-version validation, backed by disposable MySQL.
        app.UseMiddleware<ActiveSessionMiddleware>();
        app.UseAuthorization();var group=app.MapBuildMindApiV1();new RequirementsEndpointModule().MapEndpoints(group);new RequirementsSectionsEndpointModule().MapEndpoints(group);
        var test=group.MapGroup("/_m5-test/projects/{project:guid}").RequireAuthorization();
        test.MapGet("/readiness",async (Guid project,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            if((await Auth(c,u,project,ct)).Snapshot is null)return Results.NotFound();
            var result=await new RequirementReadinessService(new MissingReadiness(),TimeProvider.System).GetAsync(project,u.GetRequiredUserId(),ct);
            return result.Status==RequirementReadinessStatus.Unavailable?Results.StatusCode(503):Results.StatusCode(500);});
        test.MapPost("/reports/{id:guid}",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Pending.Id)return Results.NotFound();
            var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true),f.Directory,f.Clock);
            var r=await repo.TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,ct);return r.Status==ReportWriteStatus.Created?Results.StatusCode(201):Results.StatusCode(409);});
        test.MapPost("/reports/{id:guid}/publish",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Pending.Id)return Results.NotFound();
            var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true),f.Directory,f.Clock);
            var stage=await repo.ReserveAsync(project,id,Pdf,ct);if(stage is null)return Results.StatusCode(409);
            await repo.WriteReservedAsync(project,id,stage,Pdf,ct);var r=await repo.RecoverAsync(project,id,ct);return r.Status==ReportWriteStatus.Transitioned?Results.Ok():Results.StatusCode(409);});
        test.MapGet("/reports/{id:guid}/download",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true),f.Directory,f.Clock);
            var bytes=await repo.ReadVerifiedAsync(project,id,ct);return bytes is null?(IResult)Results.NotFound():Results.File(bytes,"application/pdf");});
        test.MapPost("/architect/{id:guid}",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Request.Id)return Results.NotFound();
            var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true),f.Clock);var r=await repo.TryCreatePendingAtomicallyAsync(f.Request,ct);return r.Status==ArchitectRequestWriteStatus.Created?Results.StatusCode(201):Results.StatusCode(409);});
        test.MapPost("/architect/{id:guid}/withdraw",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true),f.Clock);
            var prior=await repo.GetAsync(project,id,ct);if(prior is null)return Results.NotFound();if(prior.Status!=ArchitectRequestStatus.Pending)return Results.StatusCode(409);
            var r=await repo.TryWithdrawAtomicallyAsync(1,prior.ProposeWithdrawal(1,Now),ct);return r.Status==ArchitectRequestWriteStatus.Withdrawn?Results.Ok():Results.StatusCode(409);});
        await app.StartAsync();return new Host(app,key);
    }
    private static string Requirements(Fixture f)=>$"/api/v1/projects/{f.Project}/requirements";
    private static string TestRoute(Fixture f)=>$"/api/v1/_m5-test/projects/{f.Project}";
    private static async Task Status(Task<HttpResponseMessage> request,int code){using var response=await request;Assert.Equal(code,(int)response.StatusCode);Assert.True(response.Headers.CacheControl?.NoStore);}
    [Fact] public async Task HTTP_01_real_signed_jwt_dashboard_and_cross_owner_requirements()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var anonymous=h.Client();using var bad=h.Client(f.Owner,true);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        await Status(anonymous.GetAsync(Requirements(f)),401);await Status(bad.GetAsync(Requirements(f)),401);await Status(other.GetAsync(Requirements(f)),404);await Status(owner.GetAsync(Requirements(f)),200);
        using var a=JsonDocument.Parse(await owner.GetStringAsync("/api/v1/dashboard/summary"));using var b=JsonDocument.Parse(await other.GetStringAsync("/api/v1/dashboard/summary"));Assert.Equal(1,a.RootElement.GetProperty("totalProjects").GetInt32());Assert.Equal(0,b.RootElement.GetProperty("totalProjects").GetInt32());
    }
    [Fact] public async Task HTTP_02_full_and_section_mutations_use_atomic_port_and_stale_base_rejected()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(other.PutAsJsonAsync(route,body),404);await Status(owner.PutAsJsonAsync(route,body),200);await Status(owner.PutAsJsonAsync(route,body),409);
        using var current=JsonDocument.Parse(await owner.GetStringAsync(route));var second=current.RootElement.GetProperty("revisionId").GetGuid();Assert.NotEqual(first,second);
        await Status(owner.PutAsJsonAsync($"/api/v1/projects/{f.Project}/design-method",new{expectedRevisionId=second,catalogueVersion="catalogue-test",designMethod="manual"}),200);
        using var summary=JsonDocument.Parse(await owner.GetStringAsync(route+"/summary"));Assert.Equal("manual",summary.RootElement.GetProperty("designMethod").GetString());Assert.Equal(3,summary.RootElement.GetProperty("revisionNumber").GetInt64());
    }
    [Fact] public async Task HTTP_03_missing_readiness_authority_never_reports_ready()
    {await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);await Status(other.GetAsync(TestRoute(f)+"/readiness"),404);await Status(owner.GetAsync(TestRoute(f)+"/readiness"),503);}
    [Fact] public async Task HTTP_04_report_creation_publication_and_owner_only_verified_download()
    {await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=TestRoute(f)+$"/reports/{f.Pending.Id}";await Status(other.PostAsync(route,null),404);await Status(owner.PostAsync(route,null),201);await Status(owner.PostAsync(route,null),409);await Status(owner.PostAsync(route+"/publish",null),200);await Status(other.GetAsync(route+"/download"),404);using var r=await owner.GetAsync(route+"/download");Assert.Equal(HttpStatusCode.OK,r.StatusCode);Assert.Equal("application/pdf",r.Content.Headers.ContentType?.MediaType);Assert.Equal(Pdf,await r.Content.ReadAsByteArrayAsync());}
    [Fact] public async Task HTTP_05_consent_create_withdraw_and_cross_owner_denial()
    {await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=TestRoute(f)+$"/architect/{f.Request.Id}";await Status(other.PostAsync(route,null),404);await Status(owner.PostAsync(route,null),201);await Status(other.PostAsync(route+"/withdraw",null),404);await Status(owner.PostAsync(route+"/withdraw",null),200);await Status(owner.PostAsync(route+"/withdraw",null),409);Assert.Equal(3L,await f.VersionAsync());}
    [Fact] public async Task HTTP_06_disabled_account_is_denied()
    {await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);await Status(owner.GetAsync(Requirements(f)),200);await using(var c=f.Context())await c.Set<UserRecord>().Where(x=>x.Id==f.Owner).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.IsActive,false));await Status(owner.GetAsync(Requirements(f)),401);}
    [Fact] public async Task HTTP_07_revoked_token_cannot_save_and_fresh_token_can()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var old=h.Client(f.Owner);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        await Status(old.GetAsync(route),200);
        await using(var c=f.Context())await c.Set<UserRecord>().Where(x=>x.Id==f.Owner).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.TokenVersion,2L));
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(old.GetAsync(route),401);await Status(old.PutAsJsonAsync(route,body),401);
        await using(var c=f.Context())Assert.Equal(1,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        using var fresh=h.Client(f.Owner,tokenVersion:2);await Status(fresh.PutAsJsonAsync(route,body),200);
        await using(var c=f.Context())Assert.Equal(2,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
    }
    [Fact] public async Task HTTP_08_missing_token_version_and_unknown_account_fail_closed()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var missing=h.Client(f.Owner,omitVersion:true);using var unknown=h.Client(Guid.NewGuid());using var owner=h.Client(f.Owner);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(missing.GetAsync(route),401);await Status(missing.PutAsJsonAsync(route,body),401);await Status(unknown.GetAsync(route),401);await Status(unknown.PutAsJsonAsync(route,body),401);
        await using(var c=f.Context())Assert.Equal(1,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        await Status(owner.GetAsync(route),200);
    }
    [Fact] public async Task HTTP_09_committed_fixture_transfer_denies_previous_owner_without_write()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var old=h.Client(f.Owner);using var next=h.Client(f.Other);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        await Status(old.GetAsync(route),200);await Status(next.GetAsync(route),404);
        // Synthetic committed transfer for the test only, not an approved ownership lifecycle writer.
        await using(var c=f.Context())Assert.Equal(1,await c.Set<ProjectRecord>().Where(x=>x.Id==f.Project&&x.OwnerId==f.Owner&&x.AuthorizationVersion==1).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.OwnerId,f.Other).SetProperty(x=>x.AuthorizationVersion,2L)));
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(old.GetAsync(route),404);await Status(old.PutAsJsonAsync(route,body),404);
        await using(var c=f.Context())Assert.Equal(1,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        await Status(next.GetAsync(route),200);await Status(next.PutAsJsonAsync(route,body),200);
        await using(var c=f.Context())Assert.Equal(2,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
    }
    [Fact] public async Task HTTP_10_missing_catalogue_fails_closed_without_revision_or_receipt()
    {
        await using var f=await Fixture.CreateAsync(); await using var h=await Start(f,catalogueAvailable:false); using var owner=h.Client(f.Owner);
        var route=Requirements(f); var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(owner.GetAsync(route),200); await Status(owner.PutAsJsonAsync(route,body),503);
        await using var c=f.Context(); Assert.Equal(1,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        Assert.Equal(0L,(await c.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
    }
    [Fact] public async Task HTTP_11_stale_catalogue_rejected_without_revision_or_receipt()
    {
        await using var f=await Fixture.CreateAsync(); await using var h=await Start(f); using var owner=h.Client(f.Owner);
        var route=Requirements(f); var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="stale-catalogue",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(owner.PutAsJsonAsync(route,body),409);
        await using var c=f.Context(); Assert.Equal(1,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        Assert.Equal(0L,(await c.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
    }
    [Fact] public async Task HTTP_12_authorized_first_save_creates_one_revision_and_head()
    {
        await using var f=await Fixture.CreateAsync(); var project=Guid.NewGuid();
        await using(var c=f.Context()){c.Add(new ProjectRecord{Id=project,OwnerId=f.Owner,Name="synthetic first save",Status="Created",Revision=1,AuthorizationVersion=1,CreatedAtUtc=Now});await c.SaveChangesAsync();}
        await using var h=await Start(f); using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        var route=$"/api/v1/projects/{project}/requirements";
        var body=new{expectedRevisionId=(Guid?)null,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=1}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(owner.GetAsync(route),204);await Status(other.PutAsJsonAsync(route,body),404);await Status(owner.PutAsJsonAsync(route,body),200);await Status(owner.PutAsJsonAsync(route,body),409);
        await using var check=f.Context();Assert.Equal(1,await check.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==project));
        Assert.Equal(1L,await check.Set<RequirementHeadRecord>().Where(x=>x.ProjectId==project).Select(x=>x.CurrentRevisionNumber).SingleAsync());
        Assert.Equal(1L,(await check.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
    }
    // Pause after the service has read the authoritative project scope and revision, before write dispatch.
    // Synthetic test hook only. Bounded waits avoid an indefinitely blocked request.
    private sealed class GatedCatalogue(int expected):IRequirementCatalogueProvider
    {
        private int arrivals;
        private readonly TaskCompletionSource<bool> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> released=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ready=>ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        public void Release()=>released.TrySetResult(true);
        public async Task<RequirementCatalogue?> GetForProjectAsync(Guid projectId,CancellationToken cancellationToken)
        {
            if(Interlocked.Increment(ref arrivals)==expected)ready.TrySetResult(true);
            await released.Task.WaitAsync(TimeSpan.FromSeconds(20),cancellationToken);
            return Catalogue();
        }
    }
    [Fact] public async Task HTTP_13_transfer_after_read_before_write_rejects_old_scope_without_receipt()
    {
        await using var f=await Fixture.CreateAsync(); var gate=new GatedCatalogue(1);
        await using var h=await Start(f,catalogueOverride:gate); using var old=h.Client(f.Owner);using var next=h.Client(f.Other);
        var route=Requirements(f); var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        var pending=old.PutAsJsonAsync(route,body);
        try
        {
            await gate.Ready;
            // Direct fixture-only ownership mutation, not the real project lifecycle writer.
            await using var transfer=f.Context();
            Assert.Equal(1,await transfer.Set<ProjectRecord>().Where(x=>x.Id==f.Project&&x.OwnerId==f.Owner&&x.AuthorizationVersion==1).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.OwnerId,f.Other).SetProperty(x=>x.AuthorizationVersion,2L)));
        }
        finally { gate.Release(); }
        await Status(pending,404);
        await using(var check=f.Context())
        {
            Assert.Equal(1,await check.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
            Assert.Equal(first,await check.Set<RequirementHeadRecord>().Where(x=>x.ProjectId==f.Project).Select(x=>x.CurrentRevisionId).SingleAsync());
            Assert.Equal(0L,(await check.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
        }
        await Status(next.GetAsync(route),200); await Status(next.PutAsJsonAsync(route,body),200);
        await using var final=f.Context();
        Assert.Equal(2,await final.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        Assert.Equal(1L,(await final.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
    }
    [Fact] public async Task HTTP_14_two_requests_same_base_only_one_revision_and_receipt_commits()
    {
        await using var f=await Fixture.CreateAsync();var gate=new GatedCatalogue(2);
        await using var h=await Start(f,catalogueOverride:gate);using var a=h.Client(f.Owner);using var b=h.Client(f.Owner);
        var route=Requirements(f); var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        var p=a.PutAsJsonAsync(route,body);var q=b.PutAsJsonAsync(route,body);
        try { await gate.Ready; } finally { gate.Release(); }
        await Task.WhenAll(p,q);using var ra=await p;using var rb=await q;
        Assert.Equal(new[]{200,409},new[]{(int)ra.StatusCode,(int)rb.StatusCode}.OrderBy(x=>x).ToArray());
        Assert.True(ra.Headers.CacheControl?.NoStore);Assert.True(rb.Headers.CacheControl?.NoStore);
        await using var check=f.Context();
        Assert.Equal(2,await check.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        var head=await check.Set<RequirementHeadRecord>().AsNoTracking().SingleAsync(x=>x.ProjectId==f.Project);
        Assert.Equal(2L,head.CurrentRevisionNumber);Assert.NotEqual(first,head.CurrentRevisionId);
        Assert.Equal(1L,(await check.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
        var winner=ra.StatusCode==HttpStatusCode.OK?ra:rb;
        using var payload=JsonDocument.Parse(await winner.Content.ReadAsStringAsync());
        Assert.Equal(head.CurrentRevisionId,payload.RootElement.GetProperty("revisionId").GetGuid());
    }
    [Fact] public async Task HTTP_15_all_requirement_section_routes_preserve_snapshot_and_enforce_owner()
    {
        await using var f=await Fixture.CreateAsync(); await using var h=await Start(f);
        using var owner=h.Client(f.Owner); using var other=h.Client(f.Other); using var anon=h.Client();
        var route=Requirements(f); var design=$"/api/v1/projects/{f.Project}/design-method";
        foreach(var path in new[]{route,route+"/spaces",route+"/relationships",route+"/summary"})
        {
            await Status(anon.GetAsync(path),401); await Status(other.GetAsync(path),404); await Status(owner.GetAsync(path),200);
        }
        var initial=f.Pending.InputSnapshot.Requirements.Id;
        var spaces=new{expectedRevisionId=initial,catalogueVersion="catalogue-test",additionalSpaces=Array.Empty<object>()};
        await Status(other.PutAsJsonAsync(route+"/spaces",spaces),404);
        await Status(owner.PutAsJsonAsync(route+"/spaces",spaces),200);
        using var s=JsonDocument.Parse(await owner.GetStringAsync(route+"/spaces"));
        var second=s.RootElement.GetProperty("revisionId").GetGuid(); Assert.NotEqual(initial,second);
        Assert.Equal(2L,s.RootElement.GetProperty("revisionNumber").GetInt64());
        Assert.Equal(1,s.RootElement.GetProperty("floorCount").GetInt32());
        var relationships=new{expectedRevisionId=second,catalogueVersion="catalogue-test",relationships=Array.Empty<object>()};
        await Status(other.PutAsJsonAsync(route+"/relationships",relationships),404);
        await Status(owner.PutAsJsonAsync(route+"/relationships",relationships),200);
        using var r=JsonDocument.Parse(await owner.GetStringAsync(route+"/relationships"));
        var third=r.RootElement.GetProperty("revisionId").GetGuid(); Assert.NotEqual(second,third);
        var method=new{expectedRevisionId=third,catalogueVersion="catalogue-test",designMethod="manual"};
        await Status(other.PutAsJsonAsync(design,method),404); await Status(owner.PutAsJsonAsync(design,method),200);
        using var summary=JsonDocument.Parse(await owner.GetStringAsync(route+"/summary"));
        Assert.Equal(4L,summary.RootElement.GetProperty("revisionNumber").GetInt64());
        Assert.Equal("manual",summary.RootElement.GetProperty("designMethod").GetString());
        Assert.Equal(1,summary.RootElement.GetProperty("groundFloorRooms")[0].GetProperty("count").GetInt32());
        Assert.Empty(summary.RootElement.GetProperty("additionalSpaces").EnumerateArray());
        Assert.Empty(summary.RootElement.GetProperty("relationships").EnumerateArray());
        await using var c=f.Context(); Assert.Equal(4,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        Assert.Equal(3L,(await c.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
    }
    [Fact] public async Task HTTP_16_section_invalid_or_stale_payload_never_creates_revision_or_receipt()
    {
        await using var f=await Fixture.CreateAsync(); await using var h=await Start(f); using var owner=h.Client(f.Owner);
        var route=Requirements(f); var initial=f.Pending.InputSnapshot.Requirements.Id;
        await Status(owner.PutAsJsonAsync(route+"/spaces",new{expectedRevisionId=initial,catalogueVersion="catalogue-test"}),400);
        await Status(owner.PutAsJsonAsync(route+"/relationships",new{expectedRevisionId=(Guid?)null,catalogueVersion="catalogue-test",relationships=Array.Empty<object>()}),400);
        await Status(owner.PutAsJsonAsync(route+"/spaces",new{expectedRevisionId=Guid.NewGuid(),catalogueVersion="catalogue-test",additionalSpaces=Array.Empty<object>()}),409);
        await Status(owner.PutAsJsonAsync(route+"/relationships",new{expectedRevisionId=initial,catalogueVersion="stale-catalogue",relationships=Array.Empty<object>()}),409);
        await using var c=f.Context(); Assert.Equal(1,await c.Set<RequirementRevisionRecord>().CountAsync(x=>x.ProjectId==f.Project));
        Assert.Equal(initial,await c.Set<RequirementHeadRecord>().Where(x=>x.ProjectId==f.Project).Select(x=>x.CurrentRevisionId).SingleAsync());
        Assert.Equal(0L,(await c.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync()).Single());
    }
    private sealed class Fixture(DisposableMySqlDatabase db,string directory):IAsyncDisposable
    {
        public string Directory=>directory; public Guid Project {get;}=Guid.NewGuid(); public Guid Owner {get;}=Guid.NewGuid(); public Guid Other {get;}=Guid.NewGuid();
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
            await using var c=Context();await c.Database.MigrateAsync(); await c.Database.ExecuteSqlRawAsync(M5C01IsolatedReceiptSchema.CreateSql);foreach(var sql in M5D06D07Schema.Statements)await c.Database.ExecuteSqlRawAsync(sql);
            var email=$"{Owner:N}@example.invalid";c.Add(new UserRecord{Id=Owner,Email=email,NormalizedEmail=email.ToUpperInvariant(),PasswordHash="synthetic-hash",IsActive=true,CreatedAtUtc=Now});
            var otherEmail=$"{Other:N}@example.invalid"; c.Add(new UserRecord{Id=Other,Email=otherEmail,NormalizedEmail=otherEmail.ToUpperInvariant(),PasswordHash="synthetic-hash",IsActive=true,CreatedAtUtc=Now});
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
