using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Services;

namespace BuildMind.Application.Features.Requirements.Integration;

// Isolated diagnostic candidate only. Inputs MUST ultimately come from a single authorized
// authoritative observation. No assertion here establishes ownership, provenance, or dispatch authority.
public static class M5CrossMemberReadinessCandidate
{
    public static async Task<IReadOnlyList<string>> InspectGenerationAsync(Guid projectId, Guid actorId,
        long projectRevision, RequirementReadinessContext? context, GenerationInputDto? input,
        RegulatoryConstraintPack? pack, IReadOnlyCollection<RegulatoryConstraintKind> mandatoryKinds,
        TimeProvider clock, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await new RequirementReadinessService(new Snapshot(context), clock)
            .GetAsync(projectId, actorId, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.Status != RequirementReadinessStatus.Ready || result.Snapshot is null)
            return result.DiagnosticCodes.ToArray();

        var codes = new List<string>();
        var snapshot = result.Snapshot;
        if (projectRevision <= 0 || projectRevision > ConstraintBinding.MaxProjectRevision)
            codes.Add("PROJECT_REVISION_INVALID");
        if (input is null) codes.Add("M6_INPUT_UNAVAILABLE");
        else
        {
            if (input.ProjectId != projectId) codes.Add("M6_PROJECT_MISMATCH");
            if (input.LandRevisionId != snapshot.LandRevisionId) codes.Add("M2_LAND_REVISION_MISMATCH");
            if (input.RequirementsRevisionId != snapshot.RequirementsRevisionId) codes.Add("M5_REQUIREMENTS_REVISION_MISMATCH");
            try { GenerationContractValidation.Validate(input); }
            catch (GenerationContractException) { codes.Add("M6_INPUT_INVALID"); }
            if (input.RoomProgram is null || input.RoomProgram.CatalogueVersion != snapshot.Requirements.CatalogueVersion)
                codes.Add("M6_CATALOGUE_MISMATCH");
            // Existing M6 draft accepts only a synthetic catalogue. No real dispatch is authorized.
            if (input.RoomProgram?.CatalogueVersion == GenerationSchemas.RoomCatalogue)
                codes.Add("M6_SYNTHETIC_CATALOGUE_BLOCKED");
        }
        if (pack is not null && pack.Binding != new ConstraintBinding(projectId, projectRevision,
            snapshot.LandRevisionId, snapshot.RequirementsRevisionId))
            codes.Add("M7_REVISION_BINDING_MISMATCH");
        var evidence = ConstraintEvidenceGate.Assess(pack, mandatoryKinds, allowSynthetic: false);
        if (!evidence.PermitsFeasible) codes.Add("M7_EVIDENCE_NOT_REVIEWED");
        if (pack is not null && !pack.Complete) codes.Add("M7_PACK_INCOMPLETE");
        if (input?.RegulatoryEvidence is { } mapped &&
            (mapped.Status != evidence.RegulatoryEvidenceStatus || mapped.RuleSetVersion != evidence.RuleSetVersion))
            codes.Add("M6_M7_EVIDENCE_MISMATCH");
        // Even matching metadata cannot prove pack authenticity, mapping correctness or atomic freshness.
        codes.Add("AUTHORITATIVE_GENERATION_DISPATCH_NOT_IMPLEMENTED");
        token.ThrowIfCancellationRequested();
        return codes.AsReadOnly();
    }

    // Downstream report-source diagnostic, never a generation prerequisite or report authorization.
    public static IReadOnlyList<string> InspectReportBinding(Guid projectId, ApplicableInputRevisions? inputs,
        PlanRevisionSnapshot? currentPlan, PlanConfirmationSnapshot? confirmation)
    {
        var codes = new List<string>();
        if (projectId == Guid.Empty || inputs is null || inputs.LandRevisionId == Guid.Empty || inputs.RequirementsRevisionId == Guid.Empty)
            codes.Add("M2_M5_CURRENT_INPUTS_UNAVAILABLE");
        if (currentPlan is null || confirmation is null)
            codes.Add("M3_CONFIRMATION_UNAVAILABLE");
        else
        {
            if (currentPlan.ProjectId != projectId || confirmation.ProjectId != projectId ||
                currentPlan.PlanId == Guid.Empty || currentPlan.RevisionId == Guid.Empty || confirmation.ConfirmationId == Guid.Empty ||
                confirmation.PlanId != currentPlan.PlanId || confirmation.ConfirmedRevisionId != currentPlan.RevisionId)
                codes.Add("M3_CONFIRMATION_BINDING_MISMATCH");
            if (inputs is not null && (currentPlan.LandRevisionId != inputs.LandRevisionId || currentPlan.RequirementsRevisionId != inputs.RequirementsRevisionId))
                codes.Add("M3_STALE_INPUTS");
            if (string.IsNullOrWhiteSpace(currentPlan.GeometryHash) || confirmation.GeometryHash != currentPlan.GeometryHash ||
                currentPlan.Validation is null || confirmation.ValidationId == Guid.Empty ||
                confirmation.ValidationId != currentPlan.Validation.ValidationId || currentPlan.Validation.GeometryHash != currentPlan.GeometryHash)
                codes.Add("M3_M6_VALIDATION_BINDING_MISMATCH");
            if (currentPlan.Validation is null || !currentPlan.Validation.GeometryValid || currentPlan.Validation.HasBlockingIssues)
                codes.Add("M6_BLOCKING_VALIDATION");
        }
        codes.Add("AUTHORITATIVE_REPORT_ACCEPTANCE_NOT_IMPLEMENTED");
        return codes.AsReadOnly();
    }

    private sealed class Snapshot(RequirementReadinessContext? context) : IRequirementReadinessContextProvider
    {
        public Task<RequirementReadinessContext?> GetAsync(Guid projectId, Guid authenticatedUserId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(context);
        }
    }
}
