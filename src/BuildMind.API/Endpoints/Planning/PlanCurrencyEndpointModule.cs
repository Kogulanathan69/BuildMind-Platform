using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Planning;

namespace BuildMind.API.Endpoints.Planning;

/// <summary>Tells the customer whether a run or a saved plan still matches the current planning inputs.</summary>
public sealed class PlanCurrencyEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);
        var project = apiV1.MapGroup("/projects/{projectId}").WithTags("Plan currency").RequireAuthorization();
        project.MapGet("/plans/{planId}/currency", PlanAsync).WithName("GetPlanCurrency");
        project.MapGet("/generation-jobs/{jobId}/currency", JobAsync).WithName("GetGenerationCurrency");
    }

    private static Task<IResult> PlanAsync(string projectId, string planId, HttpContext context, PlanningAccess access,
        PlanCurrencyService currency, CancellationToken token) =>
        ReadAsync(projectId, planId, context, access, (owner, project, plan) => currency.ForPlanAsync(owner, project, plan, token), token);

    private static Task<IResult> JobAsync(string projectId, string jobId, HttpContext context, PlanningAccess access,
        PlanCurrencyService currency, CancellationToken token) =>
        ReadAsync(projectId, jobId, context, access, (_, project, job) => currency.ForJobAsync(project, job, token), token);

    private static async Task<IResult> ReadAsync(string projectId, string itemId, HttpContext context, PlanningAccess access,
        Func<Guid, Guid, Guid, Task<PlanCurrency?>> read, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(projectId, out var project) || !Guid.TryParse(itemId, out var item)) return CurrentPlanGuard.Problem(404, "NOT_FOUND");
        var (status, actor, _) = await access.AuthorizeAsync(project, token);
        if (status != PlanningStatus.Success) return PlanningEndpointModule.Map(new PlanningResult<object>(status), o => o);
        try
        {
            return await read(actor, project, item) is { } state
                ? Results.Ok(new { current = state.Current, reasons = state.Reasons })
                : CurrentPlanGuard.Problem(404, "NOT_FOUND");
        }
        catch (DependencyFailureException)
        {
            return CurrentPlanGuard.Problem(503, "DEPENDENCY_UNAVAILABLE");
        }
    }
}

/// <summary>
/// Editing, approving and exporting need a plan that still matches the current land, roles, requirements, rules and
/// envelope. The saved revisions stay readable; only actions that would treat an outdated design as current are refused.
/// </summary>
internal static class CurrentPlanGuard
{
    public static RouteHandlerBuilder RequireCurrentPlan(this RouteHandlerBuilder builder) => builder.AddEndpointFilter(async (context, next) =>
    {
        var http = context.HttpContext;
        if (http.RequestServices.GetService<PlanCurrencyService>() is null
            || !Guid.TryParse(http.Request.RouteValues["projectId"]?.ToString(), out var project)
            || !Guid.TryParse(http.Request.RouteValues["planId"]?.ToString(), out var plan))
            return await next(context);
        return await RefusalAsync(http, project, plan, http.RequestAborted) is { } refusal ? refusal : await next(context);
    });

    /// <summary>The refusal for an outdated plan, or null when the action may go on (including "not found", left to the handler).</summary>
    public static async Task<IResult?> RefusalAsync(HttpContext http, Guid project, Guid plan, CancellationToken token)
    {
        var currency = http.RequestServices.GetService<PlanCurrencyService>();
        var access = http.RequestServices.GetService<PlanningAccess>();
        if (currency is null || access is null) return null;
        // Owner check first, so an outsider learns nothing about someone else's plan.
        var (status, actor, _) = await access.AuthorizeAsync(project, token);
        if (status != PlanningStatus.Success) return null;
        try
        {
            return await currency.ForPlanAsync(actor, project, plan, token) is { Current: false } state
                ? Results.Problem(statusCode: 409, type: ProblemDetailsDefaults.GetTypeForCode(PlanCurrency.StaleCode),
                    detail: "This plan was made from earlier land, boundary, requirement or rule information.",
                    extensions: new Dictionary<string, object?>
                    {
                        [ProblemDetailsDefaults.CodeExtension] = PlanCurrency.StaleCode,
                        ["reasons"] = state.Reasons,
                    })
                : null;
        }
        catch (DependencyFailureException)
        {
            return Problem(503, "DEPENDENCY_UNAVAILABLE");
        }
    }

    public static IResult Problem(int status, string code) => Results.Problem(statusCode: status,
        type: ProblemDetailsDefaults.GetTypeForCode(code),
        extensions: new Dictionary<string, object?> { [ProblemDetailsDefaults.CodeExtension] = code });
}
