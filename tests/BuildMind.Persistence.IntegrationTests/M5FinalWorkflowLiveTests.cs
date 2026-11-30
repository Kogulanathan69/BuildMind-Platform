using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using BuildMind.Infrastructure.Persistence.Records.Planning;
using BuildMind.Infrastructure.Persistence.Repositories.Planning;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Captain;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BuildMind.Persistence.IntegrationTests;

public sealed partial class M5CanonicalConfirmationMySqlTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BackgroundAuthority_RejectsRevocationOrSessionChange_AtClaimOrPublish(bool afterClaim, bool sessionRevoked)
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        var confirmation = await Confirm(db, f);
        var actor = f.Scope.ActorId;
        var project = f.Scope.ProjectId;
        var land = PlanningStoresLiveTests.Land(project, actor, 1);
        await using (var c = Context(db))
        {
            var tx = new TransactionRunner(new DbContextTransactionSource(c));
            Assert.Equal(ProtectedWriteStatus.Written, await new MySqlLandRevisionStore(c, tx).TryAppendAsync(land, null, 1, default));
        }
        var job = new GenerationJob(Guid.NewGuid(), project, actor, "m5-worker-" + Guid.NewGuid().ToString("N"), land.Id,
            f.Revision.Id, GenerationJobStatus.Queued, null, null, null, PlanningSchemas.EvidenceModeSynthetic, 1, DateTimeOffset.UtcNow, null, []);
        await using var worker = Context(db);
        var transactions = new TransactionRunner(new DbContextTransactionSource(worker));
        var user = new TestUser(actor);
        var authority = new M5RuntimeAuthority(worker, transactions, new ProjectAuthorizationReader(worker), user, new RuntimeTestCatalogue());
        var jobs = new MySqlGenerationJobStore(worker, transactions, user, authority);
        Assert.Equal(ProtectedWriteStatus.Written, await jobs.TryStartAsync(job, 1, default));
        if (afterClaim)
        {
            Assert.Equal(ProtectedWriteStatus.Written, await jobs.TryMarkRunningAsync(project, job.Id, actor, 1, default));
            job = job with { Status = GenerationJobStatus.Running };
        }
        if (sessionRevoked)
        {
            await using var c = Context(db);
            Assert.Equal(1, await c.Set<UserRecord>().Where(u => u.Id == actor).ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenVersion, 2L)));
        }
        else
        {
            Assert.Equal(M5ConfirmationStatus.Revoked, (await Act(db, r => r.RevokeAsync(f.Scope, 1, f.Revision.Id, confirmation, Guid.NewGuid(), default), default)).Status);
        }
        var rejected = afterClaim
            ? await jobs.TryCompleteAsync(job with { Status = GenerationJobStatus.Succeeded, Outcome = "SUCCESS", CompletedAtUtc = DateTimeOffset.UtcNow }, [], 1, default)
            : await jobs.TryMarkRunningAsync(project, job.Id, actor, 1, default);
        Assert.NotEqual(ProtectedWriteStatus.Written, rejected);
        Assert.True(await jobs.TryAbandonAsync(job, DateTimeOffset.UtcNow, default));
        Assert.False(await jobs.TryAbandonAsync(job, DateTimeOffset.UtcNow, default));
        Assert.Equal(GenerationJobStatus.Failed, (await jobs.GetAsync(project, job.Id, default))!.Status);
        Assert.Empty(await jobs.GetCandidatesAsync(project, job.Id, default));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DurableAuthority_RejectsRevocationOrSessionChange_BeforeComputeOrPublish(bool afterAuthorization, bool sessionRevoked)
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        var confirmation = await Confirm(db, f);
        var actor = f.Scope.ActorId;
        var project = f.Scope.ProjectId;
        var land = PlanningStoresLiveTests.Land(project, actor, 1);
        await using (var c = Context(db))
        {
            var tx = new TransactionRunner(new DbContextTransactionSource(c));
            Assert.Equal(ProtectedWriteStatus.Written, await new MySqlLandRevisionStore(c, tx).TryAppendAsync(land, null, 1, default));
        }
        var id = Guid.NewGuid();
        var input = new GenerationInputDto
        {
            SchemaVersion = GenerationSchemas.Input, ProjectId = project, LandRevisionId = land.Id,
            RequirementsRevisionId = f.Revision.Id, Land = land.Land,
            RoomProgram = new RoomProgramDto { Level = 0, CatalogueVersion = GenerationSchemas.RoomCatalogue, Rooms = [] },
            AdjacencyPreferences = [], RegulatoryEvidence = new RegulatoryEvidenceDto
            { Status = RegulatoryEvidenceStatuses.Reviewed, RuleSetVersion = "synthetic-v1", Constraints = [], Gaps = [] }, Seed = 1,
        };
        var item = new GenerationWorkItem(project, id, actor, 1, input, true, SessionVersion: 1);
        var job = new GenerationJob(id, project, actor, "m5-durable-" + Guid.NewGuid().ToString("N"), land.Id,
            f.Revision.Id, GenerationJobStatus.Queued, null, null, null, PlanningSchemas.EvidenceModeSynthetic, 1,
            DateTimeOffset.UtcNow, null, [], null, JsonSerializer.Serialize(item, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        await using var worker = Context(db);
        var txs = new TransactionRunner(new DbContextTransactionSource(worker));
        var user = new TestUser(actor);
        var authority = new M5RuntimeAuthority(worker, txs, new ProjectAuthorizationReader(worker), user, new RuntimeTestCatalogue());
        var jobs = new MySqlGenerationJobStore(worker, txs, user, authority);
        Assert.Equal(ProtectedWriteStatus.Written, await jobs.TryStartAsync(job, 1, default));
        var claimed = await jobs.ClaimNextQueuedAsync("m5-worker-a", DateTimeOffset.UtcNow, default);
        Assert.NotNull(claimed);
        Assert.Equal(id, claimed!.JobId);
        Assert.Equal(1L, claimed.SessionVersion);
        await using (var other = Context(db))
        {
            var otherStore = new MySqlGenerationJobStore(other, new TransactionRunner(new DbContextTransactionSource(other)));
            Assert.Null(await otherStore.ClaimNextQueuedAsync("m5-worker-b", DateTimeOffset.UtcNow, default));
        }
        job = (await jobs.GetAsync(project, id, default))!;
        Assert.Equal(GenerationJobStatus.Running, job.Status);
        if (afterAuthorization)
            Assert.Equal(ProtectedWriteStatus.Written, await jobs.TryAuthorizeClaimedAsync(job, 1, default));
        if (sessionRevoked)
        {
            await using var c = Context(db);
            Assert.Equal(1, await c.Set<UserRecord>().Where(u => u.Id == actor).ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenVersion, 2L)));
        }
        else
            Assert.Equal(M5ConfirmationStatus.Revoked, (await Act(db, r => r.RevokeAsync(f.Scope, 1, f.Revision.Id, confirmation, Guid.NewGuid(), default), default)).Status);
        var rejected = afterAuthorization
            ? await jobs.TryCompleteAsync(job with { Status = GenerationJobStatus.Succeeded, Outcome = "SUCCESS", CompletedAtUtc = DateTimeOffset.UtcNow }, [], 1, default)
            : await jobs.TryAuthorizeClaimedAsync(job, 1, default);
        Assert.NotEqual(ProtectedWriteStatus.Written, rejected);
        Assert.True(await jobs.TryAbandonAsync(job, DateTimeOffset.UtcNow, default));
        Assert.False(await jobs.TryAbandonAsync(job, DateTimeOffset.UtcNow, default));
        Assert.Equal(GenerationJobStatus.Failed, (await jobs.GetAsync(project, id, default))!.Status);
        Assert.Empty(await jobs.GetCandidatesAsync(project, id, default));
    }

    // Actual Program, Kestrel, registration/login JWT, real database and Python over loopback.
    // Only the architect directory/role is seeded as a synthetic fixture, not the customer's workflow.
    [Fact]
    public async Task FinalWorkflow_RealHost_AsyncGeneration_Report_ArchitectConsent_Withdrawal()
    {
        var pythonUrl = Environment.GetEnvironmentVariable("BUILDMIND_TEST_EXACT_PYTHON_URL")
            ?? throw new InvalidOperationException("Real Python URL required");
        var pythonToken = Environment.GetEnvironmentVariable("BUILDMIND_TEST_EXACT_PYTHON_TOKEN")
            ?? throw new InvalidOperationException("Real Python token required");
        Assert.True(Uri.TryCreate(pythonUrl, UriKind.Absolute, out var py) && py.Scheme == "http" && py.IsLoopback && py.UserInfo.Length == 0);
        Assert.False(string.IsNullOrWhiteSpace(pythonToken));
        await using var db = await CaptainLiveSupport.SchemaAsync();
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "BuildMind.sln"))) repo = repo.Parent;
        Assert.NotNull(repo);
        var apiRoot = Path.Combine(repo.FullName, "src", "BuildMind.API");
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var dll = Path.Combine(apiRoot, "bin", configuration, "net10.0", "BuildMind.API.dll");
        Assert.True(File.Exists(dll), "API build output missing");
        var samples = Path.Combine(repo.FullName, "docs", "captain-development", "samples");
        var storage = Path.Combine(Path.GetTempPath(), "bm-m5-workflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storage);
        var surveyDir = Directory.CreateDirectory(Path.Combine(storage, "surveys")).FullName;
        var reportDir = Directory.CreateDirectory(Path.Combine(storage, "reports")).FullName;
        int port;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var url = $"http://127.0.0.1:{port}";
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = apiRoot, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add(dll);
        // Never inherit a real deployment target or external email/LLM credentials into this synthetic host.
        foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase)
            || k.Contains("__", StringComparison.Ordinal)).ToArray()) psi.Environment.Remove(key);
        var settings = new Dictionary<string,string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development", ["ASPNETCORE_URLS"] = url,
            ["Database__Enabled"] = "true", ["ConnectionStrings__BuildMind"] = db.ConnectionString,
            ["Authentication__Enabled"] = "true", ["Authentication__RefreshTokens__Enabled"] = "true",
            ["Authentication__PasswordRecovery__Enabled"] = "false", ["Jwt__Issuer"] = "m5-workflow-test",
            ["Jwt__Audience"] = "m5-workflow-api", ["Jwt__SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["CaptainIntegration__Enabled"] = "true", ["M5__RuntimeAuthority__Enabled"] = "true",
            ["CaptainIntegration__RequirementCatalogueFile"] = Path.Combine(samples,"requirement-catalogue.synthetic.json"),
            ["CaptainIntegration__GenerationPolicyFile"] = Path.Combine(samples,"generation-policy.synthetic.json"),
            ["CaptainIntegration__SurveyStorageDirectory"] = surveyDir, ["CaptainIntegration__ReportStorageDirectory"] = reportDir,
            ["CaptainIntegration__SharingPolicyVersion"] = "m5-synthetic-sharing-v1",
            ["CaptainIntegration__SurveyWorker__Enabled"] = "false", ["CaptainIntegration__Email__SmtpHost"] = "",
            ["CaptainIntegration__AdminBootstrap__Email"] = "", ["CaptainIntegration__AiEdit__Provider"] = "rule-based-local",
            ["Services__Python__Enabled"] = "true",
            ["Services__Python__BaseUrl"] = pythonUrl, ["Services__Python__AuthToken"] = pythonToken,
            ["Services__Python__TimeoutSeconds"] = "60", ["Services__Rag__Enabled"] = "false",
            ["Regulations__Retrieval__Enabled"] = "false", ["Logging__LogLevel__Default"] = "Warning",
        };
        foreach (var entry in settings) psi.Environment[entry.Key] = entry.Value;
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("API child process failed to start");
        process.OutputDataReceived += (_,_) => { }; process.ErrorDataReceived += (_,_) => { };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct = timeout.Token;
        using var anonymous = Client(); using var owner = Client(); using var outsider = Client(); using var architect = Client();
        try
        {
            var ready = false;
            for (var i = 0; i < 90 && !process.HasExited; i++)
            {
                try { using var health = await anonymous.GetAsync("/health", ct); if (health.IsSuccessStatusCode) { ready = true; break; } }
                catch (HttpRequestException) { }
                await Task.Delay(1000, ct);
            }
            Assert.True(ready, "Local API did not start; production gates were not bypassed");
            using (var doc = JsonDocument.Parse(await anonymous.GetStringAsync("/swagger/v1/swagger.json", ct)))
            {
                var paths = doc.RootElement.GetProperty("paths");
                foreach (var route in new[] { "/api/v1/projects/{projectId}/generation-jobs", "/api/v1/projects/{projectId}/requirements/authority",
                    "/api/v1/projects/{projectId}/reports", "/api/v1/projects/{projectId}/architect-requests",
                    "/api/v1/architect/requests/{requestId}/report" }) Assert.True(paths.TryGetProperty(route, out _), route);
            }
            await Register(owner); await Register(outsider); var architectEmail = await Register(architect);
            Guid recipient = Guid.NewGuid();
            await using (var seed = Context(db))
            {
                var architectId = await seed.Set<UserRecord>().Where(x => x.NormalizedEmail == architectEmail.ToUpperInvariant()).Select(x => x.Id).SingleAsync(ct);
                seed.Add(new PrincipalRoleRecord { Id = Guid.NewGuid(), UserId = architectId, Role = PrincipalRoles.Architect, IsActive = true, GrantedAtUtc = DateTimeOffset.UtcNow });
                seed.Add(new ArchitectProfileRecord { RecipientId = recipient, UserId = architectId, DisplayName = "Synthetic architect",
                    VerificationStatus = ArchitectVerification.Verified, VerificationReference = "SYNTHETIC TEST ONLY", IsListed = true,
                    AcceptingRequests = true, RowVersion = 1, CreatedAtUtc = DateTimeOffset.UtcNow });
                await seed.SaveChangesAsync(ct);
            }
            var project = await Json(owner, HttpMethod.Post, "/api/v1/projects", 201, new { name = "M5 synthetic journey", projectType = "Residential" });
            var pid = project.GetProperty("id").GetGuid(); var p = $"/api/v1/projects/{pid}";
            await Expect(outsider, HttpMethod.Get, p, 404);
            var req = await Json(owner, HttpMethod.Put, p + "/requirements", 200, new { expectedRevisionId = (Guid?)null,
                catalogueVersion = "synthetic-fixture-v1", floorCount = 1, groundFloorRooms = new[] {
                    new { roomType = "bedroom", count = 2 }, new { roomType = "livingRoom", count = 1 },
                    new { roomType = "kitchen", count = 1 }, new { roomType = "bathroom", count = 1 } },
                additionalSpaces = Array.Empty<object>(), relationships = Array.Empty<object>(), designMethod = "AI_GENERATED" }, Guid.NewGuid());
            var rev = req.GetProperty("revisionId").GetGuid();
            var land = await Json(owner, HttpMethod.Put, p + "/land", 201, new { expectedCurrentLandRevisionId = (Guid?)null,
                exterior = new[] { new { x=0,y=0 },new { x=14,y=0 },new { x=14,y=12 },new { x=0,y=12 } } });
            var landId = land.GetProperty("landRevisionId").GetGuid();
            var authority = p + $"/requirements/authority/{rev}";
            var generation = p + "/generation-jobs?async=true";
            object Command() => new { idempotencyKey = "m5-" + Guid.NewGuid().ToString("N"), expectedLandRevisionId = landId, expectedRequirementsRevisionId = rev, seed = 7 };
            await Expect(owner, HttpMethod.Post, generation, 409, Command());
            var confirmationId = Guid.NewGuid();
            var confirmedReq = await Json(owner, HttpMethod.Post, authority + "/confirm", 200, new { confirmationId, explicitConfirmation = true });
            Assert.Equal("Ready", confirmedReq.GetProperty("readinessStatus").GetString());
            var job = await Json(owner, HttpMethod.Post, generation, 202, Command());
            var jobId = job.GetProperty("jobId").GetGuid();
            var jobPath = p + $"/generation-jobs/{jobId}";
            for (var i = 0; i < 90; i++)
            {
                job = await Json(owner, HttpMethod.Get, jobPath, 200);
                var status = job.GetProperty("status").GetString();
                if (status is "Succeeded" or "Failed") break;
                await Task.Delay(1000, ct);
            }
            Assert.Equal("Succeeded", job.GetProperty("status").GetString());
            await using (var persisted = Context(db))
            {
                var row = await persisted.Set<GenerationJobRecord>().AsNoTracking().SingleAsync(x => x.Id == jobId, ct);
                Assert.False(string.IsNullOrWhiteSpace(row.ClaimedByInstance));
                Assert.NotNull(row.ClaimedAtUtc);
                Assert.False(string.IsNullOrWhiteSpace(row.QueuedWorkJson));
                var durable = JsonSerializer.Deserialize<GenerationWorkItem>(row.QueuedWorkJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                Assert.NotNull(durable);
                Assert.True(durable!.SessionVersion is > 0);
            }
            var candidates = job.GetProperty("candidates"); Assert.Equal(3, candidates.GetArrayLength());
            Assert.Equal(3, candidates.EnumerateArray().Select(x => x.GetProperty("geometryHash").GetString()).Distinct().Count());
            await Expect(outsider, HttpMethod.Get, jobPath, 404);
            var candidateId = candidates[0].GetProperty("candidateId").GetGuid();
            var plan = await Json(owner, HttpMethod.Post, jobPath + $"/candidates/{candidateId}/save", 201, new { changeSummary = "Synthetic selected candidate" });
            var planId = plan.GetProperty("planId").GetGuid(); var planRev = plan.GetProperty("revisionId").GetGuid();
            var hash = plan.GetProperty("geometryHash").GetString();
            var planConfirm = await Json(owner, HttpMethod.Post, p + $"/plans/{planId}/confirmation", 201,
                new { revisionId = planRev, expectedGeometryHash = hash, acknowledgedWarnings = true });
            var finalId = planConfirm.GetProperty("confirmationId").GetGuid();
            var reportId = Guid.NewGuid(); var reportPath = p + $"/reports/{reportId}";
            var report = await Json(owner, HttpMethod.Post, p + "/reports", 201,
                new { planId, planRevisionId = planRev, confirmationId = finalId, geometryHash = hash, reportId });
            Assert.Equal("Ready", report.GetProperty("status").GetString());
            var pdf = await Pdf(owner, reportPath + "/download");
            await Expect(outsider, HttpMethod.Get, reportPath + "/download", 404);
            await Expect(anonymous, HttpMethod.Get, reportPath + "/download", 401);
            var requests = p + "/architect-requests";
            object Share(bool consent) => new { recipientId = recipient, reportId, documentIds = Array.Empty<Guid>(), explicitConsent = consent, acknowledgedPolicyVersion = "m5-synthetic-sharing-v1" };
            await Expect(owner, HttpMethod.Post, requests, 422, Share(false));
            await Expect(outsider, HttpMethod.Post, requests, 404, Share(true));
            var shared = await Json(owner, HttpMethod.Post, requests, 201, Share(true));
            var requestId = shared.GetProperty("requestId").GetGuid();
            var recipientPath = $"/api/v1/architect/requests/{requestId}/report";
            Assert.Equal(pdf, await Pdf(architect, recipientPath));
            await Expect(outsider, HttpMethod.Get, recipientPath, 403);
            var withdrawn = await Json(owner, HttpMethod.Post, requests + $"/{requestId}/withdraw", 200, new { expectedStateVersion = shared.GetProperty("stateVersion").GetInt64() });
            Assert.Equal("Withdrawn", withdrawn.GetProperty("status").GetString());
            await Expect(architect, HttpMethod.Get, recipientPath, 404);
            await Expect(owner, HttpMethod.Post, requests + $"/{requestId}/withdraw", 409, new { expectedStateVersion = 1 });
            await Expect(owner, HttpMethod.Post, authority + "/revoke", 200, new { confirmationId, operationId = Guid.NewGuid() });
            await Expect(owner, HttpMethod.Post, generation, 409, Command());
            // Historical owner PDF is not silently destroyed by consent withdrawal.
            Assert.Equal(pdf, await Pdf(owner, reportPath + "/download"));
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            Directory.Delete(storage, recursive: true);
        }
        HttpClient Client() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(90) };
        async Task<string> Register(HttpClient client)
        {
            var email = $"m5-{Guid.NewGuid():N}@example.invalid";
            var password = "Synthetic-" + Guid.NewGuid().ToString("N") + "9a!";
            using var register = await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password }, ct);
            Assert.True((int)register.StatusCode is 200 or 201, $"Register HTTP {(int)register.StatusCode}");
            var login = await Json(client, HttpMethod.Post, "/api/v1/auth/login", 200, new { email, password });
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());
            return email;
        }
        async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, object? body = null, Guid? op = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body);
            if (op is { } id) request.Headers.Add("Idempotency-Key", id.ToString("D"));
            return await client.SendAsync(request, ct);
        }
        async Task Expect(HttpClient client, HttpMethod method, string path, int expected, object? body = null)
        {
            using var response = await Send(client, method, path, body);
            Assert.True((int)response.StatusCode == expected, $"{method} {path}: expected {expected}, actual {(int)response.StatusCode}");
        }
        async Task<JsonElement> Json(HttpClient client, HttpMethod method, string path, int expected, object? body = null, Guid? op = null)
        {
            using var response = await Send(client, method, path, body, op);
            Assert.True((int)response.StatusCode == expected, $"{method} {path}: expected {expected}, actual {(int)response.StatusCode}");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)); return doc.RootElement.Clone();
        }
        async Task<byte[]> Pdf(HttpClient client, string path)
        {
            using var response = await client.GetAsync(path, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            Assert.True(bytes.AsSpan().StartsWith("%PDF-"u8)); return bytes;
        }
    }
}
