using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Auth.Abstractions;
using Xunit;

namespace BuildMind.Application.UnitTests.Administration;

public sealed class AdditionalAdminProvisioningServiceTests
{
    private const string AuthorizerPassword = "AuthPass!26";
    private const string NewPassword = "SynthPass!27";
    private static readonly Guid AuthorizerId = Guid.NewGuid();

    private sealed class FakeHasher : IPasswordHashService
    {
        public string HashPassword(string password) => "hash::" + password;
        public bool VerifyPassword(string password, string passwordHash) => HashPassword(password) == passwordHash;
    }

    private sealed class FakeStore(bool authorizerExists = true, string? refusal = null) : IAdditionalAdminProvisioningStore
    {
        public List<(Guid Authorizer, string Email, string Normalized, string Hash)> Provisioned { get; } = [];
        public List<string> Lookups { get; } = [];

        public Task<AdminCredential?> FindActiveAdminCredentialAsync(string normalizedEmail, CancellationToken token)
        {
            Lookups.Add(normalizedEmail);
            return Task.FromResult(authorizerExists ? new AdminCredential(AuthorizerId, "hash::" + AuthorizerPassword) : null);
        }

        public Task<AdminResult<Guid>> ProvisionAdditionalAdminAsync(Guid authorizerId, string email, string normalizedEmail, string passwordHash, CancellationToken token)
        {
            Provisioned.Add((authorizerId, email, normalizedEmail, passwordHash));
            return Task.FromResult(refusal is null ? AdminResult<Guid>.Ok(Guid.NewGuid()) : new AdminResult<Guid>(AdminStatus.Conflict, default, refusal));
        }
    }

    private static AdditionalAdminProvisioningService Service(FakeStore store) => new(store, new FakeHasher());

    [Fact]
    public async Task A_verified_existing_admin_authorizes_the_new_account_which_is_stored_hashed_and_attributed()
    {
        var store = new FakeStore();
        var result = await Service(store).ProvisionAsync(" Boss@Example.com", AuthorizerPassword, " Second@Example.com ", NewPassword, default);

        Assert.Equal(AdminProvisioningOutcome.Created, result.Outcome);
        var call = Assert.Single(store.Provisioned);
        Assert.Equal(AuthorizerId, call.Authorizer);
        Assert.Equal("Second@Example.com", call.Email);
        Assert.Equal("SECOND@EXAMPLE.COM", call.Normalized);
        Assert.NotEqual(NewPassword, call.Hash);
        Assert.Equal("BOSS@EXAMPLE.COM", Assert.Single(store.Lookups));
    }

    [Fact]
    public async Task A_wrong_authorizer_password_creates_nothing()
    {
        var store = new FakeStore();
        var result = await Service(store).ProvisionAsync("boss@example.com", "WrongPass!26", "second@example.com", NewPassword, default);

        Assert.Equal(AdminProvisioningOutcome.NotAuthorized, result.Outcome);
        Assert.Empty(store.Provisioned);
    }

    [Fact]
    public async Task An_authorizer_that_is_not_an_active_admin_creates_nothing_and_looks_identical_to_a_wrong_password()
    {
        var store = new FakeStore(authorizerExists: false);
        var result = await Service(store).ProvisionAsync("customer@example.com", AuthorizerPassword, "second@example.com", NewPassword, default);

        Assert.Equal(AdminProvisioningOutcome.NotAuthorized, result.Outcome);
        Assert.Empty(store.Provisioned);
    }

    [Theory]
    [InlineData("not-an-email", NewPassword, AdminProvisioningOutcome.InvalidEmail)]
    [InlineData("second@example.com", "short", AdminProvisioningOutcome.InvalidPassword)]
    public async Task Invalid_new_account_input_is_rejected_before_any_lookup(string email, string password, AdminProvisioningOutcome expected)
    {
        var store = new FakeStore();
        var result = await Service(store).ProvisionAsync("boss@example.com", AuthorizerPassword, email, password, default);

        Assert.Equal(expected, result.Outcome);
        Assert.Empty(store.Lookups);
        Assert.Empty(store.Provisioned);
    }

    [Theory]
    [InlineData("EMAIL_ALREADY_REGISTERED", AdminProvisioningOutcome.EmailAlreadyRegistered)]
    [InlineData("AUTHORIZER_NOT_ACTIVE_ADMIN", AdminProvisioningOutcome.NotAuthorized)]
    [InlineData("SOMETHING_ELSE", AdminProvisioningOutcome.Failed)]
    public async Task Store_refusals_map_to_outcomes(string code, AdminProvisioningOutcome expected)
    {
        var result = await Service(new FakeStore(refusal: code)).ProvisionAsync("boss@example.com", AuthorizerPassword, "second@example.com", NewPassword, default);

        Assert.Equal(expected, result.Outcome);
    }
}
