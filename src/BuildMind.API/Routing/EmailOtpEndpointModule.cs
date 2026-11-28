using BuildMind.API.Errors;
using BuildMind.API.Security;
using BuildMind.Application.Features.Auth.DTOs;
using BuildMind.Application.Features.Auth.Services;
using Microsoft.AspNetCore.Mvc;

namespace BuildMind.API.Routing;

public sealed class EmailOtpEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        var auth = apiV1.MapGroup("/auth").WithTags("Email Verification");
        auth.MapPost("/send-otp", SendAsync).AllowAnonymous().RequireRateLimiting(RateLimitingConfiguration.AuthStrictPolicy);
        auth.MapPost("/resend-otp", SendAsync).AllowAnonymous().RequireRateLimiting(RateLimitingConfiguration.AuthStrictPolicy);
        auth.MapPost("/verify-otp", VerifyAsync).AllowAnonymous().RequireRateLimiting(RateLimitingConfiguration.AuthStrictPolicy);
    }

    private static async Task<IResult> SendAsync(SendEmailOtpRequest request, HttpContext context, [FromServices] EmailOtpService service, CancellationToken cancellationToken)
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        var challengeId = await service.SendAsync(request.Email, request.Password, cancellationToken);
        return Results.Accepted(value: new { challengeId, message = EmailOtpService.GenericResponse });
    }

    private static async Task<IResult> VerifyAsync(VerifyEmailOtpRequest request, HttpContext context, [FromServices] EmailOtpService service, CancellationToken cancellationToken)
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        var verified = await service.VerifyAsync(request.Email, request.Password, request.ChallengeId, request.Code, cancellationToken);
        if (verified) return Results.Ok(new { verified = true });
        var code = ProblemDetailsDefaults.GetDefaultCode(400)!;
        return Results.Problem(statusCode: 400, detail: "Verification could not be completed.", type: ProblemDetailsDefaults.GetTypeForCode(code), extensions: new Dictionary<string, object?> { [ProblemDetailsDefaults.CodeExtension] = code });
    }
}
