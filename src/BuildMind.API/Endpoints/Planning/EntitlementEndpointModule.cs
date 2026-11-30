using System.Text.Json;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Reports.Services;
using P = BuildMind.API.Endpoints.Planning.PlanningEndpointModule;

namespace BuildMind.API.Endpoints.Planning;

/// <summary>D314 subscription plans, entitlement status, checkout activation, and admin entitlement grants.</summary>
public sealed class EntitlementEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);

        var subs = apiV1.MapGroup("/subscriptions").WithTags("Subscriptions and Entitlements");
        subs.MapGet("/plans", (HttpContext c, EntitlementService service) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { plans = service.GetPlans() });
        }).AllowAnonymous().Produces(200);

        subs.MapPost("/checkout", CheckoutAsync)
            .RequireAuthorization()
            .Accepts<CheckoutRequest>("application/json")
            .Produces<UserEntitlementView>(200);

        apiV1.MapGet("/users/me/entitlement", GetMyEntitlementAsync)
            .WithTags("Subscriptions and Entitlements")
            .RequireAuthorization()
            .Produces<UserEntitlementView>(200);

        apiV1.MapPost("/admin/users/{userId}/entitlements", AdminGrantAsync)
            .WithTags("Admin")
            .RequireAuthorization()
            .Accepts<AdminGrantEntitlementRequest>("application/json")
            .Produces<UserEntitlementView>(200);
    }

    private static async Task<IResult> GetMyEntitlementAsync(
        HttpContext context, ICurrentUser user, EntitlementService service, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        return MapResult(await service.GetMyEntitlementAsync(actor, token).ConfigureAwait(false));
    }

    private static async Task<IResult> CheckoutAsync(
        HttpContext context, ICurrentUser user, EntitlementService service, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        var body = await P.ReadAsync<CheckoutRequest>(context, token).ConfigureAwait(false);
        if (body.Failure is not null) return body.Failure;
        return MapResult(await service.CheckoutAsync(actor, body.Value!.PlanCode, body.Value.PaymentReference, token)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> AdminGrantAsync(
        string userId, HttpContext context, ICurrentUser user, IPrincipalDirectory principals,
        EntitlementService service, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!user.IsAuthenticated || user.UserId is not { } adminActor) return Problem(401, "UNAUTHENTICATED");
        var principal = await principals.GetAsync(adminActor, token).ConfigureAwait(false);
        if (principal is null || !principal.IsActive) return Problem(401, "UNAUTHENTICATED");
        if (!principal.IsAdmin) return Problem(403, "PERMISSION_DENIED");
        if (!P.TryId(userId, out var targetUserId)) return Problem(400, "INVALID_USER_ID");

        var body = await P.ReadAsync<AdminGrantEntitlementRequest>(context, token).ConfigureAwait(false);
        if (body.Failure is not null) return body.Failure;
        var r = body.Value!;
        return MapResult(await service.AdminGrantAsync(
                adminActor, targetUserId, r.PlanCode, r.RemainingReportCredits, r.DurationDays, r.Reason, token)
            .ConfigureAwait(false));
    }

    private static IResult MapResult(EntitlementResult<UserEntitlementView> result) =>
        result.Status switch
        {
            EntitlementActionStatus.Success => Results.Ok(result.Value),
            EntitlementActionStatus.Unauthenticated => Problem(401, result.Code ?? "UNAUTHENTICATED"),
            EntitlementActionStatus.InvalidRequest => Problem(400, result.Code ?? "INVALID_REQUEST"),
            EntitlementActionStatus.NotFound => Problem(404, result.Code ?? "NOT_FOUND"),
            EntitlementActionStatus.PaymentRequired => Problem(402, result.Code ?? "ENTITLEMENT_REQUIRED"),
            EntitlementActionStatus.ProviderNotConfigured => Problem(503, result.Code ?? "PAYMENT_PROVIDER_NOT_CONFIGURED"),
            EntitlementActionStatus.Conflict => Problem(409, result.Code ?? "CONFLICT"),
            _ => Problem(500, "INTERNAL_ERROR"),
        };

    private static IResult Problem(int status, string code) =>
        Results.Problem(
            statusCode: status,
            type: ProblemDetailsDefaults.GetTypeForCode(code),
            extensions: new Dictionary<string, object?> { [ProblemDetailsDefaults.CodeExtension] = code });
}

public sealed record CheckoutRequest(string? PlanCode, string? PaymentReference);
public sealed record AdminGrantEntitlementRequest(string? PlanCode, int? RemainingReportCredits, int? DurationDays, string? Reason);
