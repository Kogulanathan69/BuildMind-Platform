using BuildMind.API.Composition;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Auth.Abstractions;
using Xunit;

namespace BuildMind.Infrastructure.Tests.Operator;

public sealed class AdditionalAdminProvisioningCommandTests
{
    private const string AuthSecret = "AuthPass!26";
    private const string NewSecret = "SynthPass!27";

    private sealed class ScriptedConsole(bool interactive, params string?[] lines) : IOperatorConsole
    {
        private readonly Queue<string?> _lines = new(lines);
        public List<string> Output { get; } = [];
        public int Reads { get; private set; }
        public bool IsInteractive => interactive;
        public string? ReadLine(string prompt) { Reads++; Output.Add(prompt); return _lines.Count > 0 ? _lines.Dequeue() : null; }
        public string? ReadSecret(string prompt) { Reads++; Output.Add(prompt); return _lines.Count > 0 ? _lines.Dequeue() : null; }
        public void WriteLine(string text) => Output.Add(text);
        public string All => string.Join('\n', Output);
    }

    private sealed class Hasher : IPasswordHashService
    {
        public string HashPassword(string password) => "h:" + password;
        public bool VerifyPassword(string password, string passwordHash) => HashPassword(password) == passwordHash;
    }

    private sealed class Store(bool authorizerExists = true) : IAdditionalAdminProvisioningStore
    {
        public int Provisioned { get; private set; }
        public Task<AdminCredential?> FindActiveAdminCredentialAsync(string normalizedEmail, CancellationToken token) =>
            Task.FromResult(authorizerExists ? new AdminCredential(Guid.NewGuid(), "h:" + AuthSecret) : null);
        public Task<AdminResult<Guid>> ProvisionAdditionalAdminAsync(Guid authorizerId, string email, string normalizedEmail, string passwordHash, CancellationToken token)
        {
            Provisioned++;
            return Task.FromResult(AdminResult<Guid>.Ok(Guid.NewGuid()));
        }
    }

    private static AdditionalAdminProvisioningCommand Command(Store store, ScriptedConsole console) =>
        new(new AdditionalAdminProvisioningService(store, new Hasher()), console);

    private static ScriptedConsole Happy() => new(true, "boss@example.com", AuthSecret, "second@example.com", NewSecret, NewSecret, "YES");

    [Fact]
    public async Task A_complete_interactive_session_creates_the_account_and_prints_no_password()
    {
        var store = new Store(); var console = Happy();
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitCreated, code);
        Assert.Equal(1, store.Provisioned);
        Assert.DoesNotContain(AuthSecret, console.All);
        Assert.DoesNotContain(NewSecret, console.All);
    }

    [Fact]
    public async Task Arguments_are_refused_before_anything_is_read()
    {
        var store = new Store(); var console = Happy();
        var code = await Command(store, console).RunAsync(["--password", NewSecret], default);

        Assert.Equal(AdminProvisioningCommand.ExitUsage, code);
        Assert.Equal(0, console.Reads);
        Assert.Equal(0, store.Provisioned);
    }

    [Fact]
    public async Task A_non_interactive_terminal_is_refused()
    {
        var store = new Store();
        var code = await Command(store, new ScriptedConsole(false)).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitUsage, code);
        Assert.Equal(0, store.Provisioned);
    }

    [Fact]
    public async Task A_failed_authorization_is_refused_with_one_generic_message()
    {
        var store = new Store(authorizerExists: false); var console = Happy();
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitRefused, code);
        Assert.Equal(0, store.Provisioned);
        Assert.Contains("could not be verified", console.All);
    }

    [Fact]
    public async Task Mismatched_confirmation_or_a_missing_YES_creates_nothing()
    {
        var store = new Store();
        Assert.Equal(AdminProvisioningCommand.ExitInvalid,
            await Command(store, new ScriptedConsole(true, "boss@example.com", AuthSecret, "second@example.com", NewSecret, "Other!Pass27", "YES")).RunAsync([], default));
        Assert.Equal(AdminProvisioningCommand.ExitInvalid,
            await Command(store, new ScriptedConsole(true, "boss@example.com", AuthSecret, "second@example.com", NewSecret, NewSecret, "no")).RunAsync([], default));
        Assert.Equal(0, store.Provisioned);
    }

    [Fact]
    public void The_verb_is_recognised_as_an_operator_command()
    {
        Assert.True(OperatorCommands.IsOperatorCommand(["provision-additional-admin"]));
        Assert.True(OperatorCommands.IsOperatorCommand(["provision-admin"]));
        Assert.False(OperatorCommands.IsOperatorCommand(["provision-root"]));
    }
}
