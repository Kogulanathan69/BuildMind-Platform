using System.Text.Json;
using System.Text.Json.Nodes;

namespace BuildMind.Application.Features.V3;

/// <summary>
/// Customer-facing V3 reads (WP06, WP07): the buildable envelope for a project and the generated alternatives of
/// one generation job. Both are owner-scoped, bound to the exact land and rule revisions they were computed
/// from, and pass through what the engine actually produced. Nothing here invents a setback, a limit or an
/// alternative, and no result is described as compliant.
/// </summary>
public sealed record V3EnvelopeView(Guid ProjectId, Guid LandRevisionId, string RuleSetVersion, JsonElement Document,
    DateTime ComputedAtUtc);

/// <summary>What one generated alternative offers a customer who is choosing between designs.</summary>
public sealed record V3AlternativeSummary(
    string AlternativeId, Guid PlanId, string Strategy, string Footprint, int Floors, double GrossFloorAreaM2,
    double NetUsableM2, int RoomCount, int ParkingBays, double CirculationShare, double QualityScore,
    string RequirementsStatus, string EvidenceStatus, IReadOnlyList<string> Warnings, JsonElement Detail);

/// <summary>Supplies the land, site and rule context a project's envelope is computed from.</summary>
public interface IV3ProjectContextPort
{
    /// <summary>The confirmed land, site context and approved rules of a project, or null when it is not ready.</summary>
    Task<JsonElement?> GetEnvelopeRequestAsync(Guid ownerId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Land revision and rule-set version the request above was built from, for binding the answer.</summary>
    Task<(Guid LandRevisionId, string RuleSetVersion)?> GetRevisionBindingAsync(Guid ownerId, Guid projectId,
        CancellationToken cancellationToken);
}

/// <summary>Reads the stored V3 block of a finished generation job (the alternatives and why others were rejected).</summary>
public interface IV3GenerationReadPort
{
    Task<JsonElement?> GetV3BlockAsync(Guid ownerId, Guid projectId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>The recorded bm-generation-result/3 outcome of a run, including refusals (WP08).</summary>
    Task<JsonElement?> GetOutcomeAsync(Guid ownerId, Guid projectId, Guid jobId, CancellationToken cancellationToken);
}

public interface IV3EnvelopePort
{
    /// <summary>captain-envelope-result/3 including the drawable layers, for one project's confirmed land.</summary>
    Task<JsonElement> EvaluateEnvelopeAsync(JsonElement request, CancellationToken cancellationToken);
}

public sealed class V3CustomerViewService(
    IV3ProjectContextPort context,
    IV3EnvelopePort envelope,
    IV3GenerationReadPort generation,
    TimeProvider time)
{
    /// <summary>The buildable envelope of a project, with the geometry the viewer draws and what is missing.</summary>
    public async Task<V3Outcome<V3EnvelopeView>> EnvelopeAsync(Guid ownerId, Guid projectId, CancellationToken ct)
    {
        var binding = await context.GetRevisionBindingAsync(ownerId, projectId, ct).ConfigureAwait(false);
        var request = await context.GetEnvelopeRequestAsync(ownerId, projectId, ct).ConfigureAwait(false);
        if (binding is null || request is null)
            return V3Outcome<V3EnvelopeView>.Fail(V3Status.NotFound, "PROJECT_CONTEXT_NOT_READY");
        JsonElement document;
        try
        {
            document = await envelope.EvaluateEnvelopeAsync(request.Value, ct).ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            return V3Outcome<V3EnvelopeView>.Fail(V3Status.Unavailable, failure.Code);
        }
        if (!document.TryGetProperty("status", out _) || !document.TryGetProperty("layers", out _))
            return V3Outcome<V3EnvelopeView>.Fail(V3Status.Unavailable, "ENVELOPE_RESPONSE_INCOMPLETE");
        return V3Outcome<V3EnvelopeView>.Ok(new V3EnvelopeView(projectId, binding.Value.LandRevisionId,
            binding.Value.RuleSetVersion, document, time.GetUtcNow().UtcDateTime));
    }

    /// <summary>
    /// The alternatives of one generation job, summarised for comparison. Only what the engine produced is
    /// listed: when fewer than three were feasible, fewer are returned.
    /// </summary>
    public async Task<V3Outcome<IReadOnlyList<V3AlternativeSummary>>> AlternativesAsync(Guid ownerId, Guid projectId,
        Guid jobId, CancellationToken ct)
    {
        var block = await generation.GetV3BlockAsync(ownerId, projectId, jobId, ct).ConfigureAwait(false);
        if (block is null)
            return V3Outcome<IReadOnlyList<V3AlternativeSummary>>.Fail(V3Status.NotFound, "GENERATION_JOB_NOT_FOUND");
        if (!block.Value.TryGetProperty("alternatives", out var alts) || alts.ValueKind != JsonValueKind.Array)
            return V3Outcome<IReadOnlyList<V3AlternativeSummary>>.Ok([]);
        var list = new List<V3AlternativeSummary>();
        foreach (var alt in alts.EnumerateArray())
            if (Summarise(alt) is { } summary)
                list.Add(summary);
        return V3Outcome<IReadOnlyList<V3AlternativeSummary>>.Ok(list);
    }

    /// <summary>
    /// What a V3 run reported, whatever it reported: success, a partial result or a refusal with its stable reason
    /// code and the message written for the customer. A run with no recorded outcome is reported as not found, never
    /// as a success with no alternatives.
    /// </summary>
    public async Task<V3Outcome<JsonElement>> GenerationOutcomeAsync(Guid ownerId, Guid projectId, Guid jobId,
        CancellationToken ct)
    {
        var outcome = await generation.GetOutcomeAsync(ownerId, projectId, jobId, ct).ConfigureAwait(false);
        return outcome is null
            ? V3Outcome<JsonElement>.Fail(V3Status.NotFound, "V3_OUTCOME_NOT_RECORDED")
            : V3Outcome<JsonElement>.Ok(outcome.Value);
    }

    private static V3AlternativeSummary? Summarise(JsonElement alt)
    {
        if (!alt.TryGetProperty("geometryV3", out var geometry) || geometry.ValueKind != JsonValueKind.Object)
            return null;
        string Text(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : string.Empty;
        double Number(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0d;

        var areas = geometry.TryGetProperty("areas", out var a) ? a : default;
        var floors = geometry.TryGetProperty("floors", out var f) && f.ValueKind == JsonValueKind.Array ? f : default;
        var rooms = 0;
        if (floors.ValueKind == JsonValueKind.Array)
            foreach (var floor in floors.EnumerateArray())
                if (floor.TryGetProperty("spaces", out var spaces) && spaces.ValueKind == JsonValueKind.Array)
                    rooms += spaces.EnumerateArray().Count(s => Text(s, "category") == "ROOM");
        var parking = 0;
        if (geometry.TryGetProperty("siteElements", out var els) && els.ValueKind == JsonValueKind.Array)
            parking = els.EnumerateArray().Count(e => Text(e, "kind") == "PARKING_BAY");
        var gross = Number(areas, "grossFloorAreaM2");
        var circulation = gross > 0 ? Math.Round(Number(areas, "circulationM2") / gross, 4) : 0d;
        var quality = alt.TryGetProperty("quality", out var q) ? Number(q, "total") : 0d;
        var requirements = alt.TryGetProperty("slotValidation", out var sv)
            ? (sv.TryGetProperty("passed", out var passed) && passed.ValueKind == JsonValueKind.True ? "MET" : "NOT_MET")
            : "NOT_EVALUATED";
        var evidence = alt.TryGetProperty("regulationValidation", out var rv) ? Text(rv, "overall") : "NOT_EVALUATED";
        var warnings = alt.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array
            ? w.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToList()
            : [];
        return new V3AlternativeSummary(
            Text(alt, "alternativeId"),
            Guid.TryParse(Text(alt, "planId"), out var planId) ? planId : Guid.Empty,
            Text(alt, "strategy"), Text(alt, "footprint"),
            floors.ValueKind == JsonValueKind.Array ? floors.GetArrayLength() : 0,
            gross, Number(areas, "netUsableM2"), rooms, parking, circulation, quality,
            requirements, string.IsNullOrEmpty(evidence) ? "NOT_EVALUATED" : evidence, warnings, alt.Clone());
    }

    /// <summary>
    /// The differences a customer can act on, computed from the summaries themselves. Architectural quality is
    /// never presented as regulatory compliance: the two are separate columns and say so.
    /// </summary>
    public static JsonObject Compare(IReadOnlyList<V3AlternativeSummary> alternatives)
    {
        var rows = new JsonArray();
        void Row(string label, string unit, Func<V3AlternativeSummary, double> value, bool higherIsBetter)
        {
            var cells = new JsonArray();
            foreach (var alt in alternatives)
                cells.Add(new JsonObject { ["alternativeId"] = alt.AlternativeId, ["value"] = Math.Round(value(alt), 3) });
            rows.Add(new JsonObject { ["label"] = label, ["unit"] = unit, ["higherIsBetter"] = higherIsBetter, ["cells"] = cells });
        }
        Row("Gross floor area", "m²", a => a.GrossFloorAreaM2, true);
        Row("Net usable area", "m²", a => a.NetUsableM2, true);
        Row("Rooms", "count", a => a.RoomCount, true);
        Row("Parking bays", "count", a => a.ParkingBays, true);
        Row("Circulation share", "fraction", a => a.CirculationShare, false);
        Row("Architectural quality", "score", a => a.QualityScore, true);
        return new JsonObject
        {
            ["schemaVersion"] = "bm-alternative-comparison/1",
            ["alternatives"] = new JsonArray(alternatives.Select(a => (JsonNode)new JsonObject
            {
                ["alternativeId"] = a.AlternativeId,
                ["strategy"] = a.Strategy,
                ["footprint"] = a.Footprint,
                ["floors"] = a.Floors,
                ["requirementsStatus"] = a.RequirementsStatus,
                ["evidenceStatus"] = a.EvidenceStatus,
                ["warnings"] = new JsonArray(a.Warnings.Select(w => (JsonNode)w!).ToArray()),
            }).ToArray()),
            ["rows"] = rows,
            ["qualityIsNotCompliance"] = true,
            ["note"] = "Architectural quality is a design score. It says nothing about regulatory compliance, "
                       + "which is reported separately per rule.",
        };
    }
}
