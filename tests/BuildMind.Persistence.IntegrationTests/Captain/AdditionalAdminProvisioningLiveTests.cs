using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using Microsoft.EntityFrameworkCore;
using static BuildMind.Persistence.IntegrationTests.Captain.CaptainLiveSupport;

namespace BuildMind.Persistence.IntegrationTests.Captain;

/// <summary>Additional ADMIN provisioning: needs a live authorizer, is atomic and audited, and never promotes an existing account.</summary>
public sealed class AdditionalAdminProvisioningLiveTests
{
    private const string Hash = "synthetic-test-hash-not-a-password";

    private static MySqlAdministrationStore Store(BuildMindDbContext context) =>
        new(context, Transactions(context), [new SystemPolicyProposalApplier()], TimeProvider.System);

    private static async Task<Guid> FirstAdminAsync(BuildMindDbContext c) =>
        (await Store(c).ProvisionInitialAdminAsync("first@example.invalid", "FIRST@EXAMPLE.INVALID", Hash, default)).Value;

    [Fact]
    public async Task A01_an_active_admin_authorizes_a_new_admin_with_an_attributed_valid_audit_event()
    {
        await using var db = await SchemaAsync();
        await using var c = Context(db);
        var first = await FirstAdminAsync(c);

        var credential = await Store(c).FindActiveAdminCredentialAsync("FIRST@EXAMPLE.INVALID", default);
        Assert.Equal(first, credential!.UserId);
        var created = await Store(c).ProvisionAdditionalAdminAsync(first, "Second@Example.invalid", "SECOND@EXAMPLE.INVALID", Hash, default);

        Assert.Equal(AdminStatus.Success, created.Status);
        await using var check = Context(db);
        var user = await check.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == created.Value);
        Assert.Null(user.EmailVerifiedAtUtc);
        var role = await check.Set<PrincipalRoleRecord>().AsNoTracking().SingleAsync(r => r.UserId == user.Id);
        Assert.Equal(PrincipalRoles.Admin, role.Role);
        Assert.Equal(first, role.GrantedBy);
        var audit = await check.Set<AdminAuditEventRecord>().AsNoTracking().SingleAsync(a => a.Action == "ADMIN_PROVISIONED_ADDITIONAL");
        Assert.Equal(first, audit.ActorId);
        Assert.True((await Store(check).VerifyAuditChainAsync(default)).Intact);
    }

    [Fact]
    public async Task A02_an_existing_account_is_never_promoted_and_nothing_is_written()
    {
        await using var db = await SchemaAsync();
        await using var c = Context(db);
        var first = await FirstAdminAsync(c);
        await using (var other = Context(db))
        {
            other.Add(new UserRecord { Id = Guid.NewGuid(), Email = "cust@example.invalid", NormalizedEmail = "CUST@EXAMPLE.INVALID", PasswordHash = Hash, IsActive = true, TokenVersion = 1, CreatedAtUtc = DateTime.UtcNow });
            await other.SaveChangesAsync();
        }

        var result = await Store(c).ProvisionAdditionalAdminAsync(first, "cust@example.invalid", "CUST@EXAMPLE.INVALID", Hash, default);

        Assert.Equal("EMAIL_ALREADY_REGISTERED", result.Code);
        await using var check = Context(db);
        Assert.Equal(1, await check.Set<PrincipalRoleRecord>().CountAsync());
    }

    [Fact]
    public async Task A03_a_customer_or_unknown_authorizer_is_refused()
    {
        await using var db = await SchemaAsync();
        await using var c = Context(db);
        await FirstAdminAsync(c);
        var customer = Guid.NewGuid();
        c.Add(new UserRecord { Id = customer, Email = "cust@example.invalid", NormalizedEmail = "CUST@EXAMPLE.INVALID", PasswordHash = Hash, IsActive = true, TokenVersion = 1, CreatedAtUtc = DateTime.UtcNow });
        await c.SaveChangesAsync();

        Assert.Null(await Store(c).FindActiveAdminCredentialAsync("CUST@EXAMPLE.INVALID", default));
        var result = await Store(c).ProvisionAdditionalAdminAsync(customer, "x@example.invalid", "X@EXAMPLE.INVALID", Hash, default);
        Assert.Equal("AUTHORIZER_NOT_ACTIVE_ADMIN", result.Code);
    }
}
