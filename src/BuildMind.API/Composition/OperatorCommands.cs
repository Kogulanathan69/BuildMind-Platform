using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Auth;

namespace BuildMind.API.Composition;

/// <summary>Terminal seam for operator commands. The secret reader must not echo.</summary>
public interface IOperatorConsole
{
    bool IsInteractive { get; }
    string? ReadLine(string prompt);
    string? ReadSecret(string prompt);
    void WriteLine(string text);
}

/// <summary>Real terminal. <see cref="ReadSecret"/> reads key by key without echo so nothing is left on screen or in scrollback.</summary>
internal sealed class SystemOperatorConsole : IOperatorConsole
{
    public bool IsInteractive => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    public string? ReadLine(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine();
    }

    public string? ReadSecret(string prompt)
    {
        Console.Write(prompt);
        var buffer = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return buffer.ToString(); }
            if (key.Key == ConsoleKey.Backspace) { if (buffer.Length > 0) buffer.Length--; continue; }
            if (key.Key == ConsoleKey.Escape || (key.Key == ConsoleKey.C && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
            { Console.WriteLine(); return null; }
            if (!char.IsControl(key.KeyChar)) buffer.Append(key.KeyChar);
        }
    }

    public void WriteLine(string text) => Console.WriteLine(text);
}

/// <summary>
/// Private operator verbs, run inside the deployed API image by someone with shell access to it (for example
/// <c>docker exec -it &lt;api-container&gt; dotnet BuildMind.API.dll provision-admin</c>). They are never HTTP endpoints and the
/// process they start serves no requests.
/// </summary>
public static class OperatorCommands
{
    public const string ProvisionAdmin = "provision-admin";
    public const string ProvisionAdditionalAdmin = "provision-additional-admin";

    public static bool IsOperatorCommand(string[] args) =>
        args.Length > 0 && (string.Equals(args[0], ProvisionAdmin, StringComparison.OrdinalIgnoreCase)
            || string.Equals(args[0], ProvisionAdditionalAdmin, StringComparison.OrdinalIgnoreCase));

    internal static async Task<int> RunAsync(IServiceProvider services, string[] args, IOperatorConsole console, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        if (string.Equals(args[0], ProvisionAdditionalAdmin, StringComparison.OrdinalIgnoreCase))
        {
            var additional = scope.ServiceProvider.GetService<AdditionalAdminProvisioningService>();
            if (additional is null)
            {
                console.WriteLine("Administration is not enabled in this environment, so no account was created.");
                return AdminProvisioningCommand.ExitFailed;
            }
            return await new AdditionalAdminProvisioningCommand(additional, console).RunAsync(args.Skip(1).ToArray(), token).ConfigureAwait(false);
        }
        var service = scope.ServiceProvider.GetService<AdminProvisioningService>();
        if (service is null)
        {
            console.WriteLine("Administration is not enabled in this environment, so no account was created.");
            return AdminProvisioningCommand.ExitFailed;
        }
        return await new AdminProvisioningCommand(service, console).RunAsync(args.Skip(1).ToArray(), token).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>provision-admin</c>: prompts for the administrator's email and password (hidden, entered twice) and asks for an explicit
/// YES. Accepts no arguments at all, so credentials can never appear in a process list, shell history or script.
/// </summary>
public sealed class AdminProvisioningCommand(AdminProvisioningService service, IOperatorConsole console)
{
    public const int ExitCreated = 0;
    public const int ExitFailed = 1;
    public const int ExitRefused = 2;
    public const int ExitUsage = 64;
    public const int ExitInvalid = 65;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken token)
    {
        if (args.Count > 0)
        {
            console.WriteLine("This command takes no arguments. Credentials are never accepted on the command line; you will be prompted.");
            return ExitUsage;
        }
        if (!console.IsInteractive)
        {
            console.WriteLine("An interactive terminal is required so the password can be typed privately (use 'docker exec -it').");
            return ExitUsage;
        }

        var email = console.ReadLine("Admin email: ")?.Trim();
        if (string.IsNullOrEmpty(email)) return Cancelled();
        var password = console.ReadSecret("Password (8-15 characters, hidden): ");
        if (password is null) return Cancelled();
        if (!PasswordPolicy.IsValidLength(password))
        {
            console.WriteLine(PasswordPolicy.LengthErrorMessage);
            return ExitInvalid;
        }
        var confirmation = console.ReadSecret("Confirm password: ");
        if (confirmation is null) return Cancelled();
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            console.WriteLine("The two passwords do not match. Nothing was created.");
            return ExitInvalid;
        }
        var answer = console.ReadLine($"Create the initial ADMIN account for '{email}'? Type YES to continue: ");
        if (!string.Equals(answer?.Trim(), "YES", StringComparison.Ordinal)) return Cancelled();

        try
        {
            var result = await service.ProvisionInitialAdminAsync(email, password, token).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case AdminProvisioningOutcome.Created:
                    console.WriteLine("Admin account created. Sign in at the web application; the email verification code step still applies at first sign-in.");
                    return ExitCreated;
                case AdminProvisioningOutcome.InvalidEmail:
                    console.WriteLine("That is not a valid email address. Nothing was created.");
                    return ExitInvalid;
                case AdminProvisioningOutcome.InvalidPassword:
                    console.WriteLine(PasswordPolicy.LengthErrorMessage);
                    return ExitInvalid;
                case AdminProvisioningOutcome.AdminAlreadyExists:
                    console.WriteLine("An active administrator already exists, so initial provisioning is closed. Nothing was changed.");
                    return ExitRefused;
                case AdminProvisioningOutcome.EmailAlreadyRegistered:
                    console.WriteLine("That email address is already registered. Existing accounts are never promoted by this command. Nothing was changed.");
                    return ExitRefused;
                default:
                    console.WriteLine("Provisioning failed and nothing was created. Check the service is healthy and try again.");
                    return ExitFailed;
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // No exception text: it could carry connection details. The operator re-runs after checking the service.
            console.WriteLine("Provisioning failed and nothing was created. Check the service is healthy and try again.");
            return ExitFailed;
        }
    }

    private int Cancelled()
    {
        console.WriteLine("Cancelled. Nothing was created.");
        return ExitInvalid;
    }
}

/// <summary>
/// <c>provision-additional-admin</c>: the operator first identifies themselves as an existing active administrator
/// (email and hidden password), then enters the new administrator's email and password (hidden, twice) and types YES.
/// No arguments are accepted, so no credential can reach a process list, shell history or script.
/// </summary>
public sealed class AdditionalAdminProvisioningCommand(AdditionalAdminProvisioningService service, IOperatorConsole console)
{
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken token)
    {
        if (args.Count > 0)
        {
            console.WriteLine("This command takes no arguments. Credentials are never accepted on the command line; you will be prompted.");
            return AdminProvisioningCommand.ExitUsage;
        }
        if (!console.IsInteractive)
        {
            console.WriteLine("An interactive terminal is required so passwords can be typed privately (use 'docker exec -it').");
            return AdminProvisioningCommand.ExitUsage;
        }

        var authorizer = console.ReadLine("Authorizing existing admin email: ")?.Trim();
        if (string.IsNullOrEmpty(authorizer)) return Cancelled();
        var authorizerPassword = console.ReadSecret("Authorizing admin password (hidden): ");
        if (authorizerPassword is null) return Cancelled();
        var email = console.ReadLine("New admin email: ")?.Trim();
        if (string.IsNullOrEmpty(email)) return Cancelled();
        var password = console.ReadSecret("New admin password (8-15 characters, hidden): ");
        if (password is null) return Cancelled();
        if (!PasswordPolicy.IsValidLength(password))
        {
            console.WriteLine(PasswordPolicy.LengthErrorMessage);
            return AdminProvisioningCommand.ExitInvalid;
        }
        var confirmation = console.ReadSecret("Confirm new admin password: ");
        if (confirmation is null) return Cancelled();
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            console.WriteLine("The two passwords do not match. Nothing was created.");
            return AdminProvisioningCommand.ExitInvalid;
        }
        var answer = console.ReadLine($"Create an additional ADMIN account for '{email}'? Type YES to continue: ");
        if (!string.Equals(answer?.Trim(), "YES", StringComparison.Ordinal)) return Cancelled();

        try
        {
            var result = await service.ProvisionAsync(authorizer, authorizerPassword, email, password, token).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case AdminProvisioningOutcome.Created:
                    console.WriteLine("Additional admin account created. It must complete the email verification code step at first sign-in.");
                    return AdminProvisioningCommand.ExitCreated;
                case AdminProvisioningOutcome.NotAuthorized:
                    console.WriteLine("The authorizing administrator could not be verified. Nothing was created.");
                    return AdminProvisioningCommand.ExitRefused;
                case AdminProvisioningOutcome.InvalidEmail:
                    console.WriteLine("That is not a valid email address. Nothing was created.");
                    return AdminProvisioningCommand.ExitInvalid;
                case AdminProvisioningOutcome.InvalidPassword:
                    console.WriteLine(PasswordPolicy.LengthErrorMessage);
                    return AdminProvisioningCommand.ExitInvalid;
                case AdminProvisioningOutcome.EmailAlreadyRegistered:
                    console.WriteLine("That email address is already registered. Existing accounts are never promoted by this command. Nothing was changed.");
                    return AdminProvisioningCommand.ExitRefused;
                default:
                    console.WriteLine("Provisioning failed and nothing was created. Check the service is healthy and try again.");
                    return AdminProvisioningCommand.ExitFailed;
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            console.WriteLine("Provisioning failed and nothing was created. Check the service is healthy and try again.");
            return AdminProvisioningCommand.ExitFailed;
        }
    }

    private int Cancelled()
    {
        console.WriteLine("Cancelled. Nothing was created.");
        return AdminProvisioningCommand.ExitInvalid;
    }
}
