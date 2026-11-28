using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Infrastructure.Identity;

public static class EmailOtpServiceCollectionExtensions
{
    public static IServiceCollection AddEmailOtp(this IServiceCollection services, EmailOtpKey key, EmailOtpSmtpOptions smtp)
    {
        smtp.Validate();
        services.TryAddSingleton(key);
        services.TryAddSingleton(smtp);
        services.TryAddScoped<IEmailOtpRepository, EmailOtpRepository>();
        services.TryAddScoped<IEmailOtpSender, SmtpEmailOtpSender>();
        services.TryAddScoped<EmailOtpService>();
        return services;
    }
}
