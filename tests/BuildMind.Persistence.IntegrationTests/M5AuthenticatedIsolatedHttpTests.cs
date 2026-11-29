using Microsoft.Extensions.Configuration;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using System.Data;
using System.Text.Json.Serialization;
using BuildMind.Infrastructure.Reports;
using BuildMind.Application.Features.ArchitectRequests.Contracts;
using BuildMind.Application.Features.Reports.Contracts;
using BuildMind.Application.Features.Reports.Services;
using BuildMind.Application.Features.PlanEditor.Contracts;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using BuildMind.API.Endpoints.Requirements;
using BuildMind.API.Documentation;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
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
    private sealed class AtomicRequirements(BuildMindDbContext c,ICurrentUser user):IRequirementsApplicationService,IRequirementsSectionApplicationService
    {
        private async Task<(ProjectAuthorizationSnapshot? Scope,RequirementRevisionDto? Current)> Read(Guid project,CancellationToken ct)
        {
            var auth=await Auth(c,user,project,ct); if(auth.Snapshot is not {} scope)return (null,null);
            return await Runner(c).ExecuteAsync<(ProjectAuthorizationSnapshot?,RequirementRevisionDto?)>(async token=>{
                if(!await new ProjectMutationAuthorization(c).LockAndCheckAsync(project,scope.ActorId,scope.Version.Value,token))return (null,null);
                var head=await c.Set<RequirementHeadRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==project,token);
                if(head is null)return (scope,null);
                var row=await c.Set<RequirementRevisionRecord>().AsNoTracking().SingleAsync(x=>x.ProjectId==project&&x.Id==head.CurrentRevisionId,token);
                return (scope,new RequirementRevisionDto(RequirementRevisionMapper.ToDomain(row)));
            },ct);
        }
        public async Task<RequirementsOperationResult> GetAsync(Guid projectId,CancellationToken ct)
        { var (scope,current)=await Read(projectId,ct);return scope is null?new(RequirementsOperationStatus.NotFound):current is null?new(RequirementsOperationStatus.NoSavedRevision):new(RequirementsOperationStatus.Success,current); }
        public Task<RequirementsOperationResult> SaveAsync(Guid projectId,SaveRequirementsRequest? request,CancellationToken ct)=>Save(projectId,_=>request,ct);
        public Task<RequirementsOperationResult> SaveDesignMethodAsync(Guid p,SaveDesignMethodRequest r,CancellationToken ct)=>Save(p,x=>x is null?null:M5C01IsolatedSectionComposer.DesignMethod(x,r),ct);
        public Task<RequirementsOperationResult> SaveSpacesAsync(Guid p,SaveAdditionalSpacesRequest r,CancellationToken ct)=>Save(p,x=>x is null?null:M5C01IsolatedSectionComposer.Spaces(x,r),ct);
        public Task<RequirementsOperationResult> SaveRelationshipsAsync(Guid p,SaveRoomRelationshipsRequest r,CancellationToken ct)=>Save(p,x=>x is null?null:M5C01IsolatedSectionComposer.Relationships(x,r),ct);
        private async Task<RequirementsOperationResult> Save(Guid project,Func<RequirementRevisionDto?,SaveRequirementsRequest?> compose,CancellationToken ct)
        {
            var (scope,current)=await Read(project,ct); if(scope is null)return new(RequirementsOperationStatus.NotFound);
            SaveRequirementsRequest? req;try{req=compose(current);}catch(M5C01StaleSectionException){return new(RequirementsOperationStatus.RevisionConflict);}
            if(req is null||req.ExpectedRevisionId!=current?.RevisionId)return new(RequirementsOperationStatus.RevisionConflict);
            var validation=RequirementContractValidator.Validate(req,Catalogue());
            if(validation.Status!=RequirementValidationStatus.Valid)return new(RequirementsOperationStatus.ValidationFailed,issues:validation.Issues);
            var proposed=validation.CreateRevision(Guid.NewGuid(),project,checked((current?.RevisionNumber??0)+1),Now);
            // New server operation per HTTP request. No claim of client-retry idempotency.
            var command=new M5C01PreparedCommand(scope,Guid.NewGuid(),req.ExpectedRevisionId,proposed);
            var outcome=await new M5C01IsolatedMySqlAtomicPort(c,Runner(c),user).ExecuteAuthorizedOnceAsync(command,ct);
            return outcome.Kind switch{
                M5C01OutcomeKind.Saved when outcome.SavedRevisionId==proposed.Id=>new(RequirementsOperationStatus.Success,new RequirementRevisionDto(proposed)),
                M5C01OutcomeKind.AccessDenied or M5C01OutcomeKind.AuthorizationChanged or M5C01OutcomeKind.ProjectNotFound=>new(RequirementsOperationStatus.NotFound),
                M5C01OutcomeKind.RequirementRevisionConflict=>new(RequirementsOperationStatus.RevisionConflict),
                M5C01OutcomeKind.DependencyTimeout=>new(RequirementsOperationStatus.DependencyTimeout),
                M5C01OutcomeKind.DependencyUnavailable=>new(RequirementsOperationStatus.DependencyUnavailable),
                _=>new(RequirementsOperationStatus.InvalidDependencyResponse)};
        }
    }
    private sealed class MissingReadiness:IRequirementReadinessContextProvider
    { public Task<RequirementReadinessContext?> GetAsync(Guid projectId,Guid authenticatedUserId,CancellationToken cancellationToken)=>Task.FromResult<RequirementReadinessContext?>(null); }
    private sealed class Host(WebApplication app,SymmetricSecurityKey key):IAsyncDisposable
    {
        public HttpClient Client(Guid? actor=null,bool invalid=false,long? sessionVersion=1,bool expired=false)
        {
            var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(30)};
                        if(actor is {} id)
            {
                var claims=new List<Claim>{new("sub",id.ToString())};
                if(sessionVersion.HasValue) claims.Add(new("tv",sessionVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                var token=new JwtSecurityToken("m5-isolated","m5-tests",claims,DateTime.UtcNow.AddMinutes(-10),DateTime.UtcNow.AddMinutes(expired?-1:5),new SigningCredentials(invalid?new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)):key,SecurityAlgorithms.HmacSha256));
                client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",new JwtSecurityTokenHandler().WriteToken(token));
            }
            return client;
        }
        public async ValueTask DisposeAsync(){await app.StopAsync();await app.DisposeAsync();}
    }
    // Test-only adapter. Grant rows are synthetic; neither this type nor the routes certify M3/G12 authority.
    private sealed class FixtureReportBoundary(M5D06ReportRepository repo,Report proposal,TimeProvider clock)
        : IReportGenerationBoundaryCandidate
    {
        private bool Matches(Guid actor,ReportGenerationRequest r)=>actor==proposal.RequestedBy && r.ProjectId==proposal.ProjectId &&
            r.ReportId==proposal.Id && r.PlanId==proposal.InputSnapshot.Plan.PlanId && r.PlanRevisionId==proposal.InputSnapshot.Plan.RevisionId &&
            r.ConfirmationId==proposal.InputSnapshot.Confirmation.ConfirmationId && r.GeometryHash==proposal.InputSnapshot.Plan.GeometryHash;
        private bool Same(Guid actor,Report pending)=>actor==proposal.RequestedBy && M5ReportCodec.Encode(pending)==M5ReportCodec.Encode(proposal);
        public async Task<ReportAcceptance> AcceptAsync(Guid actor,ReportGenerationRequest request,CancellationToken ct)
        {
            if(!Matches(actor,request))return new(ReportAcceptanceStatus.Rejected);
            var r=await repo.TryCreatePendingAtomicallyAsync(proposal,new ReportSourceExpectation(proposal.InputSnapshot),ct);
            return r.Status switch
            {
                ReportWriteStatus.Created=>new(ReportAcceptanceStatus.Accepted,r.SavedReport),
                ReportWriteStatus.ReportAlreadyExists=>new(ReportAcceptanceStatus.Existing),
                ReportWriteStatus.SourceUnavailable=>new(ReportAcceptanceStatus.Unavailable),
                ReportWriteStatus.SourceConflict or ReportWriteStatus.ReportNotFound=>new(ReportAcceptanceStatus.Rejected),
                _=>new(ReportAcceptanceStatus.Unknown)
            };
        }
        public async Task<ReportPublication> PublishAsync(Guid actor,Report pending,ReadOnlyMemory<byte> bytes,string expectedHash,CancellationToken ct)
        {
            if(!Same(actor,pending)||ReportArtifactIntegrity.Hash(bytes.Span)!=expectedHash)return new(ReportPublicationStatus.Unknown);
            var stage=await repo.ReserveAsync(pending.ProjectId,pending.Id,bytes,ct);
            if(stage is null)return new(ReportPublicationStatus.Unknown);
            await repo.WriteReservedAsync(pending.ProjectId,pending.Id,stage,bytes,ct);
            var r=await repo.RecoverAsync(pending.ProjectId,pending.Id,ct);
            return r.Status==ReportWriteStatus.Transitioned && r.SavedReport?.Artifact is {} artifact
                ?new(ReportPublicationStatus.Published,artifact):new(ReportPublicationStatus.Unknown);
        }
        public async Task<bool> FailAsync(Guid actor,Report pending,string safeCode,CancellationToken ct)
        {
            if(!Same(actor,pending))return false;
            var r=await repo.TryTransitionAtomicallyAsync(1,pending.Fail(1,safeCode,clock.GetUtcNow()),ct);
            return r.Status==ReportWriteStatus.Transitioned;
        }
    }
    private sealed class FailingReportRenderer:IPreliminaryReportRenderer
    {
        public Task<byte[]> RenderAsync(ReportRenderData data,CancellationToken token)=>throw new InvalidOperationException("Synthetic renderer failure.");
    }
    // Presence-aware test transport: identities/timestamp/status come from the pre-provisioned fixture, not the request.
    private sealed class ConsentBody
    {
        public ConsentBody() {}
        [JsonRequired] public Guid RecipientId {get;init;}
        [JsonRequired] public Guid? ReportId {get;init;}
        [JsonRequired] public Guid[]? DocumentIds {get;init;}
        [JsonRequired] public bool ExplicitConsent {get;init;}
        [JsonRequired] public string? AcknowledgedPolicyVersion {get;init;}
    }
    private static object ConsentInput(ArchitectRequest r,bool consent=true,Guid? recipient=null,string? policy=null,Guid[]? docs=null)=>new{
        recipientId=recipient??r.RecipientId,reportId=r.Consent.ReportId,documentIds=docs??r.Consent.DocumentIds.ToArray(),
        explicitConsent=consent,acknowledgedPolicyVersion=policy??r.Consent.PolicyVersion};
    private static async Task<Host> Start(Fixture f,bool documentation=false)
    {
        var b=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName=documentation?"Development":"Testing",Args=[]});
        b.WebHost.ConfigureKestrel(k=>{k.Listen(IPAddress.Loopback,0);k.Limits.MaxRequestBodySize=1024*1024;k.AddServerHeader=false;});
        b.Logging.ClearProviders(); // test host only; no JWT / DB secret logging
        var key=new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        b.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>{o.MapInboundClaims=false;o.IncludeErrorDetails=false;o.TokenValidationParameters=new(){ValidateIssuer=true,ValidIssuer="m5-isolated",ValidateAudience=true,ValidAudience="m5-tests",ValidateIssuerSigningKey=true,IssuerSigningKey=key,ValidateLifetime=true,ClockSkew=TimeSpan.Zero};});
        b.Services.AddAuthorization(); b.Services.AddHttpContextAccessor();b.Services.AddScoped<ICurrentUser,HttpContextCurrentUser>();
        b.Services.AddScoped<BuildMindDbContext>(_=>f.Context());b.Services.AddScoped<IProjectRepository,ProjectRepository>();
        b.Services.AddDashboardFeature();
        b.Services.AddScoped<IUserSecurityStateReader>(s=>new UserSessionStore(s.GetRequiredService<BuildMindDbContext>(),Runner(s.GetRequiredService<BuildMindDbContext>())));
        if(!documentation) b.Services.AddIsolatedAtomicRequirementsFeature<AtomicRequirements>(b.Environment);
        else
        {
            // Documentation-only custom test host, NOT Program.cs and NOT runtime activation.
            b.Services.AddScoped<AtomicRequirements>();
            b.Services.AddScoped<IRequirementsApplicationService>(s=>s.GetRequiredService<AtomicRequirements>());
            b.Services.AddScoped<IRequirementsSectionApplicationService>(s=>s.GetRequiredService<AtomicRequirements>());
            b.Services.AddSingleton<IApiEndpointModule,RequirementsEndpointModule>();
            b.Services.AddSingleton<IApiEndpointModule,RequirementsSectionsEndpointModule>();
        }
        b.AddBuildMindDevelopmentSwagger(bearerAuthenticationEnabled:true);
        b.Services.AddProblemDetails(o=>o.CustomizeProblemDetails=ProblemDetailsDefaults.Apply);b.Services.AddExceptionHandler<GlobalExceptionHandler>();
        var app=b.Build();app.UseMiddleware<SecurityHeadersMiddleware>();app.UseExceptionHandler();app.UseStatusCodePages();
        app.UseBuildMindDevelopmentSwagger();app.UseAuthentication();
        // Actual M1 account-state middleware and persisted session store, in an isolated host.
        app.UseMiddleware<ActiveSessionMiddleware>();
        app.UseAuthorization();
        using(var scope=app.Services.CreateScope())
        {
            var full=scope.ServiceProvider.GetRequiredService<IRequirementsApplicationService>();
            Assert.IsType<AtomicRequirements>(full);
            Assert.Same(full,scope.ServiceProvider.GetRequiredService<IRequirementsSectionApplicationService>());
        }
        var group=app.MapBuildMindApiV1();
        var test=group.MapGroup("/_m5-test/projects/{project:guid}").RequireAuthorization().ExcludeFromDescription();
        test.MapGet("/readiness",async (Guid project,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            if((await Auth(c,u,project,ct)).Snapshot is null)return Results.NotFound();
            var result=await new RequirementReadinessService(new MissingReadiness(),TimeProvider.System).GetAsync(project,u.GetRequiredUserId(),ct);
            return result.Status==RequirementReadinessStatus.Unavailable?Results.StatusCode(503):Results.StatusCode(500);});
        test.MapPost("/reports/{id:guid}",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Pending.Id)return Results.NotFound();
            var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Directory,f.Clock);
            var r=await repo.TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,ct);return r.Status==ReportWriteStatus.Created?Results.StatusCode(201):Results.StatusCode(409);});
        test.MapPost("/reports/{id:guid}/publish",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Pending.Id)return Results.NotFound();
            var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Directory,f.Clock);
            var stage=await repo.ReserveAsync(project,id,Pdf,ct);if(stage is null)return Results.StatusCode(409);
            await repo.WriteReservedAsync(project,id,stage,Pdf,ct);var r=await repo.RecoverAsync(project,id,ct);return r.Status==ReportWriteStatus.Transitioned?Results.Ok():Results.StatusCode(409);});
        test.MapGet("/reports/{id:guid}/download",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Directory,f.Clock);
            var bytes=await repo.ReadVerifiedAsync(project,id,ct);return bytes is null?(IResult)Results.NotFound():Results.File(bytes,"application/pdf");});
        test.MapPost("/architect/{id:guid}",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Request.Id)return Results.NotFound();
            var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Clock);var r=await repo.TryCreatePendingAtomicallyAsync(f.Request,ct);return r.Status==ArchitectRequestWriteStatus.Created?Results.StatusCode(201):Results.StatusCode(409);});
        test.MapPost("/architect/{id:guid}/withdraw",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Clock);
            var prior=await repo.GetAsync(project,id,ct);if(prior is null)return Results.NotFound();if(prior.Status!=ArchitectRequestStatus.Pending)return Results.StatusCode(409);
            var r=await repo.TryWithdrawAtomicallyAsync(1,prior.ProposeWithdrawal(1,Now),ct);return r.Status==ArchitectRequestWriteStatus.Withdrawn?Results.Ok():Results.StatusCode(409);});
        test.MapPost("/reports/{id:guid}/generate",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project||id!=f.Pending.Id)return Results.NotFound();
            var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Directory,f.Clock);
            var p=f.Pending.InputSnapshot.Plan;
            var request=new ReportGenerationRequest(project,id,p.PlanId,p.RevisionId,f.Pending.InputSnapshot.Confirmation.ConfirmationId,p.GeometryHash);
            var r=await new ReportGenerationCandidate(new FixtureReportBoundary(repo,f.Pending,f.Clock),new PreliminaryPdfRenderer()).GenerateAsync(u.GetRequiredUserId(),request,ct);
            return r switch{ReportGenerationOutcome.Published=>Results.StatusCode(201),ReportGenerationOutcome.Existing or ReportGenerationOutcome.Rejected=>Results.StatusCode(409),
                ReportGenerationOutcome.Unavailable=>Results.StatusCode(503),_=>Results.StatusCode(500)};});
        test.MapGet("/reports/{id:guid}/status",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();
            var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Directory,f.Clock);
            var r=await repo.GetAsync(project,id,ct);return r is null?Results.NotFound():Results.Ok(new{reportId=r.Id,projectId=r.ProjectId,status=r.Status.ToString(),stateVersion=r.StateVersion});});
        test.MapPost("/architect/{id:guid}/consent",async (Guid project,Guid id,HttpContext ctx,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null||project!=f.Project)return Results.NotFound();
            var proposed=id==f.Request.Id?f.Request:id==f.ReportRequest.Id?f.ReportRequest:null;
            if(proposed is null)return Results.NotFound();
            if(!ctx.Request.HasJsonContentType())return Results.StatusCode(415);
            ConsentBody? input;try{input=await ctx.Request.ReadFromJsonAsync<ConsentBody>(ct);}catch(JsonException){return Results.BadRequest();}
            if(input is null||!input.ExplicitConsent||input.DocumentIds is null||input.DocumentIds.Length>100||input.DocumentIds.Distinct().Count()!=input.DocumentIds.Length||
               input.RecipientId!=proposed.RecipientId||input.ReportId!=proposed.Consent.ReportId||!input.DocumentIds.SequenceEqual(proposed.Consent.DocumentIds)||
               input.AcknowledgedPolicyVersion!=proposed.Consent.PolicyVersion)return Results.BadRequest();
            var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Clock);
            var r=await repo.TryCreatePendingAtomicallyAsync(proposed,ct);
            return r.Status switch{ArchitectRequestWriteStatus.Created=>Results.StatusCode(201),ArchitectRequestWriteStatus.PolicyUnavailable=>Results.StatusCode(503),
                ArchitectRequestWriteStatus.NotFound=>Results.NotFound(),_=>Results.StatusCode(409)};});
        test.MapGet("/architect/{id:guid}/status",async (Guid project,Guid id,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();
            var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Clock);
            var r=await repo.GetAsync(project,id,ct);return r is null?Results.NotFound():Results.Ok(new ArchitectRequestDto(r));});
        test.MapGet("/architect",async (Guid project,BuildMindDbContext c,ICurrentUser u,CancellationToken ct)=>{
            var a=(await Auth(c,u,project,ct)).Snapshot;if(a is null)return Results.NotFound();
            var repo=new M5D07ArchitectRepository(new M5WorkflowStore(c,Runner(c),u,a,true,requireSessionVersion:true),f.Clock);
            var r=await repo.ListAsync(project,ct);return Results.Ok(r.Select(x=>new ArchitectRequestDto(x)).ToArray());});
        await app.StartAsync();return new Host(app,key);
    }
    private static async Task<Host> StartCanonical(Fixture f, bool documentation = false)
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = documentation ? "Development" : "Testing", Args = [] });
        b.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, 0); k.AddServerHeader = false; });
        b.Logging.ClearProviders();
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        b.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => { o.MapInboundClaims=false; o.IncludeErrorDetails=false; o.TokenValidationParameters=new(){ValidateIssuer=true,ValidIssuer="m5-isolated",ValidateAudience=true,ValidAudience="m5-tests",ValidateIssuerSigningKey=true,IssuerSigningKey=key,ValidateLifetime=true,ClockSkew=TimeSpan.Zero}; });
        b.Services.AddAuthorization(); b.Services.AddHttpContextAccessor(); b.Services.AddScoped<ICurrentUser,HttpContextCurrentUser>();
        b.Services.AddScoped<BuildMindDbContext>(_ => f.Context()); b.Services.AddScoped<IProjectRepository,ProjectRepository>();
        b.Services.AddScoped<TransactionRunner>(s => Runner(s.GetRequiredService<BuildMindDbContext>()));
        b.Services.AddSingleton<TimeProvider>(f.Clock);
        b.Services.AddScoped<IUserSecurityStateReader>(s => new UserSessionStore(s.GetRequiredService<BuildMindDbContext>(), Runner(s.GetRequiredService<BuildMindDbContext>())));
        b.Services.AddDashboardFeature();
        var path = Path.Combine(f.Directory, "canonical-test-catalogue.json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { ApprovalReference="SYNTHETIC-TEST-ONLY", Projects=new[] {new {ProjectId=f.Project, Identity="test-only", Version="catalogue-test", SchemaVersion="requirements-v1", FloorCountBounds=new {Minimum=1,Maximum=3}, Rooms=new[] {new {RoomType="bedroom", Bounds=new {Minimum=1,Maximum=4}, Required=true}}, AdditionalSpaces=Array.Empty<object>(), Relationships=Array.Empty<object>(), DesignMethods=new[]{"manual"}, DesignMethodRequired=false}}});
        await File.WriteAllBytesAsync(path, bytes);
        var catalogue = M5ApprovedCatalogueProvider.Load(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["M5:ProductionComposition:CataloguePath"]=path, ["M5:ProductionComposition:CatalogueSha256"]=Convert.ToHexString(SHA256.HashData(bytes)) }).Build());
        b.Services.AddSingleton(catalogue); b.Services.AddSingleton<IRequirementCatalogueProvider>(catalogue);
        b.Services.AddScoped<M5CanonicalAtomicRequirementsWriter>(); b.Services.AddScoped<IM5C01AuthoritativeAtomicPort,M5CatalogueBoundAtomicPort>();
        if (!documentation) b.Services.AddIsolatedAtomicRequirementsFeature<M5CanonicalRequirementsApplicationService>(b.Environment);
        else
        {
            b.Services.AddScoped<M5CanonicalRequirementsApplicationService>();
            b.Services.AddScoped<IRequirementsApplicationService>(s => s.GetRequiredService<M5CanonicalRequirementsApplicationService>());
            b.Services.AddScoped<IRequirementsSectionApplicationService>(s => s.GetRequiredService<M5CanonicalRequirementsApplicationService>());
            b.Services.AddSingleton<IApiEndpointModule,RequirementsEndpointModule>(); b.Services.AddSingleton<IApiEndpointModule,RequirementsSectionsEndpointModule>();
        }
        b.AddBuildMindDevelopmentSwagger(bearerAuthenticationEnabled:true);
        b.Services.AddProblemDetails(o => o.CustomizeProblemDetails=ProblemDetailsDefaults.Apply); b.Services.AddExceptionHandler<GlobalExceptionHandler>();
        var app=b.Build();
        try
        {
            app.UseMiddleware<SecurityHeadersMiddleware>(); app.UseExceptionHandler(); app.UseStatusCodePages(); app.UseBuildMindDevelopmentSwagger();
            app.UseAuthentication(); app.UseMiddleware<ActiveSessionMiddleware>(); app.UseAuthorization();
            app.MapBuildMindApiV1();
            await app.StartAsync(); return new Host(app,key);
        }
        catch { await app.DisposeAsync(); throw; }
    }
    private static async Task AssertCanonicalReceipts(Fixture f, int expected)
    {
        await using var c = f.Context();
        Assert.Equal(expected, await c.Set<M5RequirementMutationReceiptRecord>().CountAsync(x => x.ProjectKey == f.Project.ToString("N")));
        var isolated = await c.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync();
        Assert.Equal(0L, isolated.Single());
    }
    [Fact] public async Task CanonicalHTTP_01_real_signed_jwt_dashboard_and_cross_owner_requirements()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f);using var anonymous=h.Client();using var bad=h.Client(f.Owner,true);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        await Status(anonymous.GetAsync(Requirements(f)),401);await Status(bad.GetAsync(Requirements(f)),401);await Status(other.GetAsync(Requirements(f)),404);await Status(owner.GetAsync(Requirements(f)),200);
        using var a=JsonDocument.Parse(await owner.GetStringAsync("/api/v1/dashboard/summary"));using var b=JsonDocument.Parse(await other.GetStringAsync("/api/v1/dashboard/summary"));Assert.Equal(1,a.RootElement.GetProperty("totalProjects").GetInt32());Assert.Equal(0,b.RootElement.GetProperty("totalProjects").GetInt32());
    }
    [Fact] public async Task CanonicalHTTP_02_full_and_section_mutations_use_atomic_port_and_stale_base_rejected()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        var body=new{expectedRevisionId=first,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null};
        await Status(other.PutAsJsonAsync(route,body),404);await Status(owner.PutAsJsonAsync(route,body),200);await Status(owner.PutAsJsonAsync(route,body),409);
        using var current=JsonDocument.Parse(await owner.GetStringAsync(route));var second=current.RootElement.GetProperty("revisionId").GetGuid();Assert.NotEqual(first,second);
        await Status(owner.PutAsJsonAsync($"/api/v1/projects/{f.Project}/design-method",new{expectedRevisionId=second,catalogueVersion="catalogue-test",designMethod="manual"}),200);
        using var summary=JsonDocument.Parse(await owner.GetStringAsync(route+"/summary"));Assert.Equal("manual",summary.RootElement.GetProperty("designMethod").GetString());Assert.Equal(3,summary.RootElement.GetProperty("revisionNumber").GetInt64());
        await AssertCanonicalReceipts(f, 2);
    }
    [Fact]
    public async Task CanonicalHTTP_07_real_session_revocation_rejects_read_write_and_dashboard()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f);
        using var old=h.Client(f.Owner);var route=Requirements(f);
        await Status(old.GetAsync(route),200);
        await using(var c=f.Context())
        {
            var count=await c.Set<UserRecord>().Where(x=>x.Id==f.Owner).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.TokenVersion,2L));
            Assert.Equal(1,count);
        }
        var initial=f.Pending.InputSnapshot.Requirements.Id;
        await Status(old.GetAsync(route),401);
        await Status(old.GetAsync("/api/v1/dashboard/summary"),401);
        await Status(old.PutAsJsonAsync(route,new{expectedRevisionId=initial,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null}),401);
        using var fresh=h.Client(f.Owner,sessionVersion:2);
        using var current=JsonDocument.Parse(await fresh.GetStringAsync(route));
        Assert.Equal(initial,current.RootElement.GetProperty("revisionId").GetGuid());
        Assert.Equal(1L,current.RootElement.GetProperty("revisionNumber").GetInt64());
        await AssertCanonicalReceipts(f, 0);
    }
    [Fact]
    public async Task CanonicalHTTP_08_missing_zero_expired_or_unknown_session_is_denied()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f);
        using var missing=h.Client(f.Owner,sessionVersion:null);using var zero=h.Client(f.Owner,sessionVersion:0);
        using var expired=h.Client(f.Owner,expired:true);using var unknown=h.Client(Guid.NewGuid());
        foreach(var c in new[]{missing,zero,expired,unknown}) await Status(c.GetAsync(Requirements(f)),401);
    }
    [Fact]
    public async Task CanonicalHTTP_09_section_roundtrip_preserves_room_counts_and_rejects_stale_update()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        var spaces=new{expectedRevisionId=first,catalogueVersion="catalogue-test",additionalSpaces=Array.Empty<object>()};
        await Status(other.PutAsJsonAsync(route+"/spaces",spaces),404);
        await Status(owner.PutAsJsonAsync(route+"/spaces",spaces),200);
        await Status(owner.PutAsJsonAsync(route+"/spaces",spaces),409);
        using var after=JsonDocument.Parse(await owner.GetStringAsync(route+"/spaces"));
        var second=after.RootElement.GetProperty("revisionId").GetGuid();
        await Status(owner.PutAsJsonAsync(route+"/relationships",new{expectedRevisionId=second,catalogueVersion="catalogue-test",relationships=Array.Empty<object>()}),200);
        using var summary=JsonDocument.Parse(await owner.GetStringAsync(route+"/summary"));
        Assert.Equal(3L,summary.RootElement.GetProperty("revisionNumber").GetInt64());
        Assert.Equal(1,summary.RootElement.GetProperty("groundFloorRooms")[0].GetProperty("count").GetInt32());
        Assert.Equal(0,summary.RootElement.GetProperty("additionalSpaces").GetArrayLength());
        Assert.Equal(0,summary.RootElement.GetProperty("relationships").GetArrayLength());
        await AssertCanonicalReceipts(f, 2);
    }
    [Fact]
    public async Task CanonicalHTTP_10_invalid_transport_does_not_change_persisted_revision()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f);using var owner=h.Client(f.Owner);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        using(var malformed=new StringContent("{",System.Text.Encoding.UTF8,"application/json")) await Status(owner.PutAsync(route,malformed),400);
        using(var incomplete=new StringContent("{}",System.Text.Encoding.UTF8,"application/json")) await Status(owner.PutAsync(route,incomplete),400);
        using(var text=new StringContent("{}",System.Text.Encoding.UTF8,"text/plain")) await Status(owner.PutAsync(route,text),415);
        using var current=JsonDocument.Parse(await owner.GetStringAsync(route));Assert.Equal(first,current.RootElement.GetProperty("revisionId").GetGuid());
        await AssertCanonicalReceipts(f, 0);
    }
    [Fact]
    public async Task CanonicalHTTP_11_development_document_has_nine_protected_operations_and_typed_bodies()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await StartCanonical(f,documentation:true);using var client=h.Client();
        using var document=JsonDocument.Parse(await client.GetStringAsync(SwaggerConfiguration.DocumentPath));
        var paths=document.RootElement.GetProperty("paths");
        const string root="/api/v1/projects/{id}/requirements";
        var operations=new (string Path,string Verb,bool Body)[]{("/api/v1/dashboard/summary","get",false),(root,"get",false),(root,"put",true),(root+"/spaces","get",false),(root+"/spaces","put",true),(root+"/relationships","get",false),(root+"/relationships","put",true),(root+"/summary","get",false),("/api/v1/projects/{id}/design-method","put",true)};
        foreach(var item in operations)
        {
            var operation=paths.GetProperty(item.Path).GetProperty(item.Verb);
            Assert.Contains(operation.GetProperty("security").EnumerateArray(), x=>x.TryGetProperty("Bearer",out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("200",out _));
            if(item.Body) Assert.True(operation.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/json",out _));
        }
        Assert.DoesNotContain(paths.EnumerateObject(),x=>x.Name.Contains("/_m5-test/",StringComparison.Ordinal));
        Assert.Equal("bearer",document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("scheme").GetString());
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
    [Fact]
    public async Task HTTP_07_real_session_revocation_rejects_read_write_and_dashboard()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);
        using var old=h.Client(f.Owner);var route=Requirements(f);
        await Status(old.GetAsync(route),200);
        await using(var c=f.Context())
        {
            var count=await c.Set<UserRecord>().Where(x=>x.Id==f.Owner).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.TokenVersion,2L));
            Assert.Equal(1,count);
        }
        var initial=f.Pending.InputSnapshot.Requirements.Id;
        await Status(old.GetAsync(route),401);
        await Status(old.GetAsync("/api/v1/dashboard/summary"),401);
        await Status(old.PutAsJsonAsync(route,new{expectedRevisionId=initial,catalogueVersion="catalogue-test",floorCount=1,groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null}),401);
        using var fresh=h.Client(f.Owner,sessionVersion:2);
        using var current=JsonDocument.Parse(await fresh.GetStringAsync(route));
        Assert.Equal(initial,current.RootElement.GetProperty("revisionId").GetGuid());
        Assert.Equal(1L,current.RootElement.GetProperty("revisionNumber").GetInt64());
    }
    [Fact]
    public async Task HTTP_08_missing_zero_expired_or_unknown_session_is_denied()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);
        using var missing=h.Client(f.Owner,sessionVersion:null);using var zero=h.Client(f.Owner,sessionVersion:0);
        using var expired=h.Client(f.Owner,expired:true);using var unknown=h.Client(Guid.NewGuid());
        foreach(var c in new[]{missing,zero,expired,unknown}) await Status(c.GetAsync(Requirements(f)),401);
    }
    [Fact]
    public async Task HTTP_09_section_roundtrip_preserves_room_counts_and_rejects_stale_update()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        var spaces=new{expectedRevisionId=first,catalogueVersion="catalogue-test",additionalSpaces=Array.Empty<object>()};
        await Status(other.PutAsJsonAsync(route+"/spaces",spaces),404);
        await Status(owner.PutAsJsonAsync(route+"/spaces",spaces),200);
        await Status(owner.PutAsJsonAsync(route+"/spaces",spaces),409);
        using var after=JsonDocument.Parse(await owner.GetStringAsync(route+"/spaces"));
        var second=after.RootElement.GetProperty("revisionId").GetGuid();
        await Status(owner.PutAsJsonAsync(route+"/relationships",new{expectedRevisionId=second,catalogueVersion="catalogue-test",relationships=Array.Empty<object>()}),200);
        using var summary=JsonDocument.Parse(await owner.GetStringAsync(route+"/summary"));
        Assert.Equal(3L,summary.RootElement.GetProperty("revisionNumber").GetInt64());
        Assert.Equal(1,summary.RootElement.GetProperty("groundFloorRooms")[0].GetProperty("count").GetInt32());
        Assert.Equal(0,summary.RootElement.GetProperty("additionalSpaces").GetArrayLength());
        Assert.Equal(0,summary.RootElement.GetProperty("relationships").GetArrayLength());
    }
    [Fact]
    public async Task HTTP_10_invalid_transport_does_not_change_persisted_revision()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);
        var route=Requirements(f);var first=f.Pending.InputSnapshot.Requirements.Id;
        using(var malformed=new StringContent("{",System.Text.Encoding.UTF8,"application/json")) await Status(owner.PutAsync(route,malformed),400);
        using(var incomplete=new StringContent("{}",System.Text.Encoding.UTF8,"application/json")) await Status(owner.PutAsync(route,incomplete),400);
        using(var text=new StringContent("{}",System.Text.Encoding.UTF8,"text/plain")) await Status(owner.PutAsync(route,text),415);
        using var current=JsonDocument.Parse(await owner.GetStringAsync(route));Assert.Equal(first,current.RootElement.GetProperty("revisionId").GetGuid());
    }
    [Fact]
    public async Task HTTP_11_development_document_has_nine_protected_operations_and_typed_bodies()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f,documentation:true);using var client=h.Client();
        using var document=JsonDocument.Parse(await client.GetStringAsync(SwaggerConfiguration.DocumentPath));
        var paths=document.RootElement.GetProperty("paths");
        const string root="/api/v1/projects/{id}/requirements";
        var operations=new (string Path,string Verb,bool Body)[]{("/api/v1/dashboard/summary","get",false),(root,"get",false),(root,"put",true),(root+"/spaces","get",false),(root+"/spaces","put",true),(root+"/relationships","get",false),(root+"/relationships","put",true),(root+"/summary","get",false),("/api/v1/projects/{id}/design-method","put",true)};
        foreach(var item in operations)
        {
            var operation=paths.GetProperty(item.Path).GetProperty(item.Verb);
            Assert.Contains(operation.GetProperty("security").EnumerateArray(), x=>x.TryGetProperty("Bearer",out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("200",out _));
            if(item.Body) Assert.True(operation.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/json",out _));
        }
        Assert.DoesNotContain(paths.EnumerateObject(),x=>x.Name.Contains("/_m5-test/",StringComparison.Ordinal));
        Assert.Equal("bearer",document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("scheme").GetString());
    }
    [Fact]
    public async Task HTTP_12_testing_swagger_is_off_and_atomic_registration_fails_outside_testing_or_on_duplicate()
    {
        var development=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development",Args=[]});
        Assert.Throws<InvalidOperationException>(()=>development.Services.AddIsolatedAtomicRequirementsFeature<AtomicRequirements>(development.Environment));
        var testing=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Testing",Args=[]});
        testing.Services.AddIsolatedAtomicRequirementsFeature<AtomicRequirements>(testing.Environment);
        Assert.Throws<InvalidOperationException>(()=>testing.Services.AddIsolatedAtomicRequirementsFeature<AtomicRequirements>(testing.Environment));
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var client=h.Client();
        using var response=await client.GetAsync(SwaggerConfiguration.DocumentPath);
        Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
    }
    private static string ReportRoute(Fixture f)=>TestRoute(f)+$"/reports/{f.Pending.Id}";
    private static string ConsentRoute(Fixture f,ArchitectRequest r)=>TestRoute(f)+$"/architect/{r.Id}";
    private static async Task Supersede(Fixture f,HttpClient owner)
    {
        await Status(owner.PutAsJsonAsync(Requirements(f),new{expectedRevisionId=f.Pending.InputSnapshot.Requirements.Id,catalogueVersion="catalogue-test",floorCount=1,
            groundFloorRooms=new[]{new{roomType="bedroom",count=2}},additionalSpaces=Array.Empty<object>(),relationships=Array.Empty<object>(),designMethod=(string?)null}),200);
    }
    [Fact]
    public async Task HTTP_13_real_pdf_renderer_publish_download_and_duplicate()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=ReportRoute(f);
        await Status(other.PostAsync(route+"/generate",null),404);await Status(owner.PostAsync(route+"/generate",null),201);
        await Status(owner.PostAsync(route+"/generate",null),409);await Status(other.GetAsync(route+"/download"),404);
        using var result=await owner.GetAsync(route+"/download");Assert.Equal(HttpStatusCode.OK,result.StatusCode);Assert.Equal("application/pdf",result.Content.Headers.ContentType?.MediaType);
        var bytes=await result.Content.ReadAsByteArrayAsync();Assert.True(bytes.AsSpan().StartsWith("%PDF-"u8));Assert.True(bytes.Length>1000);
        Assert.Equal(12d,ReportDataBuilder.Build(f.Pending.InputSnapshot).SumRoomAreaSquareMetres);
        await using var c=f.Context();var saved=await f.Report(c).GetAsync(f.Project,f.Pending.Id,default);
        Assert.NotNull(saved);Assert.Equal(ReportStatus.Ready,saved.Status);Assert.NotNull(saved.Artifact);
        Assert.Equal(saved.Artifact.ContentHash,ReportArtifactIntegrity.Hash(bytes));Assert.Equal(f.Pending.InputSnapshot.Plan.GeometryHash,saved.InputSnapshot.Plan.GeometryHash);
        Assert.Equal(f.Pending.InputSnapshot.Requirements.Id,saved.InputSnapshot.Requirements.Id);
        Assert.Single(System.IO.Directory.GetFiles(f.Directory,"*.pdf"));
        using var doc=JsonDocument.Parse(await owner.GetStringAsync(route+"/status"));Assert.Equal("Ready",doc.RootElement.GetProperty("status").GetString());
    }
    [Fact]
    public async Task HTTP_14_missing_and_tampered_private_artifact_never_downloads()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);var route=ReportRoute(f);
        await Status(owner.PostAsync(route+"/generate",null),201);
        var file=Assert.Single(System.IO.Directory.GetFiles(f.Directory,"*.pdf"));var original=await File.ReadAllBytesAsync(file);
        var changed=original.ToArray();changed[^1]^=1;await File.WriteAllBytesAsync(file,changed);await Status(owner.GetAsync(route+"/download"),404);
        File.Delete(file);await Status(owner.GetAsync(route+"/download"),404);
    }
    [Fact]
    public async Task HTTP_15_stale_requirements_never_generate_report()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);var route=ReportRoute(f);
        await Supersede(f,owner);await Status(owner.PostAsync(route+"/generate",null),409);await Status(owner.GetAsync(route+"/status"),404);
        Assert.Equal(0L,await f.CountAsync("report"));Assert.Empty(System.IO.Directory.GetFiles(f.Directory));
    }
    [Fact]
    public async Task HTTP_16_render_failure_persists_failed_without_artifact()
    {
        await using var f=await Fixture.CreateAsync();await using var c=f.Context();var p=f.Pending.InputSnapshot.Plan;
        var repo=f.Report(c);var request=new ReportGenerationRequest(f.Project,f.Pending.Id,p.PlanId,p.RevisionId,f.Pending.InputSnapshot.Confirmation.ConfirmationId,p.GeometryHash);
        var r=await new ReportGenerationCandidate(new FixtureReportBoundary(repo,f.Pending,f.Clock),new FailingReportRenderer()).GenerateAsync(f.Owner,request);
        Assert.Equal(ReportGenerationOutcome.Failed,r);var saved=await repo.GetAsync(f.Project,f.Pending.Id,default);
        Assert.NotNull(saved);Assert.Equal(ReportStatus.Failed,saved.Status);Assert.Null(saved.Artifact);Assert.Equal("REPORT_RENDER_FAILED",saved.FailureCode);
        Assert.Empty(System.IO.Directory.GetFiles(f.Directory));
    }
    [Fact]
    public async Task HTTP_17_explicit_consent_and_exact_selected_recipient_are_required()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=ConsentRoute(f,f.Request)+"/consent";
        await Status(other.PostAsJsonAsync(route,ConsentInput(f.Request)),404);
        await Status(owner.PostAsJsonAsync(route,ConsentInput(f.Request,false)),400);
        await Status(owner.PostAsJsonAsync(route,ConsentInput(f.Request,recipient:Guid.NewGuid())),400);
        await Status(owner.PostAsJsonAsync(route,ConsentInput(f.Request,policy:"wrong-policy")),400);
        await Status(owner.PostAsJsonAsync(route,ConsentInput(f.Request,docs:[Guid.NewGuid()])),400);
        Assert.Equal(0L,await f.CountAsync("architect"));Assert.Equal(1L,await f.VersionAsync());
        await Status(owner.PostAsJsonAsync(route,ConsentInput(f.Request)),201);
        Assert.Equal(1L,await f.CountAsync("architect"));Assert.Equal(2L,await f.VersionAsync());
    }
    [Fact]
    public async Task HTTP_18_owner_status_list_and_withdrawal_preserve_exact_consent()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);var route=ConsentRoute(f,f.Request);
        await Status(owner.PostAsJsonAsync(route+"/consent",ConsentInput(f.Request)),201);
        await Status(other.GetAsync(route+"/status"),404);await Status(other.GetAsync(TestRoute(f)+"/architect"),404);
        using(var list=JsonDocument.Parse(await owner.GetStringAsync(TestRoute(f)+"/architect")))Assert.Equal(1,list.RootElement.GetArrayLength());
        await Status(owner.PostAsync(route+"/withdraw",null),200);await Status(owner.PostAsync(route+"/withdraw",null),409);
        await using var c=f.Context();var repo=f.Architect(c,3);var saved=await repo.GetAsync(f.Project,f.Request.Id,default);
        Assert.NotNull(saved);Assert.Equal(ArchitectRequestStatus.Withdrawn,saved.Status);Assert.Equal(f.Request.Consent.Id,saved.Consent.Id);
        Assert.Equal(f.Request.Consent.DocumentIds.ToArray(),saved.Consent.DocumentIds.ToArray());Assert.False(await repo.IsSelectionCurrentAsync(f.Project,f.Request.Id,f.Request.RecipientId,f.Request.Consent.DocumentIds[0],false,default));
    }
    [Fact]
    public async Task HTTP_19_ready_report_is_not_implicitly_shareable_without_g12()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);
        await Status(owner.PostAsync(ReportRoute(f)+"/generate",null),201);
        await Status(owner.PostAsJsonAsync(ConsentRoute(f,f.ReportRequest)+"/consent",ConsentInput(f.ReportRequest)),503);
        Assert.Equal(0L,await f.CountAsync("architect"));Assert.Equal(1L,await f.VersionAsync());
    }
    [Fact]
    public async Task HTTP_20_revoked_session_cannot_generate_read_or_grant_consent()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var old=h.Client(f.Owner);
        await Status(old.PostAsync(ReportRoute(f)+"/generate",null),201);
        await using(var c=f.Context())Assert.Equal(1,await c.Set<UserRecord>().Where(x=>x.Id==f.Owner).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.TokenVersion,2L)));
        await Status(old.GetAsync(ReportRoute(f)+"/download"),401);await Status(old.GetAsync(ReportRoute(f)+"/status"),401);
        await Status(old.PostAsJsonAsync(ConsentRoute(f,f.Request)+"/consent",ConsentInput(f.Request)),401);
        using var fresh=h.Client(f.Owner,sessionVersion:2);await Status(fresh.GetAsync(ReportRoute(f)+"/status"),200);
        Assert.Equal(0L,await f.CountAsync("architect"));
    }
    [Fact]
    public async Task HTTP_21_superseded_requirements_block_consent_and_no_recipient_delivery_route()
    {
        await using var f=await Fixture.CreateAsync();await using var h=await Start(f);using var owner=h.Client(f.Owner);
        await Supersede(f,owner);await Status(owner.PostAsJsonAsync(ConsentRoute(f,f.Request)+"/consent",ConsentInput(f.Request)),409);
        Assert.Equal(0L,await f.CountAsync("architect"));
        using var response=await owner.GetAsync(ConsentRoute(f,f.Request)+"/deliver");Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
    }
    [Fact]
    public async Task HTTP_22_transaction_scoped_session_check_rejects_stale_principal_before_write()
    {
        await using var f=await Fixture.CreateAsync();await using var c=f.Context();
        Assert.Equal(1,await c.Set<UserRecord>().Where(x=>x.Id==f.Owner).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.TokenVersion,2L)));
        var scope=new ProjectAuthorizationSnapshot(f.Project,f.Owner,new AuthorizationVersion(1));
        var repo=new M5D06ReportRepository(new M5WorkflowStore(c,Runner(c),new VersionedUser(f.Owner,1),scope,true,requireSessionVersion:true),f.Directory,f.Clock);
        var r=await repo.TryCreatePendingAtomicallyAsync(f.Pending,f.Expectation,default);Assert.Equal(ReportWriteStatus.ReportNotFound,r.Status);
        Assert.Equal(0L,await f.CountAsync("report"));
    }
    private sealed class VersionedUser(Guid actor,long version):ICurrentUser
    {
        public bool IsAuthenticated=>true;public Guid? UserId=>actor;public long? SessionVersion=>version;
        public IReadOnlySet<string> Roles{get;}=new HashSet<string>();public Guid GetRequiredUserId()=>actor;
    }
    // These compose real M5 confirmation persistence and existing M3 requirements guard with the
    // isolated HTTP workflow. The seeded plan confirmation, validator and recipient are STILL fixtures.
    // No assertion that M3 final mutation, M2 land, M6 authority or G12 is actually integrated.
    [Fact]
    public async Task JT155_01_confirmed_requirements_guard_pdf_and_consent_workflow()
    {
        await using var f=await Fixture.CreateAsync();
        var req=f.Pending.InputSnapshot.Requirements.Id;
        var confirmation=Guid.NewGuid();
        var scope=new ProjectAuthorizationSnapshot(f.Project,f.Owner,new AuthorizationVersion(1));
        await using(var c=f.Context())
        {
            // Fixture owns a new disposable schema only; never a canonical migration.
            await c.Database.ExecuteSqlRawAsync(M5PersistedConfirmationCandidate.ProposedSchema);
            await using var tx=await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var result=await new M5PersistedConfirmationCandidate(c).ConfirmAsync(scope,1,req,confirmation,default);
            Assert.Equal(M5ConfirmationStatus.Confirmed,result.Status);
            Assert.Equal(confirmation,result.Observation!.ConfirmationId);
            Assert.Equal(req,result.Observation.RequirementsRevisionId);
            Assert.Equal(M3LockedRequirementsHeadStatus.Matches,await new M3LockedRequirementsHeadGuard(c).CheckAsync(f.Project,req,default));
            Assert.Same(tx,c.Database.CurrentTransaction);
            await tx.CommitAsync();
        }
        await using(var c=f.Context())
        {
            await using var tx=await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var result=await new M5PersistedConfirmationCandidate(c).ReadAsync(scope,1,req,default);
            Assert.Equal(M5ConfirmationStatus.Confirmed,result.Status);
            Assert.Equal(confirmation,result.Observation!.ConfirmationId);
            await tx.CommitAsync();
        }
        await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        using(var dash=JsonDocument.Parse(await owner.GetStringAsync("/api/v1/dashboard/summary")))Assert.Equal(1,dash.RootElement.GetProperty("totalProjects").GetInt32());
        using(var saved=JsonDocument.Parse(await owner.GetStringAsync(Requirements(f))))Assert.Equal(req,saved.RootElement.GetProperty("revisionId").GetGuid());
        // Missing external readiness still fails closed. The next PDF route is the explicit fixture route,
        // not a successful authoritative readiness workflow or a public production endpoint.
        await Status(owner.GetAsync(TestRoute(f)+"/readiness"),503);
        await Status(other.PostAsync(ReportRoute(f)+"/generate",null),404);
        await Status(owner.PostAsync(ReportRoute(f)+"/generate",null),201);
        using(var response=await owner.GetAsync(ReportRoute(f)+"/download"))
        {
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            var bytes=await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.AsSpan().StartsWith("%PDF-"u8));
            await using var c=f.Context();var report=await f.Report(c).GetAsync(f.Project,f.Pending.Id,default);
            Assert.NotNull(report);Assert.NotNull(report.Artifact);Assert.Equal(req,report.InputSnapshot.Requirements.Id);
            Assert.Equal(report.Artifact.ContentHash,ReportArtifactIntegrity.Hash(bytes));
        }
        await Status(owner.PostAsJsonAsync(ConsentRoute(f,f.ReportRequest)+"/consent",ConsentInput(f.ReportRequest)),503);
        var consent=ConsentRoute(f,f.Request);
        await Status(owner.PostAsJsonAsync(consent+"/consent",ConsentInput(f.Request)),201);
        await Status(other.GetAsync(consent+"/status"),404);
        await Status(owner.PostAsync(consent+"/withdraw",null),200);
        Assert.Equal(3L,await f.VersionAsync());
        await using(var c=f.Context())Assert.False(await f.Architect(c,3).IsSelectionCurrentAsync(f.Project,f.Request.Id,f.Request.RecipientId,f.Request.Consent.DocumentIds[0],false,default));
        await Supersede(f,owner);
        var afterVersion=await f.VersionAsync();
        await using(var c=f.Context())
        {
            await using var tx=await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var currentScope=new ProjectAuthorizationSnapshot(f.Project,f.Owner,new AuthorizationVersion(afterVersion));
            var old=await new M5PersistedConfirmationCandidate(c).ReadAsync(currentScope,1,req,default);
            Assert.Equal(M5ConfirmationStatus.Stale,old.Status);Assert.Null(old.Observation);
            Assert.Equal(M3LockedRequirementsHeadStatus.Stale,await new M3LockedRequirementsHeadGuard(c).CheckAsync(f.Project,req,default));
            await tx.CommitAsync();
        }
    }
    [Fact]
    public async Task JT155_02_rollback_confirmation_and_missing_authority_never_certify_readiness()
    {
        await using var f=await Fixture.CreateAsync();var req=f.Pending.InputSnapshot.Requirements.Id;
        var scope=new ProjectAuthorizationSnapshot(f.Project,f.Owner,new AuthorizationVersion(1));
        await using(var c=f.Context())
        {
            await c.Database.ExecuteSqlRawAsync(M5PersistedConfirmationCandidate.ProposedSchema);
            await using var tx=await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var r=await new M5PersistedConfirmationCandidate(c).ConfirmAsync(scope,1,req,Guid.NewGuid(),default);
            Assert.Equal(M5ConfirmationStatus.Confirmed,r.Status);await tx.RollbackAsync();
        }
        await using(var c=f.Context())
        {
            await using var tx=await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var r=await new M5PersistedConfirmationCandidate(c).ReadAsync(scope,1,req,default);
            Assert.Equal(M5ConfirmationStatus.Missing,r.Status);Assert.Null(r.Observation);await tx.CommitAsync();
        }
        await using var h=await Start(f);using var owner=h.Client(f.Owner);using var other=h.Client(f.Other);
        await Status(owner.GetAsync(TestRoute(f)+"/readiness"),503);
        await Status(other.GetAsync(TestRoute(f)+"/readiness"),404);
        Assert.Equal(0L,await f.CountAsync("report"));Assert.Equal(0L,await f.CountAsync("architect"));
        Assert.Empty(System.IO.Directory.GetFiles(f.Directory));
    }
    private sealed class Fixture(DisposableMySqlDatabase db,string directory):IAsyncDisposable
    {
        public string Directory=>directory; public Guid Project {get;}=Guid.NewGuid(); public Guid Owner {get;}=Guid.NewGuid(); public Guid Other {get;}=Guid.NewGuid();
        public Report Pending {get;private set;}=null!; public ArchitectRequest Request {get;private set;}=null!; public ArchitectRequest ReportRequest {get;private set;}=null!;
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
            var land=Guid.NewGuid();var validation=Guid.NewGuid();
            var pts=new CoordinatePointDto[]{new(){X=0,Y=0},new(){X=4,Y=0},new(){X=4,Y=3},new(){X=0,Y=3}};
            var walls=Enumerable.Range(0,4).Select(i=>new WallDto{Id=Guid.NewGuid(),Start=pts[i],End=pts[(i+1)%4],Thickness=0.2}).ToArray();
            var room=new RoomDto{Id=Guid.NewGuid(),Name="Synthetic bedroom",Type="bedroom",Polygon=pts.Append(pts[0]).ToArray(),WallIds=walls.Select(w=>w.Id).ToArray()};
            var json=JsonSerializer.Serialize(new PlanGeometryDto{SchemaVersion=GeometrySchemaInfo.DraftVersion,ProjectId=Project,PlanId=plan.PlanId,LandRevisionId=land,RequirementsRevisionId=req.Id,
                CoordinateSystem=new CoordinateSystemDto{Type="localCartesian",Unit="m",Origin=new(){X=0,Y=0},XDirection="right",YDirection="up"},
                Floors=[new FloorDto{Id=Guid.NewGuid(),Level=0,Rooms=[room],Walls=walls,Openings=[]}]});
            var hash=PlanRevisionService.ComputeGeometryHash(json);
            var pr=new PlanRevisionRecord{ProjectId=Project,PlanId=plan.PlanId,RevisionId=Guid.NewGuid(),VersionNumber=1,GeometrySchemaVersion=GeometrySchemaInfo.DraftVersion,GeometryJson=json,GeometryHash=hash,LandRevisionId=land,RequirementsRevisionId=req.Id,CreatedBy=Owner,CreatedAtUtc=Now,ValidationId=validation,ValidatorVersion="test-v1",ValidationGeometryHash=hash,GeometryValid=true,RequirementsMatch=true,RegulatoryEvidenceStatus="VERIFIED",HasBlockingIssues=false,ValidatedAtUtc=Now};
            c.Add(pr);await c.SaveChangesAsync();plan.HeadRevisionId=pr.RevisionId;await c.SaveChangesAsync();
            var ps=new ReportPlanSnapshot(Project,plan.PlanId,pr.RevisionId,1,pr.GeometrySchemaVersion,json,hash,land,req.Id,Owner,Now,new ReportValidationSnapshot(validation,"test-v1",hash,true,true,"VERIFIED",false,Now));
            var confirmation=new ReportConfirmationSnapshot(Guid.NewGuid(),Project,plan.PlanId,pr.RevisionId,hash,validation,Owner,Now,true);
            Pending=BuildMind.Domain.Entities.Report.CreatePending(Guid.NewGuid(),Project,Owner,Now,new ReportSnapshot("synthetic-v1",Now,req,ps,confirmation,new ReportDisclaimer("test-v1","Synthetic test only")));
            Request=ArchitectRequest.CreatePending(new ShareConsent(Guid.NewGuid(),Guid.NewGuid(),Project,Owner,Guid.NewGuid(),null,[Guid.NewGuid()],"synthetic-policy",Now,true),Now);
            ReportRequest=ArchitectRequest.CreatePending(new ShareConsent(Guid.NewGuid(),Guid.NewGuid(),Project,Owner,Request.RecipientId,Pending.Id,[],"synthetic-policy",Now,true),Now);
            await Grant("report",Pending.Id,M5Payload.Hash(M5ReportCodec.Encode(Pending)));await Grant("architect",Request.Id,M5Payload.Hash(M5D07ArchitectRepository.Encode(Request)));
            await Grant("architect",ReportRequest.Id,M5Payload.Hash(M5D07ArchitectRepository.Encode(ReportRequest)));
            async Task Grant(string feature,Guid item,string fingerprint)
            { await c.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO m5_isolated_authority_fixture (feature_key,item_key,project_key,actor_key,auth_version,proposal_hash,source_key,expiry_ticks)
                VALUES ({feature},{M5WorkflowStore.Key(item)},{M5WorkflowStore.Key(Project)},{M5WorkflowStore.Key(Owner)},1,{fingerprint},{M5WorkflowStore.Key(req.Id)},{Now.AddHours(1).UtcTicks})
                """); }
        }
        public async ValueTask DisposeAsync(){try{await db.DisposeAsync();}finally{if(System.IO.Directory.Exists(directory))System.IO.Directory.Delete(directory,true);}}
    }
}
