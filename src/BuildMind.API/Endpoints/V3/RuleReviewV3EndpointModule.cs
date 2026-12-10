using System.Text.Json;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.CaptainIntegration.V3;
using Microsoft.AspNetCore.Mvc;
using A = BuildMind.API.Endpoints.Administration.AdministrationEndpointModule;

namespace BuildMind.API.Endpoints.V3;

/// <summary>
/// Administrator review of bm-rule/3.0 versions (WP15). Register = structural check by the Python V3 contract, then an
/// immutable stored payload (UNPUBLISHED). Publish/unpublish = audited, and a version cannot be published by the
/// administrator who registered it. Real (non-synthetic) rules are refused while STEP 8B / G06 is on hold. Nothing here
/// verifies legal currency; the declared reviewer in a payload is shown as declared, not as verified approval.
/// STATUS: IMPLEMENTED_UNVERIFIED.
/// </summary>
public sealed class RuleReviewV3EndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        var rules = apiV1.MapGroup("/admin/v3/rules").WithTags("Admin V3 rules").RequireAuthorization();
        rules.MapGet("", ListAsync);
        rules.MapPost("", RegisterAsync);
        rules.MapPost("/{id:guid}/publish", (Guid id, [FromBody] NoteBody? body, HttpContext c, [FromServices] ICurrentUser u,
            [FromServices] IPrincipalDirectory d, [FromServices] ApprovedRuleVersionStore s, CancellationToken t) => PublicationAsync(id, true, body, c, u, d, s, t));
        rules.MapPost("/{id:guid}/unpublish", (Guid id, [FromBody] NoteBody? body, HttpContext c, [FromServices] ICurrentUser u,
            [FromServices] IPrincipalDirectory d, [FromServices] ApprovedRuleVersionStore s, CancellationToken t) => PublicationAsync(id, false, body, c, u, d, s, t));
    }

    public sealed record NoteBody(string? Note);

    private static Task<IResult> ListAsync(HttpContext context, [FromServices] ICurrentUser user, [FromServices] IPrincipalDirectory directory,
        [FromServices] ApprovedRuleVersionStore store, CancellationToken ct) =>
        A.AsAdmin(context, user, directory, ct, async _ => Results.Ok(await store.ListAsync(ct)));

    private static Task<IResult> RegisterAsync(HttpContext context, [FromBody] JsonElement payload, [FromServices] ICurrentUser user,
        [FromServices] IPrincipalDirectory directory, [FromServices] ApprovedRuleVersionStore store, [FromServices] V3RuleChecker checker,
        CancellationToken ct) =>
        A.AsAdmin(context, user, directory, ct, async principal =>
        {
            if (payload.ValueKind != JsonValueKind.Object) return A.Problem(400, "PAYLOAD_NOT_OBJECT");
            var check = await checker.CheckAsync(payload, ct);
            if (!check.TryGetProperty("valid", out var valid) || !valid.GetBoolean())
                return A.Problem(422, "RULE_PAYLOAD_INVALID", check.GetProperty("errors"));
            var (status, id) = await store.RegisterAsync(payload.GetRawText(), principal.UserId, ct);
            return status switch
            {
                RuleVersionWriteStatus.Written => Results.Created($"/api/v1/admin/v3/rules/{id}", new { id, publication = "UNPUBLISHED" }),
                RuleVersionWriteStatus.Duplicate => A.Problem(409, "RULE_VERSION_EXISTS"),
                RuleVersionWriteStatus.RealRuleActivationOnHold => A.Problem(409, "REAL_RULE_ACTIVATION_ON_HOLD"),
                _ => A.Problem(400, "RULE_PAYLOAD_INVALID"),
            };
        });

    private static Task<IResult> PublicationAsync(Guid id, bool publish, NoteBody? body, HttpContext context, ICurrentUser user,
        IPrincipalDirectory directory, ApprovedRuleVersionStore store, CancellationToken ct) =>
        A.AsAdmin(context, user, directory, ct, async principal =>
        {
            if ((body?.Note?.Length ?? 0) > 500) return A.Problem(400, "NOTE_TOO_LONG");
            return await store.SetPublicationAsync(id, publish, principal.UserId, body?.Note, ct) switch
            {
                RuleVersionWriteStatus.Written => Results.Ok(new { id, publication = publish ? "PUBLISHED" : "UNPUBLISHED" }),
                RuleVersionWriteStatus.NotFound => A.Problem(404, "RULE_VERSION_NOT_FOUND"),
                RuleVersionWriteStatus.SamePersonReview => A.Problem(409, "SECOND_ADMINISTRATOR_REQUIRED"),
                RuleVersionWriteStatus.RealRuleActivationOnHold => A.Problem(409, "REAL_RULE_ACTIVATION_ON_HOLD"),
                _ => A.Problem(409, "PUBLICATION_STATE_CONFLICT"),
            };
        });
}
