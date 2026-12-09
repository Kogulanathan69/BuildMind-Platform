using BuildMind.API.Composition;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Auth.Abstractions;
using Xunit;

namespace BuildMind.Infrastructure.Tests.Operator;

public sealed class AdminProvisioningCommandTests
{
    private const string Secret = "SynthPass!26";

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
        public string HashPassword(string password) => "h:" + password.GetHashCode();
        public bool VerifyPassword(string password, string passwordHash) => HashPassword(password) == passwordHash;
    }

    private sealed class Store(string? refusal = null) : IAdminProvisioningStore
    {
        public int Calls { get; private set; }
        public string? Hash { get; private set; }
        public Task<AdminResult<Guid>> ProvisionInitialAdminAsync(string email, string normalizedEmail, string passwordHash, CancellationToken token)
        {
            Calls++; Hash = passwordHash;
            return Task.FromResult(refusal is null ? AdminResult<Guid>.Ok(Guid.NewGuid()) : new AdminResult<Guid>(AdminStatus.Conflict, default, refusal));
        }
    }

    private static AdminProvisioningCommand Command(Store store, ScriptedConsole console) =>
        new(new AdminProvisioningService(store, new Hasher()), console);

    private static ScriptedConsole Happy() => new(true, "operator@example.com", Secret, Secret, "YES");

    [Fact]
    public async Task A_complete_interactive_session_provisions_the_admin_and_never_prints_the_password()
    {
        var store = new Store(); var console = Happy();
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(0, code);
        Assert.Equal(1, store.Calls);
        Assert.NotEqual(Secret, store.Hash);
        Assert.DoesNotContain(Secret, console.All);
    }

    [Theory]
    [InlineData("--password", Secret)]
    [InlineData("--email=operator@example.com")]
    [InlineData("anything")]
    public async Task Any_argument_is_refused_before_anything_is_read_so_credentials_never_travel_on_the_command_line(params string[] args)
    {
        var store = new Store(); var console = Happy();
        var code = await Command(store, console).RunAsync(args, default);

        Assert.Equal(AdminProvisioningCommand.ExitUsage, code);
        Assert.Equal(0, console.Reads);
        Assert.Equal(0, store.Calls);
        Assert.DoesNotContain(Secret, console.All);
    }

    [Fact]
    public async Task A_non_interactive_terminal_is_refused_because_the_password_could_not_be_entered_privately()
    {
        var store = new Store(); var console = new ScriptedConsole(false, "operator@example.com", Secret, Secret, "YES");
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitUsage, code);
        Assert.Equal(0, console.Reads);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task A_mismatched_confirmation_creates_nothing()
    {
        var store = new Store(); var console = new ScriptedConsole(true, "operator@example.com", Secret, "Different!26", "YES");
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitInvalid, code);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task Anything_other_than_YES_cancels()
    {
        var store = new Store(); var console = new ScriptedConsole(true, "operator@example.com", Secret, Secret, "yes please");
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitInvalid, code);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task An_invalid_password_is_rejected_by_the_shared_policy()
    {
        var store = new Store(); var console = new ScriptedConsole(true, "operator@example.com", "short", "short", "YES");
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitInvalid, code);
        Assert.Equal(0, store.Calls);
        Assert.DoesNotContain("short", console.All.Replace("shortcut", ""), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ADMIN_ALREADY_EXISTS")]
    [InlineData("EMAIL_ALREADY_REGISTERED")]
    public async Task A_refusal_exits_with_the_refused_code_and_a_safe_message(string reason)
    {
        var store = new Store(reason); var console = Happy();
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitRefused, code);
        Assert.DoesNotContain(Secret, console.All);
    }

    [Fact]
    public async Task End_of_input_while_prompting_is_a_clean_cancel()
    {
        var store = new Store(); var console = new ScriptedConsole(true);
        var code = await Command(store, console).RunAsync([], default);

        Assert.Equal(AdminProvisioningCommand.ExitInvalid, code);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public void Only_the_provision_admin_verb_is_recognised()
    {
        Assert.True(OperatorCommands.IsOperatorCommand(["provision-admin"]));
        Assert.True(OperatorCommands.IsOperatorCommand(["Provision-Admin", "x"]));
        Assert.False(OperatorCommands.IsOperatorCommand([]));
        Assert.False(OperatorCommands.IsOperatorCommand(["--urls", "http://0.0.0.0:1"]));
    }
}
