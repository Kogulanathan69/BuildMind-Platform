using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.CaptainIntegration.Assistant;

public sealed record AssistantTurnRequest(
    Guid? ExpectedBaseRevisionId, string? Message, Guid? SelectedRoomId, IReadOnlyList<AssistantTurnMessage>? History, Guid? CandidateId = null,
    string? Language = null, bool ReadOnly = false);

public enum AssistantTurnKind { Reply, Propose, Fallback, NotFound, Stale, Invalid }

public sealed record AssistantTurnResult(AssistantTurnKind Kind, AssistantOutcome? Outcome = null, string? FallbackReason = null, string? Model = null, int Tokens = 0);

/// <summary>
/// One conversational turn. Ownership and the base revision are checked BEFORE anything is sent to the provider, so an
/// unauthorised or stale caller never reaches it. The model is given FACTS computed here from the stored plan (sizes,
/// areas, neighbours, validation state, the customer's requirements and, when asked about a pending edit, the measured
/// effect of that stored candidate); its understanding is validated by <see cref="AssistantResolver"/>. A proposal is
/// returned only as a canonical instruction for the existing refinement engine, which still previews, validates and stores
/// an unapplied candidate. Any provider problem returns <see cref="AssistantTurnKind.Fallback"/> with a reason code.
/// Logs carry outcome codes only.
/// </summary>
public sealed class AssistantTurnService(
    IProjectOwnershipGate ownership, IPlanRevisionStore revisions, IRequirementRevisionRepository requirements, AssistantLlmClient llm,
    ICandidatePreviewStore candidates, ILogger<AssistantTurnService> logger)
{
    private const int MaxMessage = 500;

    public async Task<AssistantTurnResult> TurnAsync(Guid projectId, Guid planId, Guid actor, AssistantTurnRequest request, CancellationToken token)
    {
        var result = await RunAsync(projectId, planId, actor, request, refusal: null, token).ConfigureAwait(false);
        logger.LogInformation("Design Assistant turn {Kind} {Reason} {Intent}", result.Kind, result.FallbackReason ?? "-", result.Outcome?.Kind.ToString() ?? "-");
        return result;
    }

    /// <summary>
    /// The planner refused what the customer asked. The model explains the planner's own code and reasons, in the customer's
    /// language, and may suggest a smaller change. Returns null when the model cannot be used (the caller keeps its own text).
    /// </summary>
    public async Task<string?> ExplainRefusalAsync(Guid projectId, Guid planId, Guid actor, AssistantTurnRequest request,
        string code, IReadOnlyList<(string Code, string Message)> reasons, CancellationToken token)
    {
        var refusal = new { code, reasons = reasons.Select(r => new { code = r.Code, message = r.Message }) };
        var result = await RunAsync(projectId, planId, actor, request, refusal, token).ConfigureAwait(false);
        logger.LogInformation("Design Assistant refusal explanation {Kind} {Reason}", result.Kind, result.FallbackReason ?? "-");
        return result.Kind == AssistantTurnKind.Reply && result.Outcome is { Reply.Length: > 0 } o ? o.Reply : null;
    }

    private async Task<AssistantTurnResult> RunAsync(Guid projectId, Guid planId, Guid actor, AssistantTurnRequest request, object? refusal, CancellationToken token)
    {
        var message = (request.Message ?? "").Trim();
        if (message.Length is 0 or > MaxMessage || request.ExpectedBaseRevisionId is not { } expected || expected == Guid.Empty)
            return new(AssistantTurnKind.Invalid);
        if (actor == Guid.Empty || !await ownership.OwnsProjectAsync(projectId, actor, token).ConfigureAwait(false))
            return new(AssistantTurnKind.NotFound);
        var head = await revisions.GetCurrentAsync(projectId, planId, token).ConfigureAwait(false);
        if (head is null) return new(AssistantTurnKind.NotFound);
        if (head.RevisionId != expected) return new(AssistantTurnKind.Stale);
        if (!llm.Enabled) return new(AssistantTurnKind.Fallback, FallbackReason: "AI_NOT_CONFIGURED");

        PlanGeometryDto? geometry;
        try { geometry = JsonSerializer.Deserialize<PlanGeometryDto>(head.GeometryJson, PlanEditorJson.StrictOptions); }
        catch (JsonException) { geometry = null; }
        if (geometry is null || geometry.Floors.Count == 0) return new(AssistantTurnKind.Fallback, FallbackReason: "PLAN_UNREADABLE");

        var allRooms = geometry.Floors.SelectMany(f => f.Rooms).ToArray();
        var selected = request.SelectedRoomId is { } id ? allRooms.FirstOrDefault(r => r.Id == id)?.Id : null;
        var rooms = allRooms.Select(r =>
        {
            var b = Bounds.Of(r);
            return new AssistantRoom(r.Name, r.Type, Math.Round(b.Width, 2), Math.Round(b.Depth, 2), r.Id == selected);
        }).ToArray();

        var facts = PlanFacts(geometry, head.Validation, selected);
        facts["customerRequirements"] = await RequirementsAsync(projectId, head.RequirementsRevisionId, token).ConfigureAwait(false);
        if (await PendingEffectAsync(projectId, planId, actor, head, allRooms, request.CandidateId, token).ConfigureAwait(false) is { } effect)
            facts["pendingProposalEffect"] = effect;
        if (refusal is not null) facts["engineRefusal"] = refusal;
        if (ReplyLanguage(request.Language) is { } language) facts["preferredReplyLanguage"] = language;
        // Product questions (for example during a project presentation) are answered only from this verified list.
        if (request.ReadOnly) facts["productFacts"] = ProductFacts;

        var result = await llm.InterpretAsync(JsonSerializer.Serialize(facts), request.History ?? [], message, token).ConfigureAwait(false);
        if (result.Status != AssistantLlmStatus.Ok || result.Intent is null)
            return new(AssistantTurnKind.Fallback, FallbackReason: FallbackCode(result.Status));
        // While explaining a refusal the model may only talk; it can never turn that into a new proposal.
        var intent = refusal is not null && result.Intent.Action == "propose" ? result.Intent with { Action = "answer" } : result.Intent;
        // A presentation or viva question never creates a proposal.
        if (request.ReadOnly && intent.Action == "propose")
            intent = intent with { Action = "answer", Reply = "I only answer questions here, so nothing was changed. Use the Design Assistant outside the presentation to preview that change." };
        var outcome = AssistantResolver.Resolve(intent, rooms);
        return new(outcome.Kind == AssistantOutcomeKind.Propose ? AssistantTurnKind.Propose : AssistantTurnKind.Reply, outcome, Model: llm.Model, Tokens: result.Tokens);
    }

    /// <summary>The measured facts of one saved plan: sizes, areas, neighbours and validation state. No identifiers.</summary>
    internal static Dictionary<string, object?> PlanFacts(PlanGeometryDto geometry, PlanValidationReferenceDto validation, Guid? selected)
    {
        var allRooms = geometry.Floors.SelectMany(f => f.Rooms).ToArray();
        return new Dictionary<string, object?>
        {
            ["floors"] = geometry.Floors.Count,
            ["areas"] = PlanAreas.Of(geometry.Floors),
            ["measurementBasis"] = "widthM and depthM are measured to wall centre lines. netAreaM2 is the usable floor area inside the walls (what the floor plan shows). grossFloorAreaM2 includes walls. Never add or compare figures with different bases.",
            ["rooms"] = allRooms.Select(r =>
            {
                var b = Bounds.Of(r);
                return new
                {
                    name = r.Name, type = r.Type, widthM = Math.Round(b.Width, 2), depthM = Math.Round(b.Depth, 2),
                    netAreaM2 = Math.Round(PlanAreas.NetClearArea(geometry.Floors.First(f => f.Rooms.Any(x => x.Id == r.Id)), r), 1), selected = r.Id == selected,
                    sharesWallWith = allRooms.Where(o => o.Id != r.Id && Bounds.Touch(b, Bounds.Of(o))).Select(o => o.Name),
                };
            }),
            ["selectedRoom"] = allRooms.FirstOrDefault(r => r.Id == selected)?.Name,
            ["planRoomCountsByType"] = allRooms.GroupBy(r => r.Type).ToDictionary(g => g.Key, g => g.Count()),
            ["planValidation"] = new
            {
                geometryValid = validation.GeometryValid, requirementsMatch = validation.RequirementsMatch,
                regulatoryEvidenceStatus = validation.RegulatoryEvidenceStatus, hasBlockingIssues = validation.HasBlockingIssues,
                note = "Validation is done by the BuildMind planner. Regulatory evidence on this plan is preliminary.",
            },
                    };
    }

    internal static string? ReplyLanguage(string? code) => code switch
    {
        "en" => "English", "ta" => "Tamil (Tamil script)", "tanglish" => "Tanglish (Tamil in English letters)", _ => null,
    };

    internal static string FallbackCode(AssistantLlmStatus status) => status switch
    {
        AssistantLlmStatus.NotConfigured => "AI_NOT_CONFIGURED",
        AssistantLlmStatus.RateLimited => "AI_RATE_LIMITED",
        AssistantLlmStatus.Timeout => "AI_TIMEOUT",
        AssistantLlmStatus.InvalidResponse => "AI_INVALID_RESPONSE",
        AssistantLlmStatus.AuthFailed => "AI_AUTH_FAILED",
        _ => "AI_UNAVAILABLE",
    };

    internal static readonly string[] ProductFacts =
    [
        "Problem: home-planning customers struggle to turn a survey plan and their needs into a feasible house layout before engaging professionals.",
        "BuildMind lets a customer upload a survey plan, review the extracted values, assign boundary roles and compute a buildable envelope.",
        "The customer enters room requirements and a capacity check says whether they fit.",
        "A deterministic Python architectural engine generates alternative layouts and validates geometry; the language model does not generate geometry.",
        "The language model (OpenAI) only interprets messages and explains facts; the planner decides feasibility, and every change needs the customer's explicit Apply.",
        "An invalid change is refused by the planner with a reason and the saved plan stays unchanged.",
        "Saved plan revisions, architectural drawings (SVG, DXF, PDF), reports and a conceptual 3D view are available.",
        "Regulatory documents are retrieved as evidence, but evidence is preliminary and unverified: BuildMind does not grant approval; real regulatory rules are not activated.",
        "Limitations: concept design only, no structural, services or cost engineering, not construction-ready; architect and authority review is required.",
        "Future scope: verified regulation rules after expert approval, deeper architect review and richer visualisation.",
    ];

    /// <summary>The measured effect of the customer's pending (stored, unapplied) edit on each room, or null when there is none for them.</summary>
    private async Task<object?> PendingEffectAsync(Guid projectId, Guid planId, Guid actor, PlanRevisionSnapshot head, RoomDto[] before,
        Guid? candidateId, CancellationToken token)
    {
        if (candidateId is not { } cid) return null;
        try
        {
            var candidate = await candidates.GetAsync(cid, token).ConfigureAwait(false);
            if (candidate is null || candidate.ProjectId != projectId || candidate.PlanId != planId || candidate.OwnerId != actor
                || candidate.BaseRevisionId != head.RevisionId || candidate.Status != CandidatePreviewStatus.Pending) return null;
            var after = JsonSerializer.Deserialize<PlanGeometryDto>(candidate.GeometryJson, PlanEditorJson.StrictOptions);
            if (after is null) return null;
            var afterRooms = after.Floors.SelectMany(f => f.Rooms).ToDictionary(r => r.Id);
            var changes = before.Where(r => afterRooms.ContainsKey(r.Id)).Select(r =>
            {
                var b0 = Bounds.Of(r);
                var b1 = Bounds.Of(afterRooms[r.Id]);
                return (r.Name, b0, b1);
            }).Where(c => Math.Abs(c.b0.Width - c.b1.Width) > 0.004 || Math.Abs(c.b0.Depth - c.b1.Depth) > 0.004
                          || Math.Abs(c.b0.MinX - c.b1.MinX) > 0.004 || Math.Abs(c.b0.MinY - c.b1.MinY) > 0.004)
                .Select(c => new
                {
                    room = c.Name,
                    beforeM = $"{c.b0.Width:0.00} x {c.b0.Depth:0.00}", afterM = $"{c.b1.Width:0.00} x {c.b1.Depth:0.00}",
                    areaChangeM2 = Math.Round(c.b1.Width * c.b1.Depth - c.b0.Width * c.b0.Depth, 2),
                    moved = Math.Abs(c.b0.MinX - c.b1.MinX) > 0.004 || Math.Abs(c.b0.MinY - c.b1.MinY) > 0.004,
                }).ToArray();
            return new
            {
                note = "Measured by the server from the stored, not yet applied preview. Nothing is saved until the customer applies it.",
                geometryValid = candidate.Validation.GeometryValid, requirementsMatch = candidate.Validation.RequirementsMatch,
                changedRooms = changes,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    internal static object RequirementFacts(BuildMind.Domain.Entities.RequirementRevision revision)
    {
        var content = revision.Content;
        return new
            {
                floors = content.FloorCount,
                rooms = content.GroundFloorRooms.Select(r => new { type = r.RoomType, count = r.Count }),
                additionalSpaces = content.AdditionalSpaces.Select(a => a.Option),
                relationships = content.Relationships.Select(r => $"{r.SourceRoomType} {r.Kind} {r.TargetRoomType}"),
            };
    }

    /// <summary>The customer's own requirements for this revision (floor count, room counts, extras), or null when unreadable.</summary>
    private async Task<object?> RequirementsAsync(Guid projectId, Guid revisionId, CancellationToken token)
    {
        try
        {
            var revision = await requirements.GetAsync(projectId, revisionId, token).ConfigureAwait(false);
            if (revision is null) return null;
            return RequirementFacts(revision);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }

    /// <summary>Axis-aligned bounds of a room (plans are rectilinear; the planner owns exact geometry).</summary>
    private readonly record struct Bounds(double MinX, double MaxX, double MinY, double MaxY)
    {
        public double Width => MaxX - MinX;
        public double Depth => MaxY - MinY;

        public static Bounds Of(RoomDto room)
        {
            var xs = room.Polygon.Select(p => p.X).ToArray();
            var ys = room.Polygon.Select(p => p.Y).ToArray();
            return new(xs.Min(), xs.Max(), ys.Min(), ys.Max());
        }

        /// <summary>Two rooms share a wall when their edges meet and overlap by more than 0.3 m.</summary>
        public static bool Touch(Bounds a, Bounds b)
        {
            const double tol = 0.06, minOverlap = 0.3;
            var yOverlap = Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY);
            var xOverlap = Math.Min(a.MaxX, b.MaxX) - Math.Max(a.MinX, b.MinX);
            return ((Math.Abs(a.MaxX - b.MinX) < tol || Math.Abs(b.MaxX - a.MinX) < tol) && yOverlap > minOverlap)
                   || ((Math.Abs(a.MaxY - b.MinY) < tol || Math.Abs(b.MaxY - a.MinY) < tol) && xOverlap > minOverlap);
        }
    }
}
