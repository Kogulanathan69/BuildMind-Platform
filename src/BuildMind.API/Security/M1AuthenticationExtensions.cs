using System.Threading.RateLimiting;
using BuildMind.API.Routing;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;

namespace BuildMind.API.Security;

public static class M1AuthenticationExtensions
{
    public static bool AddM1AuthenticationApi(
        this WebApplicationBuilder builder)
    {
        var enabled = builder.Configuration
            .GetValue<bool>("Authentication:Enabled");

        if (!enabled)
            return false;

        if (!builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Authentication activation is not approved.");
        }

        if (!builder.Configuration.GetValue<bool>(
            "Database:Enabled"))
        {
            throw new InvalidOperationException(
                "Authentication requires database access.");
        }

        var options = builder.Configuration
            .GetSection(JwtOptions.SectionName)
            .Get<JwtOptions>()
            ?? throw new InvalidOperationException(
                "JWT configuration is missing.");

        options.Validate();

        // STEP 05 decision 3: refresh tokens stay off unless Authentication:RefreshTokens:Enabled is true.
        var refreshTokenOptions = builder.Configuration
            .GetSection(RefreshTokenOptions.SectionName)
            .Get<RefreshTokenOptions>() ?? new RefreshTokenOptions();
        refreshTokenOptions.Validate();

        builder.Services.AddM1Authentication(options, refreshTokenOptions);

        builder.Services
            .AddAuthentication(
                JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwt =>
            {
                jwt.MapInboundClaims = false;
                jwt.SaveToken = false;
                jwt.IncludeErrorDetails = false;

                jwt.TokenValidationParameters =
                    JwtValidationParametersFactory.Create(options);

                jwt.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (!JwtSubjectValidator.IsValid(
                            context.Principal))
                        {
                            context.Fail(
                                "Invalid authentication identity.");
                        }

                        return Task.CompletedTask;
                    }
                };
            });

        builder.Services.AddAuthorization();

        builder.Services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode =
                StatusCodes.Status429TooManyRequests;

            limiter.AddPolicy("M1Authentication", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: context.Connection
                        .RemoteIpAddress?.ToString() ?? "unknown",
                    factory: _ =>
                        new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 5,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));

            // Refresh is called routinely by every open client, so it gets its own, larger budget.
            limiter.AddPolicy(RefreshTokenEndpointModule.RateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: context.Connection
                        .RemoteIpAddress?.ToString() ?? "unknown",
                    factory: _ =>
                        new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 30,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));
        });

        // Profile and project features need the authenticated user, so they are registered only with JWT.
        builder.Services.AddM1Profiles();
        builder.Services.AddM1Projects();

        builder.Services.AddSingleton<
            IApiEndpointModule,
            AuthenticationEndpointModule>();

        builder.Services.AddSingleton<
            IApiEndpointModule,
            ProfileEndpointModule>();

        builder.Services.AddSingleton<
            IApiEndpointModule,
            ProjectEndpointModule>();

        // Session-management endpoints (refresh, logout, logout-all) are not part of the first milestone and stay
        // unregistered until Authentication:RefreshTokens:Enabled is approved. Token-version revocation itself is
        // always active (password reset and replay detection use it).
        if (refreshTokenOptions.Enabled)
        {
            builder.Services.AddSingleton<
                IApiEndpointModule,
                RefreshTokenEndpointModule>();

            builder.Services.AddSingleton<
                IApiEndpointModule,
                LogoutAllEndpointModule>();
        }

        return true;
    }

    /// <summary>
    /// Authentication pipeline: JWT validation, then the per-request account-state check (disabled accounts and
    /// revoked token versions), then authorization, then rate limits.
    /// </summary>
    public static WebApplication UseM1Authentication(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseAuthentication();
        app.UseMiddleware<ActiveSessionMiddleware>();
        app.UseAuthorization();
        app.UseRateLimiter();
        return app;
    }
}