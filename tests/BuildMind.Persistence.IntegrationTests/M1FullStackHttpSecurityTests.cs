using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BuildMind.Application.Features.Auth.DTOs;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M1FullStackHttpSecurityTests
{
    private const string Password = "synthetic-test-password-2026";
    private const string OwnerEmail = "owner@example.invalid";
    private const string Profile = "/api/v1/profile";
    private const string Projects = "/api/v1/projects";

    [Fact]
    public async Task Register_login_profile_and_projects_enforce_owner_scope()
    {
        await using var database = await CreateDisposableDatabaseAsync();
        await ApplySchemaAsync(database);
        await using var host = await ApiProcess.StartAsync(database, refreshEnabled: false);
        using var owner = host.CreateClient();
        using var outsider = host.CreateClient();
        var ownerSession = await RegisterAndLoginAsync(owner, OwnerEmail);
        var outsiderSession = await RegisterAndLoginAsync(outsider, "outsider@example.invalid");

        await AssertGetAsync(owner, Profile, HttpStatusCode.Unauthorized);
        var token = ownerSession.AccessToken;
        var signatureStart = token.LastIndexOf('.') + 1;
        Assert.InRange(signatureStart, 1, token.Length - 1);
        var forged = token[..signatureStart] + (token[signatureStart] == 'A' ? 'B' : 'A') + token[(signatureStart + 1)..];
        Authorize(owner, forged);
        await AssertGetAsync(owner, Profile, HttpStatusCode.Unauthorized);
        Authorize(owner, ownerSession.AccessToken);
        Authorize(outsider, outsiderSession.AccessToken);

        using var updated = await owner.PutAsJsonAsync(Profile, new { fullName = "Synthetic Owner" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var profile = await owner.GetFromJsonAsync<JsonElement>(Profile);
        Assert.Equal(ownerSession.User.Id, profile.GetProperty("id").GetGuid());
        Assert.Equal("Synthetic Owner", profile.GetProperty("fullName").GetString());

        using var created = await owner.PostAsJsonAsync(Projects, new { name = "Synthetic house", projectType = "Residential" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var project = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = project.GetProperty("id").GetGuid();
        var route = $"{Projects}/{id}";
        var revision = project.GetProperty("revision").GetInt64();
        Assert.Equal(route, created.Headers.Location?.OriginalString);
        var owned = await owner.GetFromJsonAsync<JsonElement[]>(Projects);
        Assert.Equal(id, Assert.Single(owned!).GetProperty("id").GetGuid());
        await AssertGetAsync(owner, route, HttpStatusCode.OK);

        using var patch = await owner.PatchAsJsonAsync(route, new { name = "Updated house", revision });
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        var patched = await patch.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(revision + 1, patched.GetProperty("revision").GetInt64());
        using var stale = await owner.PatchAsJsonAsync(route, new { name = "Stale write", revision });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        Assert.Empty((await outsider.GetFromJsonAsync<JsonElement[]>(Projects))!);
        await AssertGetAsync(outsider, route, HttpStatusCode.NotFound);
        using var denied = await outsider.PatchAsJsonAsync(route, new { name = "Denied write", revision = revision + 1 });
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var final = await owner.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal("Updated house", final.GetProperty("name").GetString());
        Assert.Equal(revision + 1, final.GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Refresh_replay_persists_revocation_and_rejects_previously_valid_jwts()
    {
        await using var database = await CreateDisposableDatabaseAsync();
        await ApplySchemaAsync(database);
        await using var host = await ApiProcess.StartAsync(database, refreshEnabled: true);
        using var anonymous = host.CreateClient();
        using var protectedClient = host.CreateClient();
        var original = await RegisterAndLoginAsync(anonymous, OwnerEmail);
        Assert.True(RefreshTokenCodec.IsWellFormed(original.RefreshToken));

        using var rotation = await RefreshAsync(anonymous, original.RefreshToken!);
        Assert.Equal(HttpStatusCode.OK, rotation.StatusCode);
        var replacement = (await rotation.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.True(RefreshTokenCodec.IsWellFormed(replacement.RefreshToken));
        Assert.False(string.Equals(original.RefreshToken, replacement.RefreshToken, StringComparison.Ordinal));
        foreach (var session in new[] { original, replacement })
        {
            Authorize(protectedClient, session.AccessToken);
            await AssertGetAsync(protectedClient, Profile, HttpStatusCode.OK);
        }

        var originalHash = RefreshTokenCodec.Hash(original.RefreshToken!);
        var replacementHash = RefreshTokenCodec.Hash(replacement.RefreshToken!);
        var userId = original.User.Id;
        long previousVersion;
        Guid familyId;
        await using (var before = BuildMindMigrationTests.CreateContext(database.ConnectionString))
        {
            previousVersion = await ReadTokenVersionAsync(before, userId);
            var rows = await ReadRefreshRowsAsync(before, userId);
            Assert.Equal(2, rows.Count);
            var consumed = Assert.Single(rows, row => row.TokenHash == originalHash);
            var active = Assert.Single(rows, row => row.TokenHash == replacementHash);
            familyId = consumed.FamilyId;
            Assert.NotNull(consumed.ConsumedAtUtc);
            Assert.Equal(active.Id, consumed.ReplacedByTokenId);
            Assert.Equal(familyId, active.FamilyId);
            Assert.All(rows, row => Assert.Null(row.RevokedAtUtc));
        }

        using var replay = await RefreshAsync(anonymous, original.RefreshToken!);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        await using (var after = BuildMindMigrationTests.CreateContext(database.ConnectionString))
        {
            Assert.Equal(previousVersion + 1, await ReadTokenVersionAsync(after, userId));
            var rows = await ReadRefreshRowsAsync(after, userId);
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row =>
            {
                Assert.Equal(familyId, row.FamilyId);
                Assert.NotNull(row.RevokedAtUtc);
                Assert.Equal("replay_detected", row.RevocationReason);
            });
        }

        using var deniedRefresh = await RefreshAsync(anonymous, replacement.RefreshToken!);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedRefresh.StatusCode);
        foreach (var session in new[] { original, replacement })
        {
            Assert.True(session.ExpiresAtUtc > DateTimeOffset.UtcNow, "The JWT must still be unexpired.");
            Authorize(protectedClient, session.AccessToken);
            await AssertGetAsync(protectedClient, Profile, HttpStatusCode.Unauthorized);
        }
    }

    private static Task<DisposableMySqlDatabase> CreateDisposableDatabaseAsync()
    {
        const string variable = IntegrationEnvironment.TestConnectionVariable;
        var connectionString = IntegrationEnvironment.Require(variable);
        MySqlConnectionStringBuilder settings;
        DbConnectionStringBuilder supplied;
        try
        {
            settings = new MySqlConnectionStringBuilder(connectionString);
            supplied = new DbConnectionStringBuilder { ConnectionString = connectionString };
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidOperationException($"{variable} is not a valid MySQL connection string.");
        }

        if (!IPAddress.TryParse(settings.Server, out var address) || !IPAddress.IsLoopback(address) ||
            settings.ConnectionProtocol != MySqlConnectionProtocol.Sockets ||
            !supplied.ContainsKey("Port") || settings.Port is 0 or > 65535 ||
            !string.Equals(settings.UserID, "bm_test", StringComparison.Ordinal) ||
            settings.SslMode != MySqlSslMode.Required)
        {
            throw new InvalidOperationException(
                $"{variable} must use a single numeric loopback TCP address, an explicit port, bm_test, and SslMode=Required.");
        }

        return DisposableMySqlDatabase.CreateAsync();
    }

    private static async Task ApplySchemaAsync(DisposableMySqlDatabase database)
    {
        await using var context = BuildMindMigrationTests.CreateContext(database.ConnectionString);
        await context.Database.MigrateAsync();
    }

    private static Task<long> ReadTokenVersionAsync(BuildMindDbContext context, Guid userId) =>
        context.Set<UserRecord>().AsNoTracking().Where(row => row.Id == userId)
            .Select(row => row.TokenVersion).SingleAsync();

    private static Task<List<RefreshTokenRecord>> ReadRefreshRowsAsync(BuildMindDbContext context, Guid userId) =>
        context.Set<RefreshTokenRecord>().AsNoTracking().Where(row => row.UserId == userId).ToListAsync();

    private static async Task<AuthResponse> RegisterAndLoginAsync(HttpClient client, string email)
    {
        var credentials = new { email, password = Password };
        using var registration = await client.PostAsJsonAsync("/api/v1/auth/register", credentials);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var registered = (await registration.Content.ReadFromJsonAsync<UserResponse>())!;
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", credentials);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var session = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        Assert.Equal(registered.Id, session.User.Id);
        Assert.NotEqual(Guid.Empty, session.User.Id);
        return session;
    }

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });

    private static void Authorize(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static async Task AssertGetAsync(HttpClient client, string route, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(route);
        Assert.Equal(expected, response.StatusCode);
    }

    // Start the built API as the smoke test does. Kestrel assigns the port and reports the bound address.
    private sealed class ApiProcess(Process process, Uri address) : IAsyncDisposable
    {
        public HttpClient CreateClient() => new(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
        })
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromSeconds(30),
        };

        public static async Task<ApiProcess> StartAsync(DisposableMySqlDatabase database, bool refreshEnabled)
        {
            var assembly = typeof(Program).Assembly.Location;
            var start = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                WorkingDirectory = Path.GetDirectoryName(assembly)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(assembly);
            start.Environment["DOTNET_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
            start.Environment["Authentication__Enabled"] = "true";
            start.Environment["Authentication__RefreshTokens__Enabled"] = refreshEnabled ? "true" : "false";
            start.Environment["Authentication__PasswordRecovery__Enabled"] = "false";
            start.Environment["Database__Enabled"] = "true";
            start.Environment["ConnectionStrings__BuildMind"] = database.ConnectionString;
            start.Environment["Jwt__Issuer"] = "m1-full-stack-tests";
            start.Environment["Jwt__Audience"] = "m1-full-stack-api";
            start.Environment["Jwt__SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            start.Environment["RateLimiting__Enabled"] = "true";
            start.Environment["Regulations__Retrieval__Enabled"] = "false";
            start.Environment["Services__Python__Enabled"] = "false";
            start.Environment["Services__Rag__Enabled"] = "false";
            start.Environment["Logging__Console__FormatterName"] = "simple";
            start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";

            var listener = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            var child = new Process { StartInfo = start, EnableRaisingEvents = true };
            child.OutputDataReceived += (_, args) =>
            {
                const string prefix = "Now listening on: ";
                var line = args.Data?.Trim();
                if (line?.StartsWith(prefix, StringComparison.Ordinal) == true &&
                    Uri.TryCreate(line[prefix.Length..], UriKind.Absolute, out var bound) &&
                    bound.Scheme == Uri.UriSchemeHttp && bound.Host == "127.0.0.1")
                {
                    listener.TrySetResult(bound);
                }
            };
            child.ErrorDataReceived += (_, _) => { };
            child.Exited += (_, _) => listener.TrySetException(
                new InvalidOperationException("The API process exited before reporting its loopback address."));

            var started = false;
            try
            {
                started = child.Start();
                if (!started)
                    throw new InvalidOperationException("The API process could not be started.");

                child.BeginOutputReadLine();
                child.BeginErrorReadLine();
                var address = await listener.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return new ApiProcess(child, address);
            }
            catch
            {
                if (started)
                    await StopAsync(child);
                else
                    child.Dispose();
                throw;
            }
        }

        public ValueTask DisposeAsync() => StopAsync(process);

        private static async ValueTask StopAsync(Process child)
        {
            using (child)
            {
                try
                {
                    if (!child.HasExited)
                        child.Kill();
                }
                catch (InvalidOperationException) when (child.HasExited)
                {
                    // The process exited between HasExited and Kill.
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await child.WaitForExitAsync(timeout.Token);
            }
        }
    }
}
