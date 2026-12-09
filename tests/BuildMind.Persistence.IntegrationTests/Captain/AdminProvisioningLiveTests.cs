using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using Microsoft.EntityFrameworkCore;
using static BuildMind.Persistence.IntegrationTests.Captain.CaptainLiveSupport;

namespace BuildMind.Persistence.IntegrationTests.Captain;

/// <summary>Private operator provisioning of the first ADMIN: atomic, single-winner, audited, never an escalation of an existing account.</summary>
public sealed class AdminProvisioningLiveTests
{
    private const string Hash = "synthetic-test-hash-not-a-password";

    private static MySqlAdministrationStore Store(BuildMindDbContext context) =>
        new(context, Transactions(context), [new SystemPolicyProposalApplier()], TimeProvider.System);

    [Fact]
    public async Task P01_provisioning_creates_account_admin_role_and_a_valid_audit_event_together()
    {
        await using var db = await SchemaAsync();
        await using var c = Context(db);
        var result = await Store(c).ProvisionInitialAdminAsync("Operator@Example.invalid", "OPERATOR@EXAMPLE.INVALID", Hash, default);

        Assert.Equal(AdminStatus.Success, result.Status);
        await using var check = Context(db);
        var user = await check.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == result.Value);
        Assert.Equal("OPERATOR@EXAMPLE.INVALID", user.NormalizedEmail);
        Assert.Equal(Hash, user.PasswordHash);
        Assert.True(user.IsActive);
        Assert.Null(user.EmailVerifiedAtUtc); // email verification is not bypassed
        Assert.False(user.MustChangePassword);
        var role = await check.Set<PrincipalRoleRecord>().AsNoTracking().SingleAsync(r => r.UserId == user.Id);
        Assert.Equal(PrincipalRoles.Admin, role.Role);
        Assert.True(role.IsActive);
        Assert.True((await new MySqlPrincipalDirectory(check).GetAsync(user.Id, default))!.IsAdmin);

        var audit = await check.Set<AdminAuditEventRecord>().AsNoTracking().SingleAsync();
        Assert.Equal("ADMIN_PROVISIONED", audit.Action);
        Assert.Equal(user.Id.ToString("D"), audit.TargetId);
        Assert.DoesNotContain("example.invalid", audit.DetailsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Hash, audit.DetailsJson);
        Assert.True((await Store(check).VerifyAuditChainAsync(default)).Intact);
    }

    [Fact]
    public async Task P02_a_second_provisioning_is_refused_and_creates_nothing()
    {
        await using var db = await SchemaAsync();
        await using (var c = Context(db))
            Assert.Equal(AdminStatus.Success, (await Store(c).ProvisionInitialAdminAsync("a@example.invalid", "A@EXAMPLE.INVALID", Hash, default)).Status);

        await using var c2 = Context(db);
        var second = await Store(c2).ProvisionInitialAdminAsync("b@example.invalid", "B@EXAMPLE.INVALID", Hash, default);

        Assert.Equal(AdminStatus.Conflict, second.Status);
        Assert.Equal("ADMIN_ALREADY_EXISTS", second.Code);
        await using var check = Context(db);
        Assert.Equal(1, await check.Set<UserRecord>().CountAsync());
        Assert.Equal(1, await check.Set<PrincipalRoleRecord>().CountAsync());
        Assert.Equal(1, await check.Set<AdminAuditEventRecord>().CountAsync());
        Assert.True((await Store(check).VerifyAuditChainAsync(default)).Intact);
    }

    [Fact]
    public async Task P03_an_existing_customer_email_is_never_promoted()
    {
        await using var db = await SchemaAsync();
        var (customer, _) = await SeedAsync(db);
        await using var c = Context(db);
        var email = (await c.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == customer)).Email;

        var result = await Store(c).ProvisionInitialAdminAsync(email, email.ToUpperInvariant(), Hash, default);

        Assert.Equal("EMAIL_ALREADY_REGISTERED", result.Code);
        await using var check = Context(db);
        Assert.False((await new MySqlPrincipalDirectory(check).GetAsync(customer, default))!.IsAdmin);
        Assert.Equal(0, await check.Set<PrincipalRoleRecord>().CountAsync());
        Assert.Equal(0, await check.Set<AdminAuditEventRecord>().CountAsync());
    }

    [Fact]
    public async Task P04_concurrent_provisioning_has_exactly_one_winner()
    {
        await using var db = await SchemaAsync();
        var attempts = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            await using var c = Context(db);
            return await Store(c).ProvisionInitialAdminAsync($"op{i}@example.invalid", $"OP{i}@EXAMPLE.INVALID", Hash, default);
        })).ToArray();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, r => r.Status == AdminStatus.Success);
        Assert.All(results.Where(r => r.Status != AdminStatus.Success), r => Assert.Equal("ADMIN_ALREADY_EXISTS", r.Code));
        await using var check = Context(db);
        Assert.Equal(1, await check.Set<UserRecord>().CountAsync());
        Assert.Equal(1, await check.Set<PrincipalRoleRecord>().CountAsync(r => r.Role == PrincipalRoles.Admin && r.IsActive));
        Assert.Equal(1, await check.Set<AdminAuditEventRecord>().CountAsync());
        Assert.True((await Store(check).VerifyAuditChainAsync(default)).Intact);
    }

    [Fact]
    public async Task P05_same_email_raced_twice_still_yields_one_account()
    {
        await using var db = await SchemaAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await using var c = Context(db);
            return await Store(c).ProvisionInitialAdminAsync("same@example.invalid", "SAME@EXAMPLE.INVALID", Hash, default);
        })));

        Assert.Single(results, r => r.Status == AdminStatus.Success);
        await using var check = Context(db);
        Assert.Equal(1, await check.Set<UserRecord>().CountAsync());
    }
}
