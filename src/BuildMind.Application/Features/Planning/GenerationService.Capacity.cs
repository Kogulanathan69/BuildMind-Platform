using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;

namespace BuildMind.Application.Features.Planning;

/// <summary>One unsaved requirements selection, evaluated by the same feasibility engine and sizing policy as generation.</summary>
public sealed record CapacityCommand(int FloorCount, string CatalogueVersion, IReadOnlyList<PreviewRoomCount>? Rooms,
    IReadOnlyList<string>? AdditionalSpaces);

/// <summary>
/// What the customer may still add. MaxFeasible is the largest count of this room type that still fits with every
/// other selection unchanged (-1 when even the catalogue minimum no longer fits). ReasonCode is set only when CanAdd is false.
/// </summary>
public sealed record RoomCapacity(string RoomType, int Count, int Minimum, int Maximum, int MaxFeasible, bool CanAdd,
    bool Supported, string? ReasonCode);

/// <summary>AreaEstimated is false when no verified area policy exists for the option, so it is not part of the area check.</summary>
public sealed record SpaceCapacity(string Option, bool Selected, bool CanAdd, bool AreaEstimated, string? ReasonCode);

public sealed record FloorChoice(int FloorCount, bool Feasible, string? ReasonCode);

public sealed record DependencyIssue(string RoomType, string Code, int MinimumFloors);

/// <summary>A complete selection that fits (or one change away from the request), found by the same engine.</summary>
public sealed record CapacityAlternative(string Kind, string Summary, int FloorCount, IReadOnlyList<PreviewRoomCount> Rooms,
    IReadOnlyList<string> AdditionalSpaces, double? RequiredAreaM2);

/// <summary>
/// Whether a layout can actually be drawn. Enough area alone never answers this: only the layout engine does.
/// </summary>
public static class LayoutChecks
{
    public const string Verified = "VERIFIED";
    public const string Infeasible = "INFEASIBLE";
    public const string NotChecked = "NOT_CHECKED";
}

/// <summary>A dry run of generation for an unsaved selection. Alternatives are only changes the engine has drawn.</summary>
public sealed record LayoutCheckResult(string Geometry, int Layouts, string? ReasonCode, IReadOnlyList<CapacityAlternative> Alternatives);

public sealed record CapacityResult(
    string Status, int FloorCount, double? LandAreaM2, double? BuildableAreaM2, double? RequiredAreaM2,
    double? RequiredTotalM2, double? AvailableTotalM2, double? RemainingAreaM2, int? LimitingFloor,
    string RegulatoryEvidenceStatus, string? RuleSetVersion, bool SyntheticConstraints, string PolicyLabel,
    string? LandMeasurementBasis, IReadOnlyList<RoomCapacity> Rooms, IReadOnlyList<SpaceCapacity> Spaces,
    IReadOnlyList<FloorChoice> Floors, IReadOnlyList<DependencyIssue> Dependencies,
    IReadOnlyList<string> UnsupportedRoomTypes, IReadOnlyList<CapacityAlternative> Alternatives);

/// <summary>A feasibility assessment over every floor: the limiting floor decides, totals are kept for display.</summary>
internal sealed record FloorAssessment(FeasibilityResultDto Result, IReadOnlyList<(int Level, double? RequiredAreaM2, string Status)> Floors)
{
    public double? TotalRequiredM2 => Floors.All(f => f.RequiredAreaM2 is not null) ? Floors.Sum(f => f.RequiredAreaM2!.Value) : null;
    public int? LimitingFloor => Floors.Count > 1
        ? Floors.OrderByDescending(f => f.RequiredAreaM2 ?? 0).First().Level
        : (Floors.Count == 1 ? Floors[0].Level : null);
}

public sealed partial class GenerationService
{
    /// <summary>
    /// Product dependency rules (not regulations): a staircase connects floors and a balcony sits on an upper floor, which
    /// is where <see cref="AssignFloorLevel"/> places it. Minimum floor counts mirror that existing assignment.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, int> FloorDependentRooms =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [GenerationRoomTypes.Staircase] = 2, [GenerationRoomTypes.Balcony] = 2 };

    internal static IReadOnlyList<DependencyIssue> DependencyIssues(int floorCount, IEnumerable<(string RoomType, int Count)> rooms) =>
        rooms.Where(r => r.Count > 0 && FloorDependentRooms.TryGetValue(r.RoomType, out var min) && floorCount < min)
            .Select(r => new DependencyIssue(r.RoomType,
                string.Equals(r.RoomType, GenerationRoomTypes.Staircase, StringComparison.OrdinalIgnoreCase)
                    ? "REQUIRES_MULTIPLE_FLOORS" : "REQUIRES_UPPER_FLOOR", FloorDependentRooms[r.RoomType]))
            .ToArray();

    private static int Rank(string status) => status switch { "INFEASIBLE" => 4, "UNSUPPORTED" => 3, "NEEDS_REVIEW" => 2, _ => 1 };

    /// <summary>The same room slots placed on one floor, as a single-floor program (feasibility is an area check per floor).</summary>
    private static GenerationInputDto ForFloor(GenerationInputDto input, int level) => new()
    {
        SchemaVersion = input.SchemaVersion, ProjectId = input.ProjectId, LandRevisionId = input.LandRevisionId,
        RequirementsRevisionId = input.RequirementsRevisionId, Land = input.Land,
        RoomProgram = new RoomProgramDto
        {
            Level = 0, CatalogueVersion = input.RoomProgram.CatalogueVersion, EffectiveFloorCount = 1,
            Rooms = input.RoomProgram.Rooms.Where(r => r.AssignedFloorLevel == level).Select(r => new RoomSlotDto
            {
                SlotId = r.SlotId, RoomType = r.RoomType, Dimensions = r.Dimensions, AssignedFloorLevel = 0,
            }).ToArray(),
        },
        AdjacencyPreferences = [], RegulatoryEvidence = input.RegulatoryEvidence, Seed = input.Seed,
    };

    /// <summary>
    /// Area feasibility over EVERY floor of the program. Each floor is compared with the buildable footprint (the footprint
    /// repeats on every floor); the floor needing the most space decides. A single-floor program is exactly the plain check.
    /// </summary>
    private async Task<FloorAssessment> AssessFloorsAsync(GenerationInputDto input, bool synthetic,
        ApplicableRegulatoryConstraintsDto? constraints, CancellationToken token, EnvelopeMemo? memo = null)
    {
        var limits = await (memo ?? new EnvelopeMemo()).GetAsync(input.RoomProgram.EffectiveFloorCount,
            () => ReadLimitsAsync(input, token), token).ConfigureAwait(false);
        if (limits is null)
            return await AssessLevelsAsync(input, synthetic, constraints, token).ConfigureAwait(false);
        var assessed = await AssessLevelsAsync(
            WithEvidence(input, ApplyResolvedSetbacks(input.RegulatoryEvidence, limits.EdgeSetbacksM)),
            synthetic, constraints, token).ConfigureAwait(false);
        return limits.MaxFootprintM2 is { } footprint && assessed.Result.Status == "FEASIBLE"
               && assessed.Result.RequiredAreaM2 is { } required && required > footprint
            ? assessed with { Result = OverFootprint(assessed.Result, required, footprint) }
            : assessed;
    }

    private async Task<EnvelopeLimits?> ReadLimitsAsync(GenerationInputDto input, CancellationToken token) =>
        v3Context is not null && await v3Context.GetAsync(input, token).ConfigureAwait(false) is { } context
            ? await compute.EnvelopeLimitsAsync(input, context, token).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Envelope limits of ONE land revision within one request, by floor count. Reads run one at a time because the context
    /// provider shares the request's database connection, and the capacity probes run in parallel.
    /// </summary>
    private sealed class EnvelopeMemo
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly Dictionary<int, EnvelopeLimits?> byFloors = [];

        public async Task<EnvelopeLimits?> GetAsync(int floors, Func<Task<EnvelopeLimits?>> read, CancellationToken token)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!byFloors.TryGetValue(floors, out var limits)) byFloors[floors] = limits = await read().ConfigureAwait(false);
                return limits;
            }
            finally { gate.Release(); }
        }
    }

    private static GenerationInputDto WithEvidence(GenerationInputDto input, RegulatoryEvidenceDto evidence) => new()
    {
        SchemaVersion = input.SchemaVersion, ProjectId = input.ProjectId, LandRevisionId = input.LandRevisionId,
        RequirementsRevisionId = input.RequirementsRevisionId, Land = input.Land, RoomProgram = input.RoomProgram,
        AdjacencyPreferences = input.AdjacencyPreferences, RegulatoryEvidence = evidence, Seed = input.Seed,
    };

    private static FeasibilityResultDto OverFootprint(FeasibilityResultDto result, double required, double footprint) => new()
    {
        SchemaVersion = result.SchemaVersion, ProjectId = result.ProjectId, LandRevisionId = result.LandRevisionId,
        RequirementsRevisionId = result.RequirementsRevisionId, Status = "INFEASIBLE",
        BuildableFootprint = result.BuildableFootprint, LandAreaM2 = result.LandAreaM2,
        BuildableAreaM2 = footprint, RequiredAreaM2 = required,
        RegulatoryEvidenceStatus = result.RegulatoryEvidenceStatus, RuleSetVersion = result.RuleSetVersion,
        FeasibilityPolicyVersion = result.FeasibilityPolicyVersion,
        Diagnostics =
        [
            new DiagnosticDto
            {
                Code = "BUILDABLE_AREA_INSUFFICIENT", Severity = "CRITICAL",
                Message = $"The rooms need {required:0.##} m² on one floor, above the {footprint:0.##} m² largest footprint allowed.",
            },
        ],
    };

    private async Task<FloorAssessment> AssessLevelsAsync(GenerationInputDto input, bool synthetic,
        ApplicableRegulatoryConstraintsDto? constraints, CancellationToken token)
    {
        var levels = input.RoomProgram.Rooms.Select(r => r.AssignedFloorLevel).Distinct().OrderBy(l => l).ToArray();
        if (levels.Length <= 1)
        {
            var only = await compute.AssessFeasibilityAsync(input, synthetic, constraints, token).ConfigureAwait(false);
            return new(only, [(levels.FirstOrDefault(), only.RequiredAreaM2, only.Status)]);
        }
        var per = new List<(int Level, FeasibilityResultDto Result)>();
        foreach (var level in levels)
            per.Add((level, await compute.AssessFeasibilityAsync(ForFloor(input, level), synthetic, constraints, token).ConfigureAwait(false)));
        var worst = per.OrderByDescending(p => Rank(p.Result.Status)).ThenByDescending(p => p.Result.RequiredAreaM2 ?? 0).First();
        var floors = per.Select(p => (p.Level, p.Result.RequiredAreaM2, p.Result.Status)).ToArray();
        var total = floors.All(f => f.RequiredAreaM2 is not null) ? floors.Sum(f => f.RequiredAreaM2!.Value) : (double?)null;
        var note = new DiagnosticDto
        {
            Code = "FLOORS_ASSESSED", Severity = "INFO",
            Message = $"Every floor was checked against the buildable footprint. Floor {worst.Level + 1} needs the most space"
                + (worst.Result.RequiredAreaM2 is { } req ? $" ({req:0.##} m²" + (total is { } t ? $"; all floors together {t:0.##} m²)" : ")") : "")
                + ".",
        };
        var merged = new FeasibilityResultDto
        {
            SchemaVersion = worst.Result.SchemaVersion, ProjectId = worst.Result.ProjectId, LandRevisionId = worst.Result.LandRevisionId,
            RequirementsRevisionId = worst.Result.RequirementsRevisionId, Status = worst.Result.Status,
            BuildableFootprint = worst.Result.BuildableFootprint, LandAreaM2 = worst.Result.LandAreaM2,
            BuildableAreaM2 = worst.Result.BuildableAreaM2, RequiredAreaM2 = worst.Result.RequiredAreaM2,
            RegulatoryEvidenceStatus = worst.Result.RegulatoryEvidenceStatus, RuleSetVersion = worst.Result.RuleSetVersion,
            FeasibilityPolicyVersion = worst.Result.FeasibilityPolicyVersion,
            Diagnostics = [.. worst.Result.Diagnostics, note],
        };
        return new(merged, floors);
    }

    private sealed record Prepared(GenerationPolicy Policy, RegulatoryEvidenceSelection Regulatory, ApplicableRegulatoryConstraintsDto? Constraints,
        RegulatoryEvidenceDto Evidence, bool Synthetic);

    private async Task<Prepared> PrepareAsync(Guid projectId, LandRevision land, GenerationPolicy policy, Guid requirementsRevisionId,
        CancellationToken token)
    {
        var regulatory = await evidence.GetAsync(projectId, land, requirementsRevisionId, policy, token).ConfigureAwait(false);
        var resolved = constraintResolver is null
            ? null
            : await constraintResolver.ResolveAsync(projectId, land, policy, token).ConfigureAwait(false);
        return new(policy, regulatory, resolved?.Constraints, ApplyResolvedSetbacks(regulatory.Evidence, resolved?.MappedEdgeSetbacksM),
            evidence.Mode(policy) == PlanningSchemas.EvidenceModeSynthetic);
    }

    /// <summary>
    /// What can still be added to an unsaved selection. Every answer comes from the feasibility engine on the confirmed
    /// land (nothing is saved), so the figures follow the buildable envelope, floors and sizing policy actually used for generation.
    /// </summary>
    public async Task<PlanningResult<CapacityResult>> CapacityAsync(Guid projectId, CapacityCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land is null) return new(PlanningStatus.InputsMissing, Code: "LAND_REVISION_MISSING");
        if (policies.Get() is not { } policy) return new(PlanningStatus.PolicyUnavailable, Code: "GENERATION_POLICY_UNAVAILABLE");
        var catalogue = catalogues is null ? null : await catalogues.GetForProjectAsync(projectId, token).ConfigureAwait(false);
        if (catalogue is null) return new(PlanningStatus.PolicyUnavailable, Code: "REQUIREMENT_CATALOGUE_UNAVAILABLE");
        if (!string.Equals(catalogue.Version, command.CatalogueVersion, StringComparison.Ordinal))
            return new(PlanningStatus.ValidationFailed, Code: "CATALOGUE_VERSION_MISMATCH");

        var requirementsId = Guid.NewGuid();
        Prepared ctx;
        try { ctx = await PrepareAsync(projectId, land, policy, requirementsId, token).ConfigureAwait(false); }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<CapacityResult>(failure); }

        var bounds = catalogue.FloorCountBounds;
        var floorCount = Math.Clamp(command.FloorCount, bounds.Minimum, bounds.Maximum);
        var requested = (command.Rooms ?? []).GroupBy(r => r.RoomType, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(r => r.Count));
        var counts = catalogue.Rooms.ToDictionary(r => r.RoomType, r =>
            Math.Clamp(requested.GetValueOrDefault(r.RoomType, r.Bounds.Minimum), r.Bounds.Minimum, r.Bounds.Maximum), StringComparer.Ordinal);
        var catalogueSpaces = catalogue.AdditionalSpaces.Select(s => s.Option).ToHashSet(StringComparer.Ordinal);
        var spaces = (command.AdditionalSpaces ?? []).Where(catalogueSpaces.Contains).ToHashSet(StringComparer.Ordinal);

        var gate = new SemaphoreSlim(6);
        var envelopes = new EnvelopeMemo();
        var probes = 0;

        // null = the program cannot be built (unsupported type or empty); otherwise the floor-aware assessment.
        async Task<FloorAssessment?> Probe(int floors, IReadOnlyDictionary<string, int> c, IReadOnlySet<string> s)
        {
            if (Interlocked.Increment(ref probes) > 400) return null;
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                RequirementRevision revision;
                try
                {
                    var content = new RequirementContent(floors, c.Where(kv => kv.Value > 0).Select(kv => new RoomCount(kv.Key, kv.Value)),
                        s.Select(o => new AdditionalSpaceSelection(o, null)));
                    revision = new RequirementRevision(requirementsId, projectId, 1, "requirements/1", catalogue.Version, content, time.GetUtcNow());
                }
                catch (ArgumentException) { return null; }
                var (program, _) = BuildRoomProgram(revision, policy);
                if (program is null) return null;
                var input = new GenerationInputDto
                {
                    SchemaVersion = GenerationSchemas.Input, ProjectId = projectId, LandRevisionId = land.Id,
                    RequirementsRevisionId = requirementsId, Land = land.Land, RoomProgram = program,
                    AdjacencyPreferences = [], RegulatoryEvidence = ctx.Evidence, Seed = 1,
                };
                return await AssessFloorsAsync(input, ctx.Synthetic, ctx.Constraints, token, envelopes).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }

        static bool Blocks(FloorAssessment? a) => a is not null && a.Result.Status == "INFEASIBLE";
        IReadOnlyDictionary<string, int> With(string type, int value) =>
            new Dictionary<string, int>(counts, StringComparer.Ordinal) { [type] = value };

        try
        {
            var unsupported = counts.Where(kv => kv.Value > 0 && !policy.RoomDimensions.ContainsKey(kv.Key)).Select(kv => kv.Key).ToArray();
            var dependencies = DependencyIssues(floorCount, counts.Select(kv => (kv.Key, kv.Value)));
            var baseline = unsupported.Length == 0 ? await Probe(floorCount, counts, spaces).ConfigureAwait(false) : null;
            var areaBlocked = Blocks(baseline);
            var baselineBlocked = areaBlocked || dependencies.Count > 0;

            var rooms = await Task.WhenAll(catalogue.Rooms.Select(async rule =>
            {
                var type = rule.RoomType;
                var count = counts[type];
                var supported = policy.RoomDimensions.ContainsKey(type);
                if (!supported)
                    return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, count, false, false, "UNSUPPORTED_ROOM_TYPE");
                if (count >= rule.Bounds.Maximum)
                    return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, count, false, true, "AT_MAXIMUM");
                if (FloorDependentRooms.TryGetValue(type, out var minFloors) && floorCount < minFloors)
                    return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, count, false, true,
                        string.Equals(type, GenerationRoomTypes.Staircase, StringComparison.OrdinalIgnoreCase) ? "REQUIRES_MULTIPLE_FLOORS" : "REQUIRES_UPPER_FLOOR");
                if (floorCount > 1 && string.Equals(type, GenerationRoomTypes.Staircase, StringComparison.OrdinalIgnoreCase))
                    return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, count, false, true, "ADDED_AUTOMATICALLY");
                if (unsupported.Length > 0 || baseline is null)
                    return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, count, false, true, "NOT_CHECKABLE");
                if (areaBlocked)
                {
                    var down = -1;
                    for (var n = count - 1; n >= rule.Bounds.Minimum && down < 0; n--)
                        if (!Blocks(await Probe(floorCount, With(type, n), spaces).ConfigureAwait(false))) down = n;
                    return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, down, false, true, "ALREADY_EXCEEDS");
                }
                var max = count;
                for (var n = count + 1; n <= rule.Bounds.Maximum; n++)
                {
                    if (Blocks(await Probe(floorCount, With(type, n), spaces).ConfigureAwait(false))) break;
                    max = n;
                }
                return new RoomCapacity(type, count, rule.Bounds.Minimum, rule.Bounds.Maximum, max, max > count, true, max > count ? null : "NO_SPACE_LEFT");
            })).ConfigureAwait(false);

            var spaceRows = await Task.WhenAll(catalogue.AdditionalSpaces.Select(async rule =>
            {
                var selected = spaces.Contains(rule.Option);
                var estimated = policy.RoomDimensions.Keys.Any(k => string.Equals(k, rule.Option, StringComparison.OrdinalIgnoreCase));
                if (selected) return new SpaceCapacity(rule.Option, true, true, estimated, null);
                if (!estimated) return new SpaceCapacity(rule.Option, false, true, false, null);
                if (FloorDependentRooms.TryGetValue(rule.Option, out var minFloors) && floorCount < minFloors)
                    return new SpaceCapacity(rule.Option, false, false, true,
                        string.Equals(rule.Option, GenerationRoomTypes.Staircase, StringComparison.OrdinalIgnoreCase) ? "REQUIRES_MULTIPLE_FLOORS" : "REQUIRES_UPPER_FLOOR");
                if (unsupported.Length > 0 || baseline is null) return new SpaceCapacity(rule.Option, false, false, true, "NOT_CHECKABLE");
                if (areaBlocked) return new SpaceCapacity(rule.Option, false, false, true, "ALREADY_EXCEEDS");
                var plus = new HashSet<string>(spaces, StringComparer.Ordinal) { rule.Option };
                var blocked = Blocks(await Probe(floorCount, counts, plus).ConfigureAwait(false));
                return new SpaceCapacity(rule.Option, false, !blocked, true, blocked ? "NO_SPACE_LEFT" : null);
            })).ConfigureAwait(false);

            var floorRows = await Task.WhenAll(Enumerable.Range(bounds.Minimum, bounds.Maximum - bounds.Minimum + 1).Select(async f =>
            {
                if (DependencyIssues(f, counts.Select(kv => (kv.Key, kv.Value))).Count > 0) return new FloorChoice(f, false, "DEPENDENCY_UNMET");
                if (unsupported.Length > 0) return new FloorChoice(f, false, "NOT_CHECKABLE");
                var a = f == floorCount ? baseline : await Probe(f, counts, spaces).ConfigureAwait(false);
                return a is null ? new FloorChoice(f, false, "NOT_CHECKABLE") : new FloorChoice(f, !Blocks(a), Blocks(a) ? "NO_SPACE_LEFT" : null);
            })).ConfigureAwait(false);

            var alternatives = new List<CapacityAlternative>();
            if (baselineBlocked && unsupported.Length == 0 && baseline is not null)
                alternatives = await FindAlternativesAsync(catalogue, policy, floorCount, counts, spaces, Probe, rooms, floorRows, dependencies).ConfigureAwait(false);

            var result = baseline?.Result;
            var statusText = unsupported.Length > 0 ? "UNSUPPORTED" : dependencies.Count > 0 ? "INFEASIBLE" : result?.Status ?? "UNDECIDED";
            var buildable = result?.BuildableAreaM2;
            var required = result?.RequiredAreaM2;
            return PlanningResult<CapacityResult>.Ok(new CapacityResult(
                statusText, floorCount, result?.LandAreaM2 ?? land.AreaM2, buildable, required, baseline?.TotalRequiredM2,
                buildable is { } b ? b * floorCount : null,
                buildable is { } bb && required is { } rr ? Math.Round(bb - rr, 2) : null, baseline?.LimitingFloor,
                result?.RegulatoryEvidenceStatus ?? ctx.Evidence.Status.ToString(), result?.RuleSetVersion,
                ctx.Synthetic, policy.Label, land.MeasurementBasis, rooms, spaceRows, floorRows, dependencies, unsupported, alternatives));
        }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<CapacityResult>(failure); }
    }

    /// <summary>Engine answers that mean "could not decide" (missing facts or a technical stop), not "does not fit".</summary>
    private static bool Undecided(string outcome, string? code) =>
        outcome is GenerationOutcomes.Unavailable or GenerationOutcomes.Unsupported
        || code is not null && (code.StartsWith("RULE_", StringComparison.Ordinal) || code.StartsWith("EDGE_ROLE", StringComparison.Ordinal)
            || code is "REGULATORY_EVIDENCE_MISSING" or "REGULATION_REVIEW_REQUIRED" or "SETBACK_NOT_ESTABLISHED"
                or "CAPACITY_NOT_ESTABLISHED" or "ROAD_CENTRELINE_NOT_ESTABLISHED" or "FLOOR_HEIGHT_NOT_ESTABLISHED"
                or "HEIGHT_DATUM_REVIEW" or "CATEGORY_NOT_EVALUATED" or "ENVELOPE_DISCONNECTED" or "GENERATION_TIMEOUT"
                or "GENERATION_CANCELLED" or "INTERNAL_ERROR");

    /// <summary>
    /// Runs the real layout engine on an unsaved selection: nothing is saved and no credit is used. Bounded to one run for
    /// the request and at most <see cref="MaxSuggestionRuns"/> runs for changes to suggest when it does not fit.
    /// </summary>
    public async Task<PlanningResult<LayoutCheckResult>> LayoutCheckAsync(Guid projectId, CapacityCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land is null) return new(PlanningStatus.InputsMissing, Code: "LAND_REVISION_MISSING");
        if (policies.Get() is not { } policy) return new(PlanningStatus.PolicyUnavailable, Code: "GENERATION_POLICY_UNAVAILABLE");
        var catalogue = catalogues is null ? null : await catalogues.GetForProjectAsync(projectId, token).ConfigureAwait(false);
        if (catalogue is null) return new(PlanningStatus.PolicyUnavailable, Code: "REQUIREMENT_CATALOGUE_UNAVAILABLE");
        if (!string.Equals(catalogue.Version, command.CatalogueVersion, StringComparison.Ordinal))
            return new(PlanningStatus.ValidationFailed, Code: "CATALOGUE_VERSION_MISMATCH");

        var requirementsId = Guid.NewGuid();
        var bounds = catalogue.FloorCountBounds;
        var floorCount = Math.Clamp(command.FloorCount, bounds.Minimum, bounds.Maximum);
        var requested = (command.Rooms ?? []).GroupBy(r => r.RoomType, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(r => r.Count));
        var counts = catalogue.Rooms.ToDictionary(r => r.RoomType, r =>
            Math.Clamp(requested.GetValueOrDefault(r.RoomType, r.Bounds.Minimum), r.Bounds.Minimum, r.Bounds.Maximum), StringComparer.Ordinal);
        var known = catalogue.AdditionalSpaces.Select(s => s.Option).ToHashSet(StringComparer.Ordinal);
        var spaces = (command.AdditionalSpaces ?? []).Where(known.Contains).ToHashSet(StringComparer.Ordinal);

        try
        {
            var ctx = await PrepareAsync(projectId, land, policy, requirementsId, token).ConfigureAwait(false);
            var envelopes = new EnvelopeMemo();

            async Task<LayoutCheckResult> Draw(int floors, IReadOnlyDictionary<string, int> c)
            {
                static LayoutCheckResult Answer(string geometry, string? code, int layouts = 0) => new(geometry, layouts, code, []);
                if (DependencyIssues(floors, c.Select(kv => (kv.Key, kv.Value))).Count > 0)
                    return Answer(LayoutChecks.Infeasible, "REQUIREMENTS_DEPENDENCY_UNMET");
                RequirementRevision revision;
                try
                {
                    var content = new RequirementContent(floors, c.Where(kv => kv.Value > 0).Select(kv => new RoomCount(kv.Key, kv.Value)),
                        spaces.Select(o => new AdditionalSpaceSelection(o, null)));
                    revision = new RequirementRevision(requirementsId, projectId, 1, "requirements/1", catalogue.Version, content, time.GetUtcNow());
                }
                catch (ArgumentException) { return Answer(LayoutChecks.NotChecked, "NOT_CHECKABLE"); }
                var (program, _) = BuildRoomProgram(revision, policy);
                if (program is null) return Answer(LayoutChecks.NotChecked, "NOT_CHECKABLE");
                var input = new GenerationInputDto
                {
                    SchemaVersion = GenerationSchemas.Input, ProjectId = projectId, LandRevisionId = land.Id,
                    RequirementsRevisionId = requirementsId, Land = land.Land, RoomProgram = program,
                    AdjacencyPreferences = [], RegulatoryEvidence = ctx.Evidence, Seed = 1,
                };
                var area = await AssessFloorsAsync(input, ctx.Synthetic, ctx.Constraints, token, envelopes).ConfigureAwait(false);
                if (area.Result.Status == "INFEASIBLE") return Answer(LayoutChecks.Infeasible, "BUILDABLE_AREA_INSUFFICIENT");
                var v3 = v3Context is null ? null : await v3Context.GetAsync(input, token).ConfigureAwait(false);
                if (v3 is null) return Answer(LayoutChecks.NotChecked, "LAYOUT_ENGINE_NOT_AVAILABLE");
                var run = await compute.RunGenerationV3Async(input, v3.Site, v3.Regulation, v3.Design, v3.Requirements, token)
                    .ConfigureAwait(false);
                return run.Outcome == GenerationOutcomes.Success && run.Alternatives.Count > 0
                    ? Answer(LayoutChecks.Verified, null, run.Alternatives.Count)
                    : Answer(Undecided(run.Outcome, run.ReasonCode) ? LayoutChecks.NotChecked : LayoutChecks.Infeasible, run.ReasonCode);
            }

            var answer = await Draw(floorCount, counts).ConfigureAwait(false);
            if (answer.Geometry != LayoutChecks.Infeasible) return PlanningResult<LayoutCheckResult>.Ok(answer);

            var found = new List<CapacityAlternative>();
            foreach (var (floors, rooms, kind, summary) in Suggestions(catalogue, policy, floorCount, counts).Take(MaxSuggestionRuns))
            {
                if ((await Draw(floors, rooms).ConfigureAwait(false)).Geometry != LayoutChecks.Verified) continue;
                found.Add(new(kind, summary, floors, rooms.Where(kv => kv.Value > 0).Select(kv => new PreviewRoomCount(kv.Key, kv.Value)).ToArray(),
                    spaces.ToArray(), null));
                if (found.Count == 2) break;
            }
            return PlanningResult<LayoutCheckResult>.Ok(answer with { Alternatives = found });
        }
        catch (DependencyFailureException)
        {
            return PlanningResult<LayoutCheckResult>.Ok(new(LayoutChecks.NotChecked, 0, "LAYOUT_ENGINE_NOT_AVAILABLE", []));
        }
    }

    private const int MaxSuggestionRuns = 5;

    /// <summary>One change at a time, smallest first: another floor, then one fewer of a room (optional and large first).</summary>
    private static IEnumerable<(int Floors, IReadOnlyDictionary<string, int> Rooms, string Kind, string Summary)> Suggestions(
        RequirementCatalogue catalogue, GenerationPolicy policy, int floorCount, IReadOnlyDictionary<string, int> counts)
    {
        if (floorCount < catalogue.FloorCountBounds.Maximum)
            yield return (floorCount + 1, counts, "FLOORS", $"Floors: {floorCount} → {floorCount + 1}");
        var area = (string t) => policy.RoomDimensions.TryGetValue(t, out var d) ? d.MinWidthM * d.MinDepthM : 0;
        var reducible = catalogue.Rooms.Where(r => counts[r.RoomType] > r.Bounds.Minimum)
            .OrderBy(r => r.Required).ThenByDescending(r => area(r.RoomType)).ToArray();
        for (var step = 1; step <= 2; step++)
            foreach (var room in reducible.Where(r => counts[r.RoomType] - step >= r.Bounds.Minimum))
            {
                var next = new Dictionary<string, int>(counts, StringComparer.Ordinal) { [room.RoomType] = counts[room.RoomType] - step };
                yield return (floorCount, next, "ROOM",
                    $"{System.Text.RegularExpressions.Regex.Replace(room.RoomType, "([A-Z])", " $1").ToLowerInvariant()}: {counts[room.RoomType]} → {next[room.RoomType]}");
            }
    }

    private async Task<List<CapacityAlternative>> FindAlternativesAsync(RequirementCatalogue catalogue, GenerationPolicy policy, int floorCount,
        IReadOnlyDictionary<string, int> counts, IReadOnlySet<string> spaces,
        Func<int, IReadOnlyDictionary<string, int>, IReadOnlySet<string>, Task<FloorAssessment?>> probe,
        IReadOnlyList<RoomCapacity> rooms, IReadOnlyList<FloorChoice> floors, IReadOnlyList<DependencyIssue> dependencies)
    {
        static PreviewRoomCount[] Rows(IReadOnlyDictionary<string, int> c) =>
            c.Where(kv => kv.Value > 0).Select(kv => new PreviewRoomCount(kv.Key, kv.Value)).ToArray();
        static string Label(string code) => code.Length == 0 ? code : char.ToUpperInvariant(code[0]) + System.Text.RegularExpressions.Regex.Replace(code[1..], "([A-Z])", " $1").ToLowerInvariant();
        var found = new List<CapacityAlternative>();

        // A floor-dependent room that the floor count cannot host: removing it is one way out (more floors is the other).
        foreach (var dependency in dependencies)
        {
            var next = new Dictionary<string, int>(counts, StringComparer.Ordinal) { [dependency.RoomType] = 0 };
            var a = await probe(floorCount, next, spaces).ConfigureAwait(false);
            if (a is not null && a.Result.Status != "INFEASIBLE")
                found.Add(new("ROOM", $"{Label(dependency.RoomType)}: {counts[dependency.RoomType]} → 0", floorCount, Rows(next), spaces.ToArray(), a.Result.RequiredAreaM2));
        }

        foreach (var room in catalogue.Rooms.Where(r => counts[r.RoomType] > r.Bounds.Minimum && policy.RoomDimensions.ContainsKey(r.RoomType)))
        {
            var target = rooms.First(r => r.RoomType == room.RoomType).MaxFeasible;
            if (target < room.Bounds.Minimum || target >= counts[room.RoomType]) continue;
            var next = new Dictionary<string, int>(counts, StringComparer.Ordinal) { [room.RoomType] = target };
            var a = await probe(floorCount, next, spaces).ConfigureAwait(false);
            if (a is not null && a.Result.Status != "INFEASIBLE")
                found.Add(new("ROOM", $"{Label(room.RoomType)}: {counts[room.RoomType]} → {target}", floorCount, Rows(next), spaces.ToArray(), a.Result.RequiredAreaM2));
        }
        foreach (var option in spaces)
        {
            var next = spaces.Where(s => s != option).ToHashSet(StringComparer.Ordinal);
            var a = await probe(floorCount, counts, next).ConfigureAwait(false);
            if (a is not null && a.Result.Status != "INFEASIBLE")
                found.Add(new("SPACE", $"Remove {Label(option)}", floorCount, Rows(counts), next.ToArray(), a.Result.RequiredAreaM2));
        }
        foreach (var f in floors.Where(f => f.Feasible && f.FloorCount != floorCount))
        {
            var a = await probe(f.FloorCount, counts, spaces).ConfigureAwait(false);
            if (a is not null && a.Result.Status != "INFEASIBLE")
                found.Add(new("FLOORS", $"Floors: {floorCount} → {f.FloorCount}", f.FloorCount, Rows(counts), spaces.ToArray(), a.Result.RequiredAreaM2));
        }
        if (found.Count > 0) return found;

        // No single change fits: shed the largest optional items first, one step at a time, until the selection fits.
        var cur = new Dictionary<string, int>(counts, StringComparer.Ordinal);
        var curSpaces = spaces.ToHashSet(StringComparer.Ordinal);
        for (var step = 0; step < 40; step++)
        {
            var area = (string t) => policy.RoomDimensions.TryGetValue(t, out var d) ? d.MinWidthM * d.MinDepthM : 0;
            var candidate = catalogue.Rooms.Where(r => cur[r.RoomType] > r.Bounds.Minimum && !r.Required)
                .OrderByDescending(r => area(r.RoomType)).FirstOrDefault()
                ?? catalogue.Rooms.Where(r => cur[r.RoomType] > r.Bounds.Minimum).OrderByDescending(r => area(r.RoomType)).FirstOrDefault();
            var dropSpace = curSpaces.Where(s => policy.RoomDimensions.ContainsKey(s)).OrderByDescending(area).FirstOrDefault();
            if (dropSpace is not null && (candidate is null || area(dropSpace) >= area(candidate.RoomType))) curSpaces.Remove(dropSpace);
            else if (candidate is not null) cur[candidate.RoomType]--;
            else break;
            var a = await probe(floorCount, cur, curSpaces).ConfigureAwait(false);
            if (a is not null && a.Result.Status != "INFEASIBLE")
            {
                found.Add(new("COMBINED", "Reduce several selections together", floorCount, Rows(cur), curSpaces.ToArray(), a.Result.RequiredAreaM2));
                break;
            }
        }
        return found;
    }
}
