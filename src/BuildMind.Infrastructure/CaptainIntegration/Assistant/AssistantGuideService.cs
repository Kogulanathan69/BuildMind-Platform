using System.Text.Json;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Requirements.Abstractions;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.CaptainIntegration.Assistant;

public sealed record AssistantAskRequest(
    string? Message, Guid? ProjectId, Guid? PlanId, string? Page, string? Language, IReadOnlyList<AssistantTurnMessage>? History);

public enum AssistantAskKind { Reply, Fallback, NotFound, Invalid }

public sealed record AssistantAskResult(
    AssistantAskKind Kind, string Reply = "", IReadOnlyList<AssistantOption>? Options = null, string? FallbackReason = null,
    string? Model = null, int Tokens = 0, long? PlanVersion = null);

/// <summary>
/// BuildMind AI outside the Design Studio. Strictly read-only: it can answer but never proposes, previews or applies a change.
/// Ownership is checked BEFORE anything is read or sent. The model receives FACTS assembled here from the caller's own stored
/// data (page, lifecycle stage, land size, requirements, saved plan): never names, addresses, coordinates or identifiers.
/// The page name is looked up in a fixed list, so client text never becomes a fact.
/// </summary>
public sealed class AssistantGuideService(
    IProjectRepository projects, IProjectLifecycleReader lifecycle, ILandRevisionStore lands, IRequirementRevisionRepository requirements,
    IPlanCatalog catalog, IPlanRevisionStore revisions, AssistantLlmClient llm, ILogger<AssistantGuideService> logger)
{
    private const int MaxMessage = 500;

    public async Task<AssistantAskResult> AskAsync(Guid actor, AssistantAskRequest request, CancellationToken token)
    {
        var message = (request.Message ?? "").Trim();
        if (message.Length is 0 or > MaxMessage) return new(AssistantAskKind.Invalid);
        if (actor == Guid.Empty) return new(AssistantAskKind.NotFound);

        var facts = new Dictionary<string, object?>
        {
            ["currentPage"] = Pages.GetValueOrDefault(request.Page ?? "", "A BuildMind page."),
            ["productFacts"] = AssistantTurnService.ProductFacts,
            ["customerJourney"] = Journey,
        };
        long? planVersion = null;
        if (request.ProjectId is { } projectId)
        {
            if (await projects.GetByIdAndOwnerAsync(projectId, actor, token).ConfigureAwait(false) is null)
                return new(AssistantAskKind.NotFound);
            planVersion = await AddProjectAsync(facts, projectId, request.PlanId, token).ConfigureAwait(false);
        }
        else
        {
            facts["projectCount"] = (await projects.GetByOwnerIdAsync(actor, token).ConfigureAwait(false)).Count;
            facts["projectContext"] = "No project is open on this page.";
        }
        if (AssistantTurnService.ReplyLanguage(request.Language) is { } language) facts["preferredReplyLanguage"] = language;

        if (!llm.Enabled) return new(AssistantAskKind.Fallback, FallbackReason: "AI_NOT_CONFIGURED");
        var result = await llm.GuideAsync(JsonSerializer.Serialize(facts), request.History ?? [], message, token).ConfigureAwait(false);
        logger.LogInformation("BuildMind AI page answer {Status}", result.Status);
        if (result.Status != AssistantLlmStatus.Ok || result.Intent is null)
            return new(AssistantAskKind.Fallback, FallbackReason: AssistantTurnService.FallbackCode(result.Status));
        // This route can only talk. Whatever the model asked for, no instruction ever leaves it.
        var intent = result.Intent.Action == "propose"
            ? result.Intent with { Action = "answer", Reply = "I only answer questions on this page, so nothing was changed. Open the plan in Design Studio to preview that change, then apply or reject it." }
            : result.Intent;
        var outcome = AssistantResolver.Resolve(intent, []);
        return new(AssistantAskKind.Reply, outcome.Reply, outcome.Options, Model: llm.Model, Tokens: result.Tokens, PlanVersion: planVersion);
    }

    /// <summary>Adds the caller's own saved project data and returns the version of the plan used, if any.</summary>
    private async Task<long?> AddProjectAsync(Dictionary<string, object?> facts, Guid projectId, Guid? requestedPlan, CancellationToken token)
    {
        var view = await lifecycle.GetAsync(projectId, token).ConfigureAwait(false);
        facts["projectProgress"] = new
        {
            stage = view.Stage,
            done = view.Milestones.Where(m => m.Satisfied).Select(m => m.Code),
            notDone = view.Milestones.Where(m => !m.Satisfied).Select(m => m.Code),
            nextActions = view.NextActions,
            outOfDate = view.Stale,
        };
        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        facts["land"] = land is null
            ? "No land boundary has been saved yet."
            : new { areaM2 = Math.Round(land.AreaM2, 1), perimeterM = land.PerimeterM is { } p ? Math.Round(p, 1) : (double?)null, edges = land.EdgeCount, measurementBasis = land.MeasurementBasis };
        var required = await requirements.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        facts["customerRequirements"] = required is null ? "No home requirements have been saved yet." : AssistantTurnService.RequirementFacts(required);

        var plans = (await catalog.ListAsync(projectId, token).ConfigureAwait(false)).Where(p => p.HeadRevisionId is not null).ToArray();
        var chosen = plans.FirstOrDefault(p => p.PlanId == requestedPlan)
                     ?? plans.OrderByDescending(p => p.Confirmation is not null).ThenByDescending(p => p.HeadCreatedAtUtc).FirstOrDefault();
        facts["savedPlan"] = "No floor plan has been saved yet.";
        if (chosen is null) return null;
        var head = await revisions.GetCurrentAsync(projectId, chosen.PlanId, token).ConfigureAwait(false);
        if (head is null) return null;
        PlanGeometryDto? geometry;
        try { geometry = JsonSerializer.Deserialize<PlanGeometryDto>(head.GeometryJson, PlanEditorJson.StrictOptions); }
        catch (JsonException) { geometry = null; }
        if (geometry is null || geometry.Floors.Count == 0)
        {
            facts["savedPlan"] = "A floor plan is saved but its details could not be read.";
            return head.VersionNumber;
        }
        var plan = AssistantTurnService.PlanFacts(geometry, head.Validation, selected: null);
        plan["revision"] = head.VersionNumber;
        plan["confirmedByCustomer"] = chosen.Confirmation is not null;
        plan["savedPlanCount"] = plans.Length;
        facts["savedPlan"] = plan;
        return head.VersionNumber;
    }

    private static readonly string[] Journey =
    [
        "1 Create a project.", "2 Land & Location: place the pin and confirm the boundary.", "3 Home Requirements: floors and rooms.",
        "4 AI Layouts: generate and compare options, then choose one.", "5 Design Studio: refine the plan; every change is previewed and needs Apply or Reject.",
        "6 Confirm the plan.", "7 Reports & Drawings: create the preliminary report and download drawings.", "8 Optional architect review.",
        "Project Gallery shows the project's drawings and illustrative references. Regulation Evidence shows the sources behind planning checks.",
    ];

    private static readonly Dictionary<string, string> Pages = new(StringComparer.Ordinal)
    {
        ["dashboard"] = "Dashboard: the customer's active projects and the next step for each.",
        ["projects"] = "My projects: every project with its next step; archive, restore and transfer are in each card's menu.",
        ["start"] = "Create project: name a new residential home project.",
        ["project"] = "Project Overview: the journey stages and the recommended next step of this project.",
        ["land"] = "Land & Location: find the property, place the pin, define the boundary and confirm it.",
        ["survey"] = "Survey plan: upload a survey plan as PDF or image and review the extracted values.",
        ["requirements"] = "Home Requirements: choose floors, rooms and extra spaces, then save.",
        ["generation"] = "AI Layouts: generate layout options from the confirmed land and saved requirements, compare and choose one.",
        ["plan"] = "Design Studio: view and refine the floor plan with previewed changes.",
        ["reports"] = "Reports & Drawings: create the preliminary report from the confirmed design and download drawings (PDF, SVG, DXF).",
        ["completion"] = "Project summary: the confirmed floor plan, project facts and the status of each deliverable.",
        ["gallery"] = "Project Gallery: the project's drawings and illustrative reference images, with filters. References are not generated from the plan.",
        ["regulations"] = "Regulation Evidence: the sources behind each planning check, for preliminary reference only.",
        ["review"] = "Architect review: optionally ask a registered architect to review the report.",
        ["profile"] = "Account: profile, password, plans, credits and notifications.",
    };
}
