using System.Text.Json;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Planning;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// Resolves published <see cref="RegulatoryConstraintSetView"/> parameters and customer-reviewed parcel edge roles
/// into <see cref="ApplicableRegulatoryConstraintsDto"/> without inventing legal rules or auto-verifying status.
/// </summary>
internal sealed class PublishedRegulatoryConstraintResolver(
    IRegulatoryConstraintAdministration constraints,
    LandEdgeRoleService edgeRoles) : IApplicableRegulatoryConstraintResolver
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ResolvedRegulatoryProfile> ResolveAsync(
        Guid projectId, LandRevision land, GenerationPolicy? policy, CancellationToken cancellationToken)
    {
        var sets = await constraints.ListAsync(cancellationToken).ConfigureAwait(false);
        var published = sets.Where(s => string.Equals(s.Status, "PUBLISHED", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (published.Length == 0)
            return new(null, null, null);

        var preferredJurisdiction = !string.IsNullOrWhiteSpace(land.Location?.LocalityName)
            ? land.Location.LocalityName.Trim()
            : policy?.Jurisdiction?.Trim();
        if (string.IsNullOrWhiteSpace(preferredJurisdiction))
            return new(null, null, null);

        var matched = published.FirstOrDefault(s =>
            string.Equals(s.Jurisdiction.Trim(), preferredJurisdiction, StringComparison.OrdinalIgnoreCase)
            || preferredJurisdiction.Contains(s.Jurisdiction.Trim(), StringComparison.OrdinalIgnoreCase)
            || s.Jurisdiction.Trim().Contains(preferredJurisdiction, StringComparison.OrdinalIgnoreCase));
        if (matched is null)
            return new(null, null, null);

        var doc = matched.Document;
        var docSynthetic = doc.TryGetProperty("synthetic", out var synEl) && synEl.ValueKind == JsonValueKind.True;
        IReadOnlyList<double>? mappedSetbacks = null;
        var unresolved = new List<string>();

        if (doc.TryGetProperty("setbacks", out var sbEl) && sbEl.ValueKind == JsonValueKind.Object)
        {
            var sb = JsonSerializer.Deserialize<SetbackValues>(sbEl.GetRawText(), Json);
            if (sb is not null && (sb.FrontM is not null || sb.RearM is not null || sb.SideM is not null || sb.DefaultM is not null))
            {
                var edges = await edgeRoles.GetAsync(projectId, cancellationToken).ConfigureAwait(false);
                if (edges is { ReviewComplete: true } && edges.Edges.Count == land.EdgeCount)
                {
                    var distances = new double[edges.Edges.Count];
                    var complete = true;
                    for (var i = 0; i < edges.Edges.Count; i++)
                    {
                        var val = edges.Edges[i].Role switch
                        {
                            "ROAD_FRONTAGE" => sb.FrontM ?? sb.DefaultM,
                            "REAR" => sb.RearM ?? sb.DefaultM,
                            "SIDE" => sb.SideM ?? sb.DefaultM,
                            _ => null,
                        };
                        if (val is null || !double.IsFinite(val.Value) || val.Value < 0)
                        {
                            complete = false;
                            break;
                        }
                        distances[i] = val.Value;
                    }
                    if (complete)
                        mappedSetbacks = distances;
                    else
                        unresolved.Add("EDGE-ROLE");
                }
                else if (sb.FrontM is not null || sb.RearM is not null || sb.SideM is not null)
                {
                    unresolved.Add("EDGE-ROLE");
                }
            }
        }

        IReadOnlyDictionary<string, double>? minRooms = null;
        if (doc.TryGetProperty("minRoomAreasM2", out var mrEl) && mrEl.ValueKind == JsonValueKind.Object)
            minRooms = JsonSerializer.Deserialize<Dictionary<string, double>>(mrEl.GetRawText(), Json);

        // LegalStatusVerified always stays false while STEP 8B is on hold or the published set is synthetic.
        _ = docSynthetic;
        var dto = new ApplicableRegulatoryConstraintsDto(
            JurisdictionId: matched.Jurisdiction,
            ConstraintSetVersion: matched.RuleSetVersion,
            LegalStatusVerified: false,
            MaxPlotCoveragePercent: ReadDouble(doc, "maxPlotCoveragePercent"),
            MaxFloorAreaRatio: ReadDouble(doc, "maxFloorAreaRatio"),
            MaxBuildingHeightM: ReadDouble(doc, "maxBuildingHeightM"),
            AssumedFloorHeightM: ReadDouble(doc, "assumedFloorHeightM"),
            MaxFloors: ReadInt(doc, "maxFloors"),
            MinPlotAreaM2: ReadDouble(doc, "minPlotAreaM2"),
            MinStaircaseWidthM: ReadDouble(doc, "minStaircaseWidthM"),
            MinParkingSpaces: ReadInt(doc, "minParkingSpaces"),
            MinRoomAreasM2: minRooms ?? new Dictionary<string, double>(),
            RequireNaturalLightingWindow: doc.TryGetProperty("requireNaturalLightingWindow", out var nl) && nl.ValueKind == JsonValueKind.True,
            UnresolvedCategories: unresolved);

        return new(dto, mappedSetbacks, matched.RuleSetVersion);
    }

    private static double? ReadDouble(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number ? prop.GetDouble() : null;

    private static int? ReadInt(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v) ? v : null;

    private sealed record SetbackValues(double? FrontM, double? RearM, double? SideM, double? DefaultM);
}
