using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Auth.Abstractions;
using Xunit;

namespace BuildMind.Application.UnitTests.Administration;

public sealed class AdminProvisioningServiceTests
{
    private const string Password = "SynthPass!26";

    private sealed class FakeHasher : IPasswordHashService
    {
        public string HashPassword(string password) => "hash::" + password.Length + "::" + new string(password.Reverse().ToArray());
        public bool VerifyPassword(string password, string passwordHash) => HashPassword(password) == passwordHash;
    }

    private sealed class FakeStore(AdminResult<Guid>? result = null) : IAdminProvisioningStore
    {
        public List<(string Email, string Normalized, string Hash)> Calls { get; } = [];

        public Task<AdminResult<Guid>> ProvisionInitialAdminAsync(string email, string normalizedEmail, string passwordHash, CancellationToken token)
        {
            Calls.Add((email, normalizedEmail, passwordHash));
            return Task.FromResult(result ?? AdminResult<Guid>.Ok(Guid.NewGuid()));
        }
    }

    private static AdminProvisioningService Service(FakeStore store) => new(store, new FakeHasher());

    [Fact]
    public async Task Valid_input_provisions_with_a_hash_and_a_normalized_email_never_the_plain_password()
    {
        var store = new FakeStore();
        var result = await Service(store).ProvisionInitialAdminAsync("  Operator@Example.com ", Password, default);

        Assert.Equal(AdminProvisioningOutcome.Created, result.Outcome);
        Assert.NotNull(result.UserId);
        var call = Assert.Single(store.Calls);
        Assert.Equal("Operator@Example.com", call.Email);
        Assert.Equal("OPERATOR@EXAMPLE.COM", call.Normalized);
        Assert.NotEqual(Password, call.Hash);
        Assert.DoesNotContain(Password, call.Hash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    public async Task Invalid_email_is_rejected_before_the_store_is_touched(string? email)
    {
        var store = new FakeStore();
        var result = await Service(store).ProvisionInitialAdminAsync(email, Password, default);

        Assert.Equal(AdminProvisioningOutcome.InvalidEmail, result.Outcome);
        Assert.Empty(store.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("this-password-is-far-too-long")]
    public async Task Password_must_satisfy_the_shared_password_policy(string? password)
    {
        var store = new FakeStore();
        var result = await Service(store).ProvisionInitialAdminAsync("operator@example.com", password, default);

        Assert.Equal(AdminProvisioningOutcome.InvalidPassword, result.Outcome);
        Assert.Empty(store.Calls);
    }

    [Theory]
    [InlineData("EMAIL_ALREADY_REGISTERED", AdminProvisioningOutcome.EmailAlreadyRegistered)]
    [InlineData("ADMIN_ALREADY_EXISTS", AdminProvisioningOutcome.AdminAlreadyExists)]
    public async Task Store_refusals_are_reported_without_detail(string code, AdminProvisioningOutcome expected)
    {
        var store = new FakeStore(new AdminResult<Guid>(AdminStatus.Conflict, default, code));
        var result = await Service(store).ProvisionInitialAdminAsync("operator@example.com", Password, default);

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.UserId);
    }

    [Fact]
    public async Task An_unrecognised_store_failure_is_reported_as_failed()
    {
        var store = new FakeStore(new AdminResult<Guid>(AdminStatus.ValidationFailed, default, "SOMETHING_ELSE"));
        var result = await Service(store).ProvisionInitialAdminAsync("operator@example.com", Password, default);

        Assert.Equal(AdminProvisioningOutcome.Failed, result.Outcome);
    }
}
