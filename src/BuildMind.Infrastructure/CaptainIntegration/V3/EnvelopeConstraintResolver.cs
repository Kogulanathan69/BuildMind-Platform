using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.PlanV3;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration.V3;

/// <summary>
/// Plan checks (selection, edit, approval, export) use the same envelope as generation: per-edge setbacks from the reviewed
/// roles and published rules, plus its footprint, floor-area and storey limits. When that envelope cannot be established
/// the check is marked unresolved, which blocks it; no flat fallback setback stands in. Without the V3 engine the
/// previously configured resolver answers unchanged.
/// </summary>
internal sealed class EnvelopeConstraintResolver(
    IApplicableRegulatoryConstraintResolver published, IV3GenerationContextProvider context, IPlanningComputeClient compute)
    : IApplicableRegulatoryConstraintResolver
{
    public async Task<ResolvedRegulatoryProfile> ResolveAsync(Guid projectId, LandRevision land, GenerationPolicy? policy,
        CancellationToken cancellationToken, int floorCount = 1)
    {
        var configured = await published.ResolveAsync(projectId, land, policy, cancellationToken, floorCount).ConfigureAwait(false);
        var probe = PlanCurrencyService.EnvelopeProbe(land, floorCount);
        if (await context.GetAsync(probe, cancellationToken).ConfigureAwait(false) is not { } v3)
            return configured;

        var limits = await compute.EnvelopeLimitsAsync(probe, v3, cancellationToken).ConfigureAwait(false);
        var jurisdiction = v3.Regulation.JurisdictionId;
        var own = configured.Constraints;
        if (limits is null)
            return new(new ApplicableRegulatoryConstraintsDto(jurisdiction, own?.ConstraintSetVersion, false,
                UnresolvedCategories: [PlanCurrencyReasons.EnvelopeNotEstablished]), null, configured.RuleSetVersion);

        var area = land.AreaM2;
        var coverage = limits.MaxFootprintM2 is { } footprint && area > 0 ? footprint / area * 100 : (double?)null;
        var ratio = limits.MaxGrossFloorAreaM2 is { } gross && area > 0 ? gross / area : (double?)null;
        var constraints = (own ?? new ApplicableRegulatoryConstraintsDto(jurisdiction, null, false)) with
        {
            MaxPlotCoveragePercent = Tightest(own?.MaxPlotCoveragePercent, coverage),
            MaxFloorAreaRatio = Tightest(own?.MaxFloorAreaRatio, ratio),
            MaxFloors = (int?)Tightest(own?.MaxFloors, limits.MaxFloors),
        };
        var setbacks = configured.MappedEdgeSetbacksM is { } mapped && mapped.Count == limits.EdgeSetbacksM.Count
            ? limits.EdgeSetbacksM.Zip(mapped, Math.Max).ToArray()
            : limits.EdgeSetbacksM;
        // Without published rules, a jurisdiction or any limit there is nothing to check beyond the setbacks.
        var nothingApplies = own is null && jurisdiction is null && coverage is null && ratio is null && limits.MaxFloors is null;
        return new(nothingApplies ? null : constraints, setbacks, configured.RuleSetVersion);
    }

    private static double? Tightest(double? first, double? second) =>
        first is { } a && second is { } b ? Math.Min(a, b) : first ?? second;
}

/// <summary>Reads the input stamp kept in a run's stored V3 outcome.</summary>
internal sealed class EfPlanningInputStampStore(BuildMindDbContext db) : IPlanningInputStampStore
{
    public const string Property = "inputStamp";

    public async Task<PlanningInputStamp?> ForJobAsync(Guid projectId, Guid jobId, CancellationToken token)
    {
        var payload = await db.Set<GenerationOutcomeV3Record>().AsNoTracking()
            .Where(o => o.JobId == jobId && o.ProjectId == projectId)
            .Select(o => o.PayloadJson).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return Read(payload);
    }

    public async Task<PlanningInputStamp?> ForPlanAsync(Guid projectId, Guid planId, CancellationToken token)
    {
        var jobId = await db.Set<GenerationAlternativeV3Record>().AsNoTracking()
            .Where(a => a.PlanId == planId && a.ProjectId == projectId)
            .Select(a => (Guid?)a.JobId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return jobId is { } job ? await ForJobAsync(projectId, job, token).ConfigureAwait(false) : null;
    }

    internal static PlanningInputStamp? Read(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(Property, out var stamp)
            ? stamp.Deserialize<PlanningInputStamp>(JsonSerializerOptions.Web)
            : null;
    }
}
