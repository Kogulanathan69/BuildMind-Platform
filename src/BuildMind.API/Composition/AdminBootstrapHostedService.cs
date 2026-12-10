namespace BuildMind.API.Composition;

/// <summary>
/// RETIRED. The former "promote an existing self-registered account to ADMIN" bootstrap conflicted with private
/// provisioning (an administrator must never be a public customer account that was later promoted). This service now
/// never changes any account: if the old <c>CaptainIntegration:AdminBootstrap:Email</c> setting is still present it only
/// logs that the setting is ignored and points the operator to <c>provision-admin</c> /
/// <c>provision-additional-admin</c>. The store method remains solely for its existing persistence tests.
/// </summary>
public sealed class AdminBootstrapHostedService(IConfiguration configuration, ILogger<AdminBootstrapHostedService> logger) : IHostedService
{
    public const string EmailKey = "CaptainIntegration:AdminBootstrap:Email";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(configuration[EmailKey]))
            logger.LogWarning("{Key} is retired and ignored: no account is promoted. Use the private operator command 'provision-admin' or 'provision-additional-admin'.", EmailKey);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
