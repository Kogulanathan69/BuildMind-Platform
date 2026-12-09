using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Survey.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Domain.ValueObjects.Land;

namespace BuildMind.Application.Features.Planning;

/// <summary>Trusted actor + fresh owner-scoped authorization snapshot (A1/A2/A8). Never a client value.</summary>
public sealed class PlanningAccess(ICurrentUser user, IProjectAuthorizationPort authorization)
{
    // Captured only from the validated caller, never the HTTP request payload.
    internal long? SessionVersion => user.IsAuthenticated ? user.SessionVersion : null;
    public async Task<(PlanningStatus Status, Guid Actor, long Version)> AuthorizeAsync(Guid projectId, CancellationToken token)
    {
        if (user.UserId is not { } actor || actor == Guid.Empty || !user.IsAuthenticated)
            return (PlanningStatus.Unauthenticated, Guid.Empty, 0);
        if (projectId == Guid.Empty)
            return (PlanningStatus.NotFound, Guid.Empty, 0);
        var result = await authorization.AuthorizeOwnerAsync(projectId, actor, token).ConfigureAwait(false);
        if (result.Status != ProjectAuthorizationStatus.Authorized || result.Snapshot is not { } snapshot
            || snapshot.ProjectId != projectId || snapshot.ActorId != actor)
            return (PlanningStatus.NotFound, Guid.Empty, 0);
        return (PlanningStatus.Success, actor, snapshot.Version.Value);
    }
}

internal static class PlanningClock
{
    /// <summary>MySQL datetime(6) keeps microseconds; truncate so stored and returned values compare exactly.</summary>
    public static DateTimeOffset Now(TimeProvider time)
    {
        var now = time.GetUtcNow().ToUniversalTime();
        return new DateTimeOffset(now.Ticks - now.Ticks % 10, TimeSpan.Zero);
    }
}

public static class DeterministicIds
{
    /// <summary>Name-based (SHA-256 derived, RFC 9562 version 8 layout) identifier; stable across runs.</summary>
    public static Guid From(string name)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}

public sealed record LandLocationInput(
    string? LocalityId,
    string? LocalityName,
    double? Latitude = null,
    double? Longitude = null,
    string? Source = null,
    string? VerificationStatus = null,
    string? VerificationProvider = null,
    DateTimeOffset? VerifiedAtUtc = null);

public sealed record ReportedLandAreaInput(
    double? OriginalValue,
    string? Unit,
    Guid? SourceFileId,
    int? SourcePageNumber = null,
    string? SourceReferenceText = null,
    string? ReviewStatus = null);

public sealed record SubmitLandCommand(IReadOnlyList<CoordinatePointDto>? Exterior, Guid? ExpectedCurrentLandRevisionId, Guid? SurveyId,
    GeoreferenceInput? Georeference = null, LandLocationInput? Location = null, ReportedLandAreaInput? ReportedArea = null,
    string? MeasurementBasis = null);

public sealed class LandService(
    PlanningAccess access, ILandRevisionStore store, IPlanningComputeClient compute, ISurveyRepository surveys,
    TimeProvider time, ISurveyReviewStore? surveyReviews = null, ISurveyFieldReviewStore? fieldReviews = null)
{
    public const int MaxVertices = 129;
    public const double MaxCoordinateM = 1_000_000;

    public async Task<PlanningResult<LandRevision>> GetCurrentAsync(Guid projectId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var current = await store.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        return current is null ? new(PlanningStatus.InputsMissing, Code: "LAND_REVISION_MISSING") : PlanningResult<LandRevision>.Ok(current);
    }

    /// <summary>V3 R-16: validate a candidate boundary without persisting anything.</summary>
    public async Task<PlanningResult<LandCheckResult>> ValidateAsync(Guid projectId, IReadOnlyList<CoordinatePointDto>? exterior,
        CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var ring = NormalizeRing(exterior);
        if (ring is null) return new(PlanningStatus.ValidationFailed, Code: "LAND_BOUNDARY_INVALID");
        var land = new MetricLandDto
        {
            SchemaVersion = PlanningSchemas.MetricLand, CoordinateSystem = LocalFrame(),
            Boundary = new PolygonBoundaryDto { Exterior = ring, Holes = [] },
        };
        try { return PlanningResult<LandCheckResult>.Ok(await compute.ValidateLandAsync(projectId, Guid.NewGuid(), land, token).ConfigureAwait(false)); }
        catch (DependencyFailureException failure) { return DependencyFailure<LandCheckResult>(failure); }
    }

    public async Task<PlanningResult<LandRevision>> SubmitAsync(Guid projectId, SubmitLandCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);

        if (command.Georeference is not null && command.Exterior is { Count: > 0 })
            return new(PlanningStatus.ValidationFailed, Code: "EXTERIOR_AND_GEOREFERENCE_BOTH_SUPPLIED");
        IReadOnlyList<CoordinatePointDto>? ring = command.Georeference is null ? NormalizeRing(command.Exterior) : null;
        if (command.Georeference is null && ring is null)
            return new(PlanningStatus.ValidationFailed, Code: "LAND_BOUNDARY_INVALID");
        if (command.ExpectedCurrentLandRevisionId == Guid.Empty)
            return new(PlanningStatus.ValidationFailed, Code: "EXPECTED_REVISION_INVALID");
        if (command.SurveyId is { } surveyId
            && (surveyId == Guid.Empty || await surveys.GetAsync(projectId, surveyId, token).ConfigureAwait(false) is null))
            return new(PlanningStatus.ValidationFailed, Code: "SURVEY_NOT_FOUND");
        var (location, locationError) = ValidateLocation(command.SurveyId, command.Location);
        if (locationError is not null)
            return new(PlanningStatus.ValidationFailed, Code: locationError);
        var (reportedArea, areaError) = await ValidateReportedAreaAsync(projectId, command.ReportedArea, token).ConfigureAwait(false);
        if (areaError is not null)
            return new(PlanningStatus.ValidationFailed, Code: areaError);
        if (command.MeasurementBasis is not null && !LandMeasurementBasis.IsKnown(command.MeasurementBasis))
            return new(PlanningStatus.ValidationFailed, Code: "MEASUREMENT_BASIS_INVALID");

        var current = await store.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (current?.Id != command.ExpectedCurrentLandRevisionId)
            return new(PlanningStatus.Conflict, Code: "REVISION_CONFLICT");

        // Captain coordinate frame (captain-frame-v1) for every boundary: explicit source CRS, or local engineering metres.
        var geo = command.Georeference;
        if (geo is null)
        {
            // Local boundaries keep the established validation contract (codes such as POLYGON_INVALID) first.
            try
            {
                var pre = await compute.ValidateLandAsync(projectId, Guid.NewGuid(), new MetricLandDto
                {
                    SchemaVersion = PlanningSchemas.MetricLand, CoordinateSystem = LocalFrame(),
                    Boundary = new PolygonBoundaryDto { Exterior = ring!, Holes = [] },
                }, token).ConfigureAwait(false);
                if (!pre.Valid) return new(PlanningStatus.ValidationFailed, Code: pre.Code);
            }
            catch (DependencyFailureException failure) { return DependencyFailure<LandRevision>(failure); }
        }
        LandFrameResult frame;
        try
        {
            var (previousEdges, previousCrs, previousAnchor) = PreviousFrame(current);
            frame = await compute.BuildLandFrameAsync(new LandFrameInput(geo?.SourceCrs ?? "LOCAL", geo is null ? "m" : geo.SourceUnit,
                geo?.CalculationCrs, geo?.SourceExterior ?? ring!, previousEdges, previousCrs, previousAnchor), token).ConfigureAwait(false);
        }
        catch (DependencyFailureException failure) { return DependencyFailure<LandRevision>(failure); }
        if (!frame.Valid || frame.LocalExterior is null)
            return new(PlanningStatus.ValidationFailed, Code: frame.Code);
        // The land contract uses a closed ring (as NormalizeRing produces).
        ring = [.. frame.LocalExterior, new CoordinatePointDto { X = frame.LocalExterior[0].X, Y = frame.LocalExterior[0].Y }];
        var frameJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            frame = System.Text.Json.JsonDocument.Parse(frame.FrameJson!).RootElement,
            edges = frame.Edges,
            sourceExterior = (geo?.SourceExterior ?? command.Exterior!).Select(p => new[] { p.X, p.Y }),
            geometryDigest = frame.GeometryDigest,
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        var land = new MetricLandDto
        {
            SchemaVersion = PlanningSchemas.MetricLand,
            CoordinateSystem = LocalFrame(),
            Boundary = new PolygonBoundaryDto { Exterior = ring, Holes = [] },
        };
        var id = Guid.NewGuid();
        LandCheckResult check;
        try { check = await compute.ValidateLandAsync(projectId, id, land, token).ConfigureAwait(false); }
        catch (DependencyFailureException failure) { return DependencyFailure<LandRevision>(failure); }
        if (!check.Valid || check.AreaM2 is not { } area || check.EdgeCount is not { } edges)
            return new(PlanningStatus.ValidationFailed, Code: check.Code);

        var perimeter = 0d;
        for (var i = 1; i < ring.Count; i++)
        {
            var dx = ring[i].X - ring[i - 1].X;
            var dy = ring[i].Y - ring[i - 1].Y;
            var segment = Math.Sqrt(dx * dx + dy * dy);
            if (!double.IsFinite(segment) || segment <= 0)
                return new(PlanningStatus.ValidationFailed, Code: "LAND_PERIMETER_INVALID");
            perimeter += segment;
        }
        if (!double.IsFinite(perimeter) || perimeter <= 0)
            return new(PlanningStatus.ValidationFailed, Code: "LAND_PERIMETER_INVALID");

        var revision = new LandRevision(id, projectId, (current?.RevisionNumber ?? 0) + 1, land, area, edges,
            command.SurveyId, actor, PlanningClock.Now(time), frameJson, frame.GeometryDigest,
            PerimeterM: perimeter, Location: location, ReportedArea: reportedArea, MeasurementBasis: command.MeasurementBasis);
        return await store.TryAppendAsync(revision, command.ExpectedCurrentLandRevisionId, version, token).ConfigureAwait(false) switch
        {
            ProtectedWriteStatus.Written => PlanningResult<LandRevision>.Ok(revision),
            ProtectedWriteStatus.Conflict => new(PlanningStatus.Conflict, Code: "REVISION_CONFLICT"),
            _ => new(PlanningStatus.NotFound),
        };
    }

    private static (LandLocation? Location, string? ErrorCode) ValidateLocation(Guid? surveyId, LandLocationInput? input)
    {
        if (input is null) return (null, null);
        if (!string.IsNullOrWhiteSpace(input.VerificationStatus)
            && !string.Equals(input.VerificationStatus.Trim(), nameof(LandLocationVerificationStatus.NotVerified), StringComparison.Ordinal))
            return (null, "LAND_LOCATION_VERIFICATION_FORBIDDEN");
        if (!string.IsNullOrWhiteSpace(input.VerificationProvider) || input.VerifiedAtUtc is not null)
            return (null, "LAND_LOCATION_VERIFICATION_FORBIDDEN");
        if (string.Equals(input.Source?.Trim(), nameof(LandLocationSource.GeocodingProvider), StringComparison.Ordinal))
            return (null, "LAND_LOCATION_SOURCE_FORBIDDEN");

        var source = LandLocationSource.UserSelected;
        if (!string.IsNullOrWhiteSpace(input.Source))
        {
            if (!Enum.TryParse<LandLocationSource>(input.Source.Trim(), ignoreCase: false, out source) || !Enum.IsDefined(source))
                return (null, "LAND_LOCATION_INVALID");
            if (source == LandLocationSource.SurveyDocument && (surveyId is null || surveyId == Guid.Empty))
                return (null, "SURVEY_NOT_FOUND");
        }

        try
        {
            var location = LandLocation.Create(
                input.LocalityName ?? string.Empty,
                source,
                input.LocalityId,
                input.Latitude,
                input.Longitude,
                LandLocationVerificationStatus.NotVerified,
                verificationProvider: null,
                verifiedAtUtc: null);
            return (location, null);
        }
        catch (ArgumentException)
        {
            return (null, "LAND_LOCATION_INVALID");
        }
    }

    private async Task<(ReportedLandArea? ReportedArea, string? ErrorCode)> ValidateReportedAreaAsync(
        Guid projectId, ReportedLandAreaInput? input, CancellationToken token)
    {
        if (input is null) return (null, null);
        if (input.SourceFileId is not { } sourceFileId || sourceFileId == Guid.Empty)
            return (null, "REPORTED_AREA_SURVEY_NOT_FOUND");
        if (await surveys.GetAsync(projectId, sourceFileId, token).ConfigureAwait(false) is null)
            return (null, "REPORTED_AREA_SURVEY_NOT_FOUND");
        if (input.OriginalValue is not { } originalValue)
            return (null, "LAND_REPORTED_AREA_INVALID");
        if (string.IsNullOrWhiteSpace(input.Unit)
            || !Enum.TryParse<ReportedAreaUnit>(input.Unit.Trim(), ignoreCase: false, out var unit)
            || !Enum.IsDefined(unit))
            return (null, "LAND_REPORTED_AREA_INVALID");

        var reviewStatus = ReportedAreaReviewStatus.Unreviewed;
        if (!string.IsNullOrWhiteSpace(input.ReviewStatus))
        {
            if (!Enum.TryParse<ReportedAreaReviewStatus>(input.ReviewStatus.Trim(), ignoreCase: false, out reviewStatus)
                || !Enum.IsDefined(reviewStatus))
                return (null, "LAND_REPORTED_AREA_INVALID");
            if (reviewStatus == ReportedAreaReviewStatus.ManuallyReviewed)
            {
                var reviews = surveyReviews is null
                    ? []
                    : await surveyReviews.ListAsync(projectId, sourceFileId, token).ConfigureAwait(false);
                if (reviews.Count == 0)
                {
                    // A field-by-field review counts only when it covers exactly the area being saved.
                    var fields = fieldReviews is null
                        ? []
                        : await fieldReviews.ListAsync(projectId, sourceFileId, token).ConfigureAwait(false);
                    if (!SurveyFieldReviewService.ConfirmsArea(fields, originalValue, unit.ToString().ToUpperInvariant()))
                        return (null, "REPORTED_AREA_REVIEW_EVIDENCE_REQUIRED");
                }
            }
        }

        try
        {
            var source = new LandAreaSourceReference(sourceFileId, input.SourcePageNumber, input.SourceReferenceText?.Trim());
            return (new ReportedLandArea(originalValue, unit, source, reviewStatus), null);
        }
        catch (ArgumentException)
        {
            return (null, "LAND_REPORTED_AREA_INVALID");
        }
    }

    /// <summary>Edges, CRS, and anchor of the current revision, for split lineage across anchor shifts.</summary>
    private static (IReadOnlyList<LandEdge>? Edges, string? Crs, double[]? Anchor) PreviousFrame(LandRevision? current)
    {
        if (current?.FrameJson is not { } json) return (null, null, null);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var root = document.RootElement;
        var edges = root.TryGetProperty("edges", out var edgesEl)
            ? System.Text.Json.JsonSerializer.Deserialize<LandEdge[]>(edgesEl.GetRawText(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            : null;
        string? crs = null;
        double[]? anchor = null;
        if (root.TryGetProperty("frame", out var frameEl) && frameEl.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            if (frameEl.TryGetProperty("crs", out var crsEl) && crsEl.ValueKind == System.Text.Json.JsonValueKind.String)
                crs = crsEl.GetString();
            if (frameEl.TryGetProperty("anchor", out var anchorEl) && anchorEl.ValueKind == System.Text.Json.JsonValueKind.Array && anchorEl.GetArrayLength() == 2)
                anchor = [anchorEl[0].GetDouble(), anchorEl[1].GetDouble()];
        }
        return (edges, crs, anchor);
    }

    /// <summary>Coordinate transformation preview (V3 land workflow): no persistence.</summary>
    public async Task<PlanningResult<LandFrameResult>> PreviewFrameAsync(Guid projectId, GeoreferenceInput? geo, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        if (geo is null || geo.SourceExterior is not { Count: >= 3 } || string.IsNullOrWhiteSpace(geo.SourceCrs))
            return new(PlanningStatus.ValidationFailed, Code: "GEOREFERENCE_INVALID");
        try
        {
            var current = await store.GetCurrentAsync(projectId, token).ConfigureAwait(false);
            var (previousEdges, previousCrs, previousAnchor) = PreviousFrame(current);
            var frame = await compute.BuildLandFrameAsync(new LandFrameInput(geo.SourceCrs, geo.SourceUnit, geo.CalculationCrs, geo.SourceExterior,
                previousEdges, previousCrs, previousAnchor), token).ConfigureAwait(false);
            return frame.Valid ? PlanningResult<LandFrameResult>.Ok(frame) : new(PlanningStatus.ValidationFailed, Code: frame.Code);
        }
        catch (DependencyFailureException failure) { return DependencyFailure<LandFrameResult>(failure); }
    }

    internal static CoordinateSystemDto LocalFrame() => new()
    {
        Type = "localCartesian", Unit = "m", Origin = new CoordinatePointDto { X = 0, Y = 0 },
        XDirection = "right", YDirection = "up",
    };

    private static IReadOnlyList<CoordinatePointDto>? NormalizeRing(IReadOnlyList<CoordinatePointDto>? points)
    {
        if (points is null || points.Count < 3 || points.Count > MaxVertices || points.Any(p => p is null))
            return null;
        if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || Math.Abs(p.X) > MaxCoordinateM || Math.Abs(p.Y) > MaxCoordinateM))
            return null;
        var ring = points.Select(p => new CoordinatePointDto { X = p.X, Y = p.Y }).ToList();
        if (ring[0].X != ring[^1].X || ring[0].Y != ring[^1].Y)
            ring.Add(new CoordinatePointDto { X = ring[0].X, Y = ring[0].Y });
        return ring.Count is >= 4 and <= MaxVertices ? ring : null;
    }

    internal static PlanningResult<T> DependencyFailure<T>(DependencyFailureException failure) =>
        new(failure.Kind == DependencyFailureKind.Timeout ? PlanningStatus.DependencyTimeout : PlanningStatus.DependencyUnavailable,
            Code: failure.Code);
}

public sealed record AssessFeasibilityCommand(Guid? ExpectedLandRevisionId = null, Guid? ExpectedRequirementsRevisionId = null);

/// <summary>An unsaved requirements selection for a read-only feasibility what-if.</summary>
public sealed record PreviewRoomCount(string RoomType, int Count);
public sealed record PreviewFeasibilityCommand(int FloorCount, string CatalogueVersion, IReadOnlyList<PreviewRoomCount>? Rooms,
    IReadOnlyList<string>? AdditionalSpaces);

public sealed record StartGenerationCommand(
    string? IdempotencyKey, Guid ExpectedLandRevisionId, Guid ExpectedRequirementsRevisionId, int? Seed, bool Async = false);

public sealed record GenerationJobView(GenerationJob Job, IReadOnlyList<GenerationCandidate> Candidates);

public sealed partial class GenerationService
{
    private readonly PlanningAccess access;
    private readonly ILandRevisionStore lands;
    private readonly IRequirementRevisionRepository requirements;
    private readonly IGenerationPolicyProvider policies;
    private readonly IRegulatoryEvidenceProvider evidence;
    private readonly IGenerationJobStore jobs;
    private readonly IPlanningComputeClient compute;
    private readonly TimeProvider time;
    private readonly IGenerationJobQueue? queue;
    private readonly IApplicableRegulatoryConstraintResolver? constraintResolver;
    private readonly IV3GenerationContextProvider? v3Context;
    private readonly BuildMind.Application.Features.V3.IV3GenerationResultSink? v3Sink;
    private readonly IRequirementCatalogueProvider? catalogues;

    public GenerationService(
        PlanningAccess access, ILandRevisionStore lands, IRequirementRevisionRepository requirements,
        IGenerationPolicyProvider policies, IRegulatoryEvidenceProvider evidence, IGenerationJobStore jobs,
        IPlanningComputeClient compute, TimeProvider time)
        : this(access, lands, requirements, policies, evidence, jobs, compute, time, null, null)
    {
    }

    public GenerationService(
        PlanningAccess access, ILandRevisionStore lands, IRequirementRevisionRepository requirements,
        IGenerationPolicyProvider policies, IRegulatoryEvidenceProvider evidence, IGenerationJobStore jobs,
        IPlanningComputeClient compute, TimeProvider time, IGenerationJobQueue? queue,
        IApplicableRegulatoryConstraintResolver? constraintResolver = null,
        IV3GenerationContextProvider? v3Context = null,
        BuildMind.Application.Features.V3.IV3GenerationResultSink? v3Sink = null,
        IRequirementCatalogueProvider? catalogues = null)
    {
        this.catalogues = catalogues;
        this.v3Context = v3Context;
        this.v3Sink = v3Sink;
        this.access = access;
        this.lands = lands;
        this.requirements = requirements;
        this.policies = policies;
        this.evidence = evidence;
        this.jobs = jobs;
        this.compute = compute;
        this.time = time;
        this.queue = queue;
        this.constraintResolver = constraintResolver;
    }
    public const int MaxRooms = 100;
    private static readonly Guid SyntheticReviewer = Guid.Parse("00000000-0000-4000-8000-00000000c0de");

    [GeneratedRegex("^[A-Za-z0-9_-]{8,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    public async Task<PlanningResult<GenerationJobView>> GetAsync(Guid projectId, Guid jobId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var job = jobId == Guid.Empty ? null : await jobs.GetAsync(projectId, jobId, token).ConfigureAwait(false);
        if (job is null) return new(PlanningStatus.NotFound);
        return PlanningResult<GenerationJobView>.Ok(new(job, await jobs.GetCandidatesAsync(projectId, jobId, token).ConfigureAwait(false)));
    }

    public async Task<PlanningResult<FeasibilityResultDto>> AssessFeasibilityAsync(Guid projectId,
        AssessFeasibilityCommand? command, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);

        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        var requirement = await requirements.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land is null) return new(PlanningStatus.InputsMissing, Code: "LAND_REVISION_MISSING");
        if (requirement is null) return new(PlanningStatus.InputsMissing, Code: "REQUIREMENTS_REVISION_MISSING");
        if (command is not null
            && ((command.ExpectedLandRevisionId is { } expectedLand && expectedLand != land.Id)
                || (command.ExpectedRequirementsRevisionId is { } expectedReq && expectedReq != requirement.Id)))
            return new(PlanningStatus.StaleInputs, Code: "STALE_INPUT_REVISIONS");
        return await AssessCoreAsync(projectId, land, requirement, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Read-only what-if: the same feasibility engine and the same sizing policy, run on a requirements selection that
    /// has NOT been saved. Nothing is persisted and no revision is created. It needs only a confirmed land, so it also
    /// answers before the first requirements revision exists.
    /// </summary>
    public async Task<PlanningResult<FeasibilityResultDto>> PreviewFeasibilityAsync(Guid projectId,
        PreviewFeasibilityCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land is null) return new(PlanningStatus.InputsMissing, Code: "LAND_REVISION_MISSING");
        RequirementRevision transient;
        try
        {
            var content = new RequirementContent(command.FloorCount,
                (command.Rooms ?? []).Select(r => new RoomCount(r.RoomType, r.Count)),
                (command.AdditionalSpaces ?? []).Select(o => new AdditionalSpaceSelection(o, null)));
            transient = new RequirementRevision(Guid.NewGuid(), projectId, 1, "requirements/1", command.CatalogueVersion, content, time.GetUtcNow());
        }
        catch (ArgumentException) { return new(PlanningStatus.ValidationFailed, Code: "PREVIEW_REQUIREMENTS_INVALID"); }
        return await AssessCoreAsync(projectId, land, transient, token).ConfigureAwait(false);
    }

    private async Task<PlanningResult<FeasibilityResultDto>> AssessCoreAsync(Guid projectId, LandRevision land,
        RequirementRevision requirement, CancellationToken token)
    {
        if (policies.Get() is not { } policy)
            return new(PlanningStatus.PolicyUnavailable, Code: "GENERATION_POLICY_UNAVAILABLE");

        var (program, programCode) = BuildRoomProgram(requirement, policy);
        if (program is null) return new(PlanningStatus.ValidationFailed, Code: programCode);

        RegulatoryEvidenceSelection regulatory;
        try { regulatory = await evidence.GetAsync(projectId, land, requirement.Id, policy, token).ConfigureAwait(false); }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<FeasibilityResultDto>(failure); }

        var resolved = constraintResolver is null
            ? null
            : await constraintResolver.ResolveAsync(projectId, land, policy, token).ConfigureAwait(false);
        var effectiveEvidence = ApplyResolvedSetbacks(regulatory.Evidence, resolved?.MappedEdgeSetbacksM);

        var input = new GenerationInputDto
        {
            SchemaVersion = GenerationSchemas.Input, ProjectId = projectId, LandRevisionId = land.Id,
            RequirementsRevisionId = requirement.Id, Land = land.Land, RoomProgram = program,
            AdjacencyPreferences = BuildAdjacency(requirement, program), RegulatoryEvidence = effectiveEvidence, Seed = 1,
        };
        var mode = evidence.Mode(policy);
        try
        {
            var result = (await AssessFloorsAsync(input, mode == PlanningSchemas.EvidenceModeSynthetic, resolved?.Constraints, token)
                .ConfigureAwait(false)).Result;
            if (result.ProjectId != projectId || result.LandRevisionId != land.Id || result.RequirementsRevisionId != requirement.Id)
                throw new DependencyFailureException("python", DependencyFailureKind.UnexpectedResponse);
            return PlanningResult<FeasibilityResultDto>.Ok(result);
        }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<FeasibilityResultDto>(failure); }
    }

    public async Task<PlanningResult<GenerationJobView>> StartAsync(Guid projectId, StartGenerationCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        if (command.IdempotencyKey is not { } key || !KeyPattern().IsMatch(key))
            return new(PlanningStatus.ValidationFailed, Code: "IDEMPOTENCY_KEY_INVALID");
        if (command.ExpectedLandRevisionId == Guid.Empty || command.ExpectedRequirementsRevisionId == Guid.Empty)
            return new(PlanningStatus.ValidationFailed, Code: "EXPECTED_REVISIONS_REQUIRED");
        if (command.Seed is < 0)
            return new(PlanningStatus.ValidationFailed, Code: "SEED_INVALID");

        var replay = await ReplayAsync(projectId, actor, key, command, token).ConfigureAwait(false);
        if (replay is not null) return replay;

        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        var requirement = await requirements.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land is null) return new(PlanningStatus.InputsMissing, Code: "LAND_REVISION_MISSING");
        if (requirement is null) return new(PlanningStatus.InputsMissing, Code: "REQUIREMENTS_REVISION_MISSING");
        if (land.Id != command.ExpectedLandRevisionId || requirement.Id != command.ExpectedRequirementsRevisionId)
            return new(PlanningStatus.StaleInputs, Code: "STALE_INPUT_REVISIONS");
        if (policies.Get() is not { } policy)
            return new(PlanningStatus.PolicyUnavailable, Code: "GENERATION_POLICY_UNAVAILABLE");

        var seed = command.Seed ?? 1;
        var (program, programCode) = BuildRoomProgram(requirement, policy);
        if (program is null) return new(PlanningStatus.ValidationFailed, Code: programCode);

        RegulatoryEvidenceSelection regulatory;
        try { regulatory = await evidence.GetAsync(projectId, land, requirement.Id, policy, token).ConfigureAwait(false); }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<GenerationJobView>(failure); }

        var resolved = constraintResolver is null
            ? null
            : await constraintResolver.ResolveAsync(projectId, land, policy, token).ConfigureAwait(false);
        var effectiveEvidence = ApplyResolvedSetbacks(regulatory.Evidence, resolved?.MappedEdgeSetbacksM);

        var input = new GenerationInputDto
        {
            SchemaVersion = GenerationSchemas.Input, ProjectId = projectId, LandRevisionId = land.Id,
            RequirementsRevisionId = requirement.Id, Land = land.Land, RoomProgram = program,
            AdjacencyPreferences = BuildAdjacency(requirement, program), RegulatoryEvidence = effectiveEvidence, Seed = seed,
        };

        var mode = evidence.Mode(policy);

        // Layouts are generated only for requirements that fit the confirmed land. Saving a draft is never blocked;
        // this guard is the server-side authority (the client disables the action, but is not trusted).
        var floorDependencies = DependencyIssues(requirement.Content.FloorCount,
            requirement.Content.GroundFloorRooms.Select(r => (r.RoomType, r.Count)));
        if (floorDependencies.Count > 0)
            return new(PlanningStatus.ValidationFailed, Code: "REQUIREMENTS_DEPENDENCY_UNMET");
        FloorAssessment gateAssessment;
        try
        {
            gateAssessment = await AssessFloorsAsync(input, mode == PlanningSchemas.EvidenceModeSynthetic, resolved?.Constraints, token)
                .ConfigureAwait(false);
        }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<GenerationJobView>(failure); }
        if (gateAssessment.Result.Status == "INFEASIBLE")
            return new(PlanningStatus.ValidationFailed, Code: "REQUIREMENTS_INFEASIBLE",
                Diagnostics: gateAssessment.Result.Diagnostics);

        var initialStatus = command.Async && queue is not null ? GenerationJobStatus.Queued : GenerationJobStatus.Running;
        var jobId = Guid.NewGuid();
        var workItem = initialStatus == GenerationJobStatus.Queued
            ? new GenerationWorkItem(projectId, jobId, actor, version, input,
                mode == PlanningSchemas.EvidenceModeSynthetic, resolved?.Constraints, access.SessionVersion)
            : null;
        var workJson = workItem is null
            ? null
            : System.Text.Json.JsonSerializer.Serialize(workItem,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var startedJob = new GenerationJob(jobId, projectId, actor, key, land.Id, requirement.Id,
            initialStatus, null, null, null, mode, seed, PlanningClock.Now(time), null, [],
            regulatory.EvidencePackId ?? resolved?.RuleSetVersion, workJson);
        switch (await jobs.TryStartAsync(startedJob, version, token).ConfigureAwait(false))
        {
            case ProtectedWriteStatus.Denied: return new(PlanningStatus.NotFound);
            case ProtectedWriteStatus.Conflict:
                return await ReplayAsync(projectId, actor, key, command, token).ConfigureAwait(false)
                    ?? new PlanningResult<GenerationJobView>(PlanningStatus.Conflict, Code: "IDEMPOTENCY_CONFLICT");
        }

        if (initialStatus == GenerationJobStatus.Queued)
        {
            try { queue!.Enqueue(workItem!); }
            catch (InvalidOperationException) when (jobs.SupportsDurableQueue)
            {
                // The committed DB work is authoritative. A full wake-up channel does not cancel it.
            }
            catch (InvalidOperationException)
            {
                await jobs.TryAbandonAsync(startedJob, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
                return new(PlanningStatus.DependencyUnavailable, Code: "GENERATION_QUEUE_UNAVAILABLE");
            }
            return PlanningResult<GenerationJobView>.Ok(new(startedJob with { QueuedWorkJson = null }, []));
        }

        return await ExecuteAndCompleteJobAsync(startedJob, version, input, mode == PlanningSchemas.EvidenceModeSynthetic,
                resolved?.Constraints, token)
            .ConfigureAwait(false);
    }

    public async Task<PlanningResult<PlanComparisonResultDto>> CompareAlternativesAsync(
        Guid projectId, Guid jobId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var job = jobId == Guid.Empty ? null : await jobs.GetAsync(projectId, jobId, token).ConfigureAwait(false);
        if (job is null) return new(PlanningStatus.NotFound);
        if (job.Status != GenerationJobStatus.Succeeded)
            return new(PlanningStatus.Conflict, Code: "GENERATION_NOT_SUCCESSFUL");
        var candidates = await jobs.GetCandidatesAsync(projectId, jobId, token).ConfigureAwait(false);
        if (candidates.Count == 0)
            return new(PlanningStatus.ValidationFailed, Code: "NO_CANDIDATES_AVAILABLE");
        try
        {
            var comparison = await compute.CompareAlternativesAsync(
                projectId, job.Id, job.LandRevisionId, job.RequirementsRevisionId, candidates, token).ConfigureAwait(false);
            return PlanningResult<PlanComparisonResultDto>.Ok(comparison);
        }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<PlanComparisonResultDto>(failure); }
    }

    public async Task<PlanningResult<GenerationJobView>> ExecuteQueuedAsync(GenerationWorkItem work, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(work);
        var existing = await jobs.GetAsync(work.ProjectId, work.JobId, token).ConfigureAwait(false);
        if (existing is null) return new(PlanningStatus.NotFound);
        if (existing.RequestedBy != work.ActorId || existing.ProjectId != work.ProjectId
            || existing.Id != work.JobId || work.Input.ProjectId != existing.ProjectId
            || work.Input.LandRevisionId != existing.LandRevisionId
            || work.Input.RequirementsRevisionId != existing.RequirementsRevisionId
            || work.Input.Seed != existing.Seed || work.SyntheticReviewedSetbacks != (existing.EvidenceMode == PlanningSchemas.EvidenceModeSynthetic))
            return new(PlanningStatus.Conflict, Code: "QUEUED_INPUT_MISMATCH");
        if (existing.Status != GenerationJobStatus.Queued)
            return new(PlanningStatus.Conflict, new(existing, await jobs.GetCandidatesAsync(work.ProjectId, work.JobId, token).ConfigureAwait(false)));

        var claimed = await jobs.TryMarkRunningAsync(work.ProjectId, work.JobId, work.ActorId, work.AuthorizationVersion, token)
            .ConfigureAwait(false);
        if (claimed != ProtectedWriteStatus.Written)
        {
            // Exact Queued CAS: do not fail a job already claimed by another executor.
            await jobs.TryAbandonAsync(existing, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
            return new(PlanningStatus.Conflict);
        }

        var running = existing with { Status = GenerationJobStatus.Running };
        return await ExecuteAndCompleteJobAsync(running, work.AuthorizationVersion, work.Input, work.SyntheticReviewedSetbacks,
                work.ApplicableConstraints, token)
            .ConfigureAwait(false);
    }

    public async Task<PlanningResult<GenerationJobView>> ExecuteClaimedAsync(GenerationWorkItem work, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(work);
        var existing = await jobs.GetAsync(work.ProjectId, work.JobId, token).ConfigureAwait(false);
        if (existing is null) return new(PlanningStatus.NotFound);
        if (existing.Status != GenerationJobStatus.Running)
            return new(PlanningStatus.Conflict, new(existing, await jobs.GetCandidatesAsync(work.ProjectId, work.JobId, token).ConfigureAwait(false)));
        if (existing.RequestedBy != work.ActorId || existing.ProjectId != work.ProjectId
            || existing.Id != work.JobId || work.Input.ProjectId != existing.ProjectId
            || work.Input.LandRevisionId != existing.LandRevisionId
            || work.Input.RequirementsRevisionId != existing.RequirementsRevisionId
            || work.Input.Seed != existing.Seed || work.SyntheticReviewedSetbacks != (existing.EvidenceMode == PlanningSchemas.EvidenceModeSynthetic))
            return new(PlanningStatus.Conflict, Code: "QUEUED_INPUT_MISMATCH");
        if (await jobs.TryAuthorizeClaimedAsync(existing, work.AuthorizationVersion, token).ConfigureAwait(false) != ProtectedWriteStatus.Written)
        {
            await jobs.TryAbandonAsync(existing, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
            return new(PlanningStatus.Conflict, Code: "GENERATION_AUTHORITY_REVOKED");
        }

        return await ExecuteAndCompleteJobAsync(existing, work.AuthorizationVersion, work.Input, work.SyntheticReviewedSetbacks,
                work.ApplicableConstraints, token)
            .ConfigureAwait(false);
    }

    private async Task<PlanningResult<GenerationJobView>> ExecuteAndCompleteJobAsync(
        GenerationJob running, long version, GenerationInputDto input, bool syntheticReviewedSetbacks,
        ApplicableRegulatoryConstraintsDto? applicableConstraints, CancellationToken token)
    {
        GenerationResultDto result;
        var usedV3 = false;
        try
        {
            // V3 routing: only when the provider supplies a context (BuildMind:V3:GenerationEngine = v3). Rollback = v2.
            var v3 = v3Context is null ? null : await v3Context.GetAsync(input, token).ConfigureAwait(false);
            usedV3 = v3 is not null;
            result = v3 is null
                ? await compute.RunGenerationAsync(input, syntheticReviewedSetbacks, applicableConstraints, token).ConfigureAwait(false)
                : await compute.RunGenerationV3Async(input, v3.Site, v3.Regulation, v3.Design, v3.Requirements, token).ConfigureAwait(false);
            if (result.ProjectId != running.ProjectId || result.LandRevisionId != running.LandRevisionId
                || result.RequirementsRevisionId != running.RequirementsRevisionId || result.Seed != running.Seed
                || result.Alternatives.Any(a => a.Geometry.ProjectId != running.ProjectId
                    || a.Geometry.LandRevisionId != running.LandRevisionId || a.Geometry.RequirementsRevisionId != running.RequirementsRevisionId))
                throw new DependencyFailureException("python", DependencyFailureKind.UnexpectedResponse);
        }
        catch (DependencyFailureException failure)
        {
            var failed = running with
            {
                Status = GenerationJobStatus.Failed, Outcome = GenerationOutcomes.Unavailable,
                ReasonCode = failure.Code, CompletedAtUtc = PlanningClock.Now(time),
            };
            if (await jobs.TryCompleteAsync(failed, [], version, CancellationToken.None).ConfigureAwait(false) != ProtectedWriteStatus.Written)
                await jobs.TryAbandonAsync(running, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
            return LandService.DependencyFailure<GenerationJobView>(failure);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            var cancelled = running with
            {
                Status = GenerationJobStatus.Failed, Outcome = GenerationOutcomes.Unavailable,
                ReasonCode = "GENERATION_CANCELLED", CompletedAtUtc = PlanningClock.Now(time),
            };
            if (await jobs.TryCompleteAsync(cancelled, [], version, CancellationToken.None).ConfigureAwait(false) != ProtectedWriteStatus.Written)
                await jobs.TryAbandonAsync(running, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception)
        {
            var failed = running with
            {
                Status = GenerationJobStatus.Failed, Outcome = GenerationOutcomes.Unavailable,
                ReasonCode = "GENERATION_EXECUTION_FAILED", CompletedAtUtc = PlanningClock.Now(time),
            };
            if (await jobs.TryCompleteAsync(failed, [], version, CancellationToken.None).ConfigureAwait(false) != ProtectedWriteStatus.Written)
                await jobs.TryAbandonAsync(running, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        var success = result.Outcome == GenerationOutcomes.Success;
        var now = PlanningClock.Now(time);
        var candidates = success
            ? result.Alternatives.Select((alternative, index) =>
            {
                var json = JsonSerializer.Serialize(alternative.Geometry, PlanEditorJson.StrictOptions);
                return new GenerationCandidate(alternative.Geometry.PlanId, running.Id, running.ProjectId, index, alternative.Geometry,
                    json, PlanRevisionService.ComputeGeometryHash(json), alternative.Metrics, alternative.Validation,
                    alternative.DiversitySignature.Value, now);
            }).ToArray()
            : [];
        var completed = running with
        {
            Status = success ? GenerationJobStatus.Succeeded : GenerationJobStatus.Failed,
            Outcome = result.Outcome, ReasonCode = result.ReasonCode, AlgorithmVersion = result.AlgorithmVersion,
            CompletedAtUtc = now, Diagnostics = result.Diagnostics,
        };
        if (await jobs.TryCompleteAsync(completed, candidates, version, token).ConfigureAwait(false) != ProtectedWriteStatus.Written)
        {
            await jobs.TryAbandonAsync(running, PlanningClock.Now(time), CancellationToken.None).ConfigureAwait(false);
            return new(PlanningStatus.NotFound); // authorization or applicable inputs changed; no candidates published
        }

        // WP08: the V3 outcome is recorded for every V3 run, successful or not, so the customer is told what
        // happened and why. Alternatives are recorded when there are any.
        if (usedV3 && v3Sink is not null)
            await v3Sink.StoreAsync(running.RequestedBy, running.ProjectId, running.Id,
                candidates.Select(c => c.Geometry.PlanId).ToList(), token).ConfigureAwait(false);
        var view = new GenerationJobView(completed, candidates);
        return success
            ? PlanningResult<GenerationJobView>.Ok(view)
            : new(PlanningStatus.GenerationUnsuccessful, view, result.ReasonCode, result.Diagnostics);
    }

    private async Task<PlanningResult<GenerationJobView>?> ReplayAsync(Guid projectId, Guid actor, string key,
        StartGenerationCommand command, CancellationToken token)
    {
        var existing = await jobs.FindByKeyAsync(projectId, actor, key, token).ConfigureAwait(false);
        if (existing is null) return null;
        if (existing.LandRevisionId != command.ExpectedLandRevisionId
            || existing.RequirementsRevisionId != command.ExpectedRequirementsRevisionId
            || command.Seed is { } seed && seed != existing.Seed)
            return new(PlanningStatus.Conflict, Code: "IDEMPOTENCY_KEY_REUSED");
        if (existing.Status is GenerationJobStatus.Running or GenerationJobStatus.Queued)
            return new(PlanningStatus.GenerationInProgress, Code: "GENERATION_IN_PROGRESS");
        var view = new GenerationJobView(existing, await jobs.GetCandidatesAsync(projectId, existing.Id, token).ConfigureAwait(false));
        return existing.Status == GenerationJobStatus.Succeeded
            ? PlanningResult<GenerationJobView>.Ok(view)
            : new(PlanningStatus.GenerationUnsuccessful, view, existing.ReasonCode, existing.Diagnostics);
    }

    internal static (RoomProgramDto? Program, string Code) BuildRoomProgram(RequirementRevision requirement, GenerationPolicy policy)
    {
        var isSyntheticV1 = requirement.CatalogueVersion == GenerationSchemas.RoomCatalogue;
        var isResidentialV2 = requirement.CatalogueVersion == GenerationSchemas.ResidentialRoomCatalogue;
        if (!isSyntheticV1 && !isResidentialV2)
            return (null, "CATALOGUE_UNSUPPORTED");

        var floorCount = requirement.Content.FloorCount;
        if (isSyntheticV1 && floorCount != 1)
            return (null, "FLOOR_SCOPE_UNSUPPORTED");
        if (isResidentialV2 && floorCount is < 1 or > 3)
            return (null, "FLOOR_SCOPE_UNSUPPORTED");

        var rooms = new List<RoomSlotDto>();
        var presentRoomTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var room in requirement.Content.GroundFloorRooms.OrderBy(r => r.RoomType, StringComparer.Ordinal))
        {
            if (room.Count <= 0)
                continue;
            if (!policy.RoomDimensions.TryGetValue(room.RoomType, out var dimensions))
                return (null, "ROOM_TYPE_UNSUPPORTED");
            presentRoomTypes.Add(room.RoomType);
            for (var index = 0; index < room.Count; index++)
                rooms.Add(new RoomSlotDto
                {
                    SlotId = DeterministicIds.From($"slot|{requirement.Id:N}|{room.RoomType}|{index}"),
                    RoomType = room.RoomType,
                    Dimensions = dimensions,
                    AssignedFloorLevel = AssignFloorLevel(room.RoomType, index, room.Count, floorCount),
                });
        }

        // Map optional additionalSpaces when the policy defines explicit dimensions for them (extended residential planning).
        var dimByLower = policy.RoomDimensions.ToDictionary(kvp => kvp.Key, kvp => kvp, StringComparer.OrdinalIgnoreCase);
        foreach (var space in requirement.Content.AdditionalSpaces.OrderBy(s => s.Option, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(space.Option))
                continue;
            if (!dimByLower.TryGetValue(space.Option.Trim(), out var matched))
                continue;
            if (!presentRoomTypes.Add(matched.Key))
                continue;
            rooms.Add(new RoomSlotDto
            {
                SlotId = DeterministicIds.From($"slot|{requirement.Id:N}|add|{matched.Key}"),
                RoomType = matched.Key,
                Dimensions = matched.Value,
                AssignedFloorLevel = AssignFloorLevel(matched.Key, 0, 1, floorCount),
            });
        }

        if (floorCount > 1 && rooms.Count > 0)
        {
            var stairDims = policy.RoomDimensions.TryGetValue(GenerationRoomTypes.Staircase, out var configuredStair)
                ? configuredStair
                : new RoomDimensionsDto { MinWidthM = 2.4, MinDepthM = 2.4 };
            for (var level = 0; level < floorCount; level++)
            {
                if (rooms.Any(r => r.RoomType == GenerationRoomTypes.Staircase && r.AssignedFloorLevel == level))
                    continue;
                rooms.Add(new RoomSlotDto
                {
                    SlotId = DeterministicIds.From($"slot|{requirement.Id:N}|staircase|{level}"),
                    RoomType = GenerationRoomTypes.Staircase,
                    Dimensions = stairDims,
                    AssignedFloorLevel = level,
                });
            }
        }

        if (rooms.Count is 0 or > MaxRooms)
            return (null, "ROOM_PROGRAM_SIZE_UNSUPPORTED");
        return (new RoomProgramDto
        {
            Level = 0,
            CatalogueVersion = requirement.CatalogueVersion,
            Rooms = rooms,
            EffectiveFloorCount = floorCount,
        }, "");
    }

    private static int AssignFloorLevel(string roomType, int indexInType, int totalOfType, int floorCount)
    {
        if (floorCount <= 1) return 0;
        return roomType switch
        {
            GenerationRoomTypes.LivingRoom => 0,
            GenerationRoomTypes.Kitchen => 0,
            GenerationRoomTypes.DiningRoom => 0,
            GenerationRoomTypes.Veranda => 0,
            GenerationRoomTypes.Garage => 0,
            GenerationRoomTypes.Utility => 0,
            GenerationRoomTypes.Bathroom => indexInType == 0 ? 0 : 1 + ((indexInType - 1) % (floorCount - 1)),
            GenerationRoomTypes.Bedroom => totalOfType >= 3 && indexInType == 0 ? 0 : 1 + (indexInType % (floorCount - 1)),
            GenerationRoomTypes.Study => 1,
            GenerationRoomTypes.Balcony => 1,
            GenerationRoomTypes.StoreRoom => totalOfType > 1 ? 1 + (indexInType % (floorCount - 1)) : 0,
            _ => 0,
        };
    }

    internal static IReadOnlyList<AdjacencyPreferenceDto> BuildAdjacency(RequirementRevision requirement, RoomProgramDto program)
    {
        var first = program.Rooms.GroupBy(r => r.RoomType).ToDictionary(g => g.Key, g => g.First().SlotId);
        var pairs = new HashSet<(Guid, Guid)>();
        var result = new List<AdjacencyPreferenceDto>();
        foreach (var relation in requirement.Content.Relationships)
        {
            if (relation.Kind is not (GenerationAdjacencyRelationships.Adjacent or GenerationAdjacencyRelationships.Separated)
                || !first.TryGetValue(relation.SourceRoomType, out var from) || !first.TryGetValue(relation.TargetRoomType, out var to)
                || from == to)
                continue;
            var pair = from.CompareTo(to) < 0 ? (from, to) : (to, from);
            if (pairs.Add(pair))
                result.Add(new AdjacencyPreferenceDto { FromSlotId = from, ToSlotId = to, Relationship = relation.Kind });
        }
        return result;
    }

    /// <summary>Synthetic, explicitly labelled REVIEWED evidence for local development (never real rules).</summary>
    internal static RegulatoryEvidenceDto SyntheticEvidence(LandRevision land, GenerationPolicy policy) => new()
    {
        Status = RegulatoryEvidenceStatuses.Reviewed,
        RuleSetVersion = policy.SyntheticRuleSetVersion,
        Constraints = Enumerable.Range(0, land.EdgeCount).Select(edge => new ReviewedConstraintDto
        {
            RuleId = $"synthetic-setback-edge-{edge}",
            Type = GenerationConstraintTypes.Setback,
            Source = new SourceProvenanceDto
            {
                SourceVersion = policy.Version, SourceLocator = $"captain-synthetic-fixture/edge/{edge}",
                Jurisdiction = "Synthetic fixture only - not a real jurisdiction",
            },
            ParcelEdgeIndex = edge,
            DistanceM = policy.SyntheticSetbackM!.Value,
            Applicability = new ConstraintApplicabilityDto { Status = "APPLICABLE", Basis = "Synthetic development fixture" },
            ReviewedBy = SyntheticReviewer,
            ReviewReference = "synthetic-fixture-not-reviewed",
        }).ToArray(),
        Gaps = [],
    };

    internal static RegulatoryEvidenceDto MissingEvidence(string gap) => new()
    {
        Status = RegulatoryEvidenceStatuses.Missing, RuleSetVersion = null, Constraints = [],
        Gaps = [new EvidenceGapDto { Code = gap }],
    };

    internal static RegulatoryEvidenceDto ApplyResolvedSetbacks(
        RegulatoryEvidenceDto source, IReadOnlyList<double>? mappedSetbacks)
    {
        if (mappedSetbacks is null || source.Constraints.Count != mappedSetbacks.Count || source.Constraints.Count == 0)
            return source;
        return new RegulatoryEvidenceDto
        {
            Status = source.Status,
            RuleSetVersion = source.RuleSetVersion,
            Constraints = source.Constraints.Select((c, i) => new ReviewedConstraintDto
            {
                RuleId = c.RuleId,
                Type = c.Type,
                Source = c.Source,
                ParcelEdgeIndex = c.ParcelEdgeIndex,
                DistanceM = mappedSetbacks[i],
                Applicability = c.Applicability,
                ReviewedBy = c.ReviewedBy,
                ReviewReference = c.ReviewReference,
            }).ToArray(),
            Gaps = source.Gaps,
        };
    }
}

public sealed record RegulatoryEvidenceSelection(RegulatoryEvidenceDto Evidence, string? EvidencePackId = null);

/// <summary>Selects regulatory evidence for generation according to the policy's evidence mode.</summary>
public interface IRegulatoryEvidenceProvider
{
    string Mode(GenerationPolicy policy);

    /// <summary>Dependency failures propagate (fail closed); the caller maps them to 503/504.</summary>
    Task<RegulatoryEvidenceSelection> GetAsync(Guid projectId, LandRevision land, Guid requirementsRevisionId, GenerationPolicy policy,
        CancellationToken token);
}

/// <summary>"synthetic-fixture" or MISSING. Never invents real rule values.</summary>
public sealed class PolicyRegulatoryEvidenceProvider : IRegulatoryEvidenceProvider
{
    public string Mode(GenerationPolicy policy) =>
        policy.EvidenceMode == PlanningSchemas.EvidenceModeSynthetic && policy.SyntheticSetbackM is >= 0
            && !string.IsNullOrWhiteSpace(policy.SyntheticRuleSetVersion)
            ? PlanningSchemas.EvidenceModeSynthetic
            : PlanningSchemas.EvidenceModeNone;

    public Task<RegulatoryEvidenceSelection> GetAsync(Guid projectId, LandRevision land, Guid requirementsRevisionId,
        GenerationPolicy policy, CancellationToken token) =>
        Task.FromResult(new RegulatoryEvidenceSelection(Mode(policy) == PlanningSchemas.EvidenceModeSynthetic
            ? GenerationService.SyntheticEvidence(land, policy)
            : GenerationService.MissingEvidence("REGULATORY_EVIDENCE_NOT_INTEGRATED")));
}

/// <summary>
/// "rag-constraints" mode: consumes the existing M7 constraint contract (<see cref="IRegulatoryConstraintSource"/>) and
/// the existing <see cref="ConstraintEvidenceGate"/> unchanged. FAIL CLOSED:
/// <list type="bullet">
/// <item>the RAG dependency failing propagates (no generation; 503/504);</item>
/// <item>synthetic constraint packs never count as reviewed (<c>allowSynthetic: false</c>);</item>
/// <item>even fully verified kinds are passed to generation as UNVERIFIED with the gap
/// <c>PARCEL_EDGE_ROLE_MAPPING_UNAPPROVED</c>: mapping front/rear/side rules to parcel edges is an open M6 decision
/// (doc 29 Â§11), so no setback value is placed on an edge and generation truthfully answers NEEDS_REVIEW.</item>
/// </list>
/// The evidence pack id is returned for traceability on the generation job.
/// </summary>
public sealed class RagRegulatoryEvidenceProvider(
    IRegulatoryConstraintSource constraints, IProjectRepository projects, PolicyRegulatoryEvidenceProvider fallback)
    : IRegulatoryEvidenceProvider
{
    public static readonly RegulatoryConstraintKind[] MandatoryKinds =
        [RegulatoryConstraintKind.FrontSetbackMin, RegulatoryConstraintKind.RearSpaceMin, RegulatoryConstraintKind.SideSpaceMin];

    public string Mode(GenerationPolicy policy) =>
        policy.EvidenceMode == PlanningSchemas.EvidenceModeRag ? PlanningSchemas.EvidenceModeRag : fallback.Mode(policy);

    public async Task<RegulatoryEvidenceSelection> GetAsync(Guid projectId, LandRevision land, Guid requirementsRevisionId,
        GenerationPolicy policy, CancellationToken token)
    {
        if (Mode(policy) != PlanningSchemas.EvidenceModeRag)
            return await fallback.GetAsync(projectId, land, requirementsRevisionId, policy, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(policy.Jurisdiction))
            return new(GenerationService.MissingEvidence("JURISDICTION_NOT_CONFIGURED"));
        var project = await projects.GetByIdAsync(projectId, token).ConfigureAwait(false);
        if (project is null)
            return new(GenerationService.MissingEvidence("PROJECT_REVISION_UNAVAILABLE"));

        var pack = await constraints.GetConstraintsAsync(new RegulatoryConstraintQuery(policy.Jurisdiction, MandatoryKinds,
            new ConstraintBinding(projectId, project.Revision, land.Id, requirementsRevisionId), ResidentialOnly: true), token)
            .ConfigureAwait(false);
        var assessment = ConstraintEvidenceGate.Assess(pack, MandatoryKinds, allowSynthetic: false);
        var gaps = assessment.Gaps.ToList();
        var status = assessment.RegulatoryEvidenceStatus;
        if (status == RegulatoryEvidenceStatuses.Reviewed)
        {
            status = RegulatoryEvidenceStatuses.Unverified;
            gaps.Add("PARCEL_EDGE_ROLE_MAPPING_UNAPPROVED");
        }
        if (gaps.Count == 0)
            gaps.Add("REGULATORY_EVIDENCE_INCOMPLETE");
        return new(new RegulatoryEvidenceDto
        {
            Status = status,
            RuleSetVersion = status == RegulatoryEvidenceStatuses.Missing ? null : assessment.RuleSetVersion,
            Constraints = [],
            Gaps = gaps.Distinct(StringComparer.Ordinal).Select(code => new EvidenceGapDto { Code = code }).ToArray(),
        }, pack.EvidencePackId);
    }
}

public sealed record SaveCandidateCommand(string? ChangeSummary);
public sealed record CreateManualPlanCommand(PlanGeometryDto? Geometry, string? ChangeSummary);

/// <summary>Saves one generated candidate as a new plan (revision 1) after server-side re-validation.</summary>
public sealed class PlanSaveService(
    PlanningAccess access, IGenerationJobStore jobs, ILandRevisionStore lands, IRequirementRevisionRepository requirements,
    IGenerationPolicyProvider policies, IPlanningComputeClient compute, IPlanCreationStore plans, TimeProvider time,
    IApplicableRegulatoryConstraintResolver? constraintResolver = null, PlanCurrencyService? currency = null,
    BuildMind.Application.Features.PlanEditor.Versioning.IPlanRevisionStore? saved = null)
{
    public async Task<PlanningResult<PlanRevisionSnapshot>> SaveCandidateAsync(
        Guid projectId, Guid jobId, Guid candidateId, SaveCandidateCommand command, CancellationToken token)
    {
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        if (command.ChangeSummary is { Length: > 500 })
            return new(PlanningStatus.ValidationFailed, Code: "CHANGE_SUMMARY_TOO_LONG");
        var job = jobId == Guid.Empty ? null : await jobs.GetAsync(projectId, jobId, token).ConfigureAwait(false);
        if (job is null) return new(PlanningStatus.NotFound);
        if (job.Status != GenerationJobStatus.Succeeded) return new(PlanningStatus.Conflict, Code: "GENERATION_NOT_SUCCESSFUL");
        var candidate = (await jobs.GetCandidatesAsync(projectId, jobId, token).ConfigureAwait(false))
            .SingleOrDefault(c => c.Id == candidateId);
        if (candidate is null) return new(PlanningStatus.NotFound);

        if (job.Id != jobId
            || job.ProjectId != projectId
            || candidate.Id != candidateId
            || candidate.JobId != jobId
            || candidate.ProjectId != projectId
            || candidate.Geometry.ProjectId != projectId
            || candidate.Geometry.PlanId != candidateId
            || candidate.Geometry.LandRevisionId != job.LandRevisionId
            || candidate.Geometry.RequirementsRevisionId != job.RequirementsRevisionId)
        {
            return new(PlanningStatus.ValidationFailed,
                Code: "CANDIDATE_IDENTITY_MISMATCH");
        }

        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        var requirement = await requirements.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land?.Id != job.LandRevisionId || requirement?.Id != job.RequirementsRevisionId)
            return new(PlanningStatus.StaleInputs, Code: "STALE_INPUT_REVISIONS");

        // Roles, site context, rules and the envelope can change without a new revision id.
        try
        {
            if (currency is not null && await currency.ForJobAsync(projectId, jobId, token).ConfigureAwait(false) is { Current: false })
                return new(PlanningStatus.StaleInputs, Code: PlanCurrency.StaleCode);
        }
        catch (DependencyFailureException failure) { return LandService.DependencyFailure<PlanRevisionSnapshot>(failure); }

        // A layout already saved is reopened as it stands (its latest revision); nothing new is written.
        if (saved is not null
            && await saved.GetCurrentAsync(projectId, candidate.Geometry.PlanId, token).ConfigureAwait(false) is { } existing)
            return PlanningResult<PlanRevisionSnapshot>.Ok(existing);

        var policy = policies.Get();
        var synthetic = job.EvidenceMode == PlanningSchemas.EvidenceModeSynthetic;
        if (synthetic && policy?.SyntheticSetbackM is null)
            return new(PlanningStatus.PolicyUnavailable, Code: "GENERATION_POLICY_UNAVAILABLE");
        var resolved = constraintResolver is null
            ? null
            : await constraintResolver.ResolveAsync(projectId, land, policy, token, requirement.Content.FloorCount).ConfigureAwait(false);
        var check = await ValidateAsync(compute, land, requirement, candidate.Geometry,
            candidate.GeometryJson, candidate.GeometryHash,
            synthetic ? policy!.SyntheticSetbackM : null, token, policy, resolved).ConfigureAwait(false);
        if (check.Status != PlanningStatus.Success) return new(check.Status, Code: check.Code);
        if (!check.Value!.GeometryValid || check.Value.RequirementsMatch != true)
            return new(PlanningStatus.ValidationFailed, Code: "CANDIDATE_REVALIDATION_FAILED", Diagnostics: check.Value.Diagnostics);

        var now = PlanningClock.Now(time);
        var evidence = IssueEvidence(projectId, candidate.Geometry.PlanId, candidate.GeometryHash, check.Value,
            synthetic ? PlanningSchemas.SyntheticEvidenceStatus : PlanningSchemas.UnverifiedEvidenceStatus, now);
        var revision = new PlanRevisionSnapshot(Guid.NewGuid(), candidate.Geometry.PlanId, projectId, null, 1,
            candidate.Geometry.SchemaVersion, candidate.GeometryJson, candidate.GeometryHash, land.Id, requirement.Id,
            evidence.Reference, null, actor, now,
            command.ChangeSummary ?? $"Saved generated alternative {candidate.Ordinal + 1} (preliminary)");
        return await plans.TryCreateAsync(revision, evidence, version, token).ConfigureAwait(false) switch
        {
            ProtectedWriteStatus.Written => PlanningResult<PlanRevisionSnapshot>.Ok(revision),
            ProtectedWriteStatus.Conflict => new(PlanningStatus.Conflict, Code: "PLAN_ALREADY_SAVED"),
            _ => new(PlanningStatus.NotFound),
        };
    }

    /// <summary>Creates a new manual 2D draft floor plan (revision 1) after full server-side geometry and requirement validation.</summary>
    public async Task<PlanningResult<PlanRevisionSnapshot>> CreateManualPlanAsync(
        Guid projectId, CreateManualPlanCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        if (command.ChangeSummary is { Length: > 500 })
            return new(PlanningStatus.ValidationFailed, Code: "CHANGE_SUMMARY_TOO_LONG");
        if (command.Geometry is null || command.Geometry.Floors is null || command.Geometry.Floors.Count == 0)
            return new(PlanningStatus.ValidationFailed, Code: "MANUAL_PLAN_GEOMETRY_REQUIRED");
        if (command.Geometry.Floors.Count != 1 || command.Geometry.Floors.Any(f => f.Level != 0))
            return new(PlanningStatus.ValidationFailed, Code: "FLOOR_SCOPE_UNSUPPORTED");

        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        var requirement = await requirements.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land is null || requirement is null)
            return new(PlanningStatus.InputsMissing, Code: land is null ? "LAND_REVISION_MISSING" : "REQUIREMENTS_REVISION_MISSING");

        if ((command.Geometry.ProjectId != Guid.Empty && command.Geometry.ProjectId != projectId)
            || (command.Geometry.LandRevisionId != Guid.Empty && command.Geometry.LandRevisionId != land.Id)
            || (command.Geometry.RequirementsRevisionId != Guid.Empty && command.Geometry.RequirementsRevisionId != requirement.Id))
            return new(PlanningStatus.StaleInputs, Code: "STALE_INPUT_REVISIONS");

        var planId = Guid.NewGuid();
        var normalized = new PlanGeometryDto
        {
            SchemaVersion = GeometrySchemaInfo.DraftVersion,
            ProjectId = projectId,
            PlanId = planId,
            LandRevisionId = land.Id,
            RequirementsRevisionId = requirement.Id,
            CoordinateSystem = land.Land.CoordinateSystem,
            Floors = command.Geometry.Floors,
        };
        var geometryJson = JsonSerializer.Serialize(normalized, PlanEditorJson.StrictOptions);
        var geometryHash = PlanRevisionService.ComputeGeometryHash(geometryJson);

        var policy = policies.Get();
        var synthetic = policy is { EvidenceMode: PlanningSchemas.EvidenceModeSynthetic, SyntheticSetbackM: not null };
        var resolved = constraintResolver is null
            ? null
            : await constraintResolver.ResolveAsync(projectId, land, policy, token, requirement.Content.FloorCount).ConfigureAwait(false);
        var check = await ValidateAsync(compute, land, requirement, normalized, geometryJson, geometryHash,
            synthetic ? policy!.SyntheticSetbackM : null, token, policy, resolved).ConfigureAwait(false);
        if (check.Status != PlanningStatus.Success) return new(check.Status, Code: check.Code);
        if (!check.Value!.GeometryValid || check.Value.RequirementsMatch != true)
            return new(PlanningStatus.ValidationFailed, Code: "MANUAL_PLAN_VALIDATION_FAILED", Diagnostics: check.Value.Diagnostics);

        var now = PlanningClock.Now(time);
        var evidence = IssueEvidence(projectId, planId, geometryHash, check.Value,
            synthetic ? PlanningSchemas.SyntheticEvidenceStatus : PlanningSchemas.UnverifiedEvidenceStatus, now);
        if (evidence.Reference.HasBlockingIssues)
            return new(PlanningStatus.ValidationFailed, Code: "MANUAL_PLAN_VALIDATION_FAILED", Diagnostics: check.Value.Diagnostics);

        var revision = new PlanRevisionSnapshot(Guid.NewGuid(), planId, projectId, null, 1,
            normalized.SchemaVersion, geometryJson, geometryHash, land.Id, requirement.Id,
            evidence.Reference, null, actor, now,
            string.IsNullOrWhiteSpace(command.ChangeSummary) ? "Manual 2D draft floor plan" : command.ChangeSummary.Trim());
        return await plans.TryCreateAsync(revision, evidence, version, token).ConfigureAwait(false) switch
        {
            ProtectedWriteStatus.Written => PlanningResult<PlanRevisionSnapshot>.Ok(revision),
            ProtectedWriteStatus.Conflict => new(PlanningStatus.Conflict, Code: "PLAN_ALREADY_SAVED"),
            _ => new(PlanningStatus.NotFound),
        };
    }

    /// <summary>Computes expected room counts consistently across generation, save, manual creation, and edit validation.</summary>
    public static Dictionary<string, int> ResolveExpectedRoomCounts(RequirementRevision requirement, GenerationPolicy? policy)
    {
        if (policy is not null && GenerationService.BuildRoomProgram(requirement, policy).Program is { } program)
        {
            var counts = program.Rooms.Where(r => r.RoomType != GenerationRoomTypes.Staircase)
                .GroupBy(r => r.RoomType, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var stairCount = requirement.Content.GroundFloorRooms
                .Where(r => r.RoomType == GenerationRoomTypes.Staircase)
                .Sum(r => r.Count);
            if (stairCount > 0)
                counts[GenerationRoomTypes.Staircase] = stairCount;
            return counts;
        }
        return requirement.Content.GroundFloorRooms.Where(r => r.Count > 0)
            .ToDictionary(r => r.RoomType, r => r.Count, StringComparer.Ordinal);
    }

    internal static async Task<PlanningResult<PlanCheckResult>> ValidateAsync(IPlanningComputeClient compute, LandRevision land,
        RequirementRevision requirement, PlanGeometryDto geometry, string geometryJson, string geometryHash,
        double? setbackM, CancellationToken token, GenerationPolicy? policy = null, ResolvedRegulatoryProfile? resolved = null)
    {
        try
        {
            var counts = ResolveExpectedRoomCounts(requirement, policy);
            // A configured resolver is authoritative: the flat sample setback is only used when there is none.
            var setbacks = resolved is null
                ? (setbackM is { } distance ? Enumerable.Repeat(distance, land.EdgeCount).ToArray() : null)
                : resolved.MappedEdgeSetbacksM;
            return PlanningResult<PlanCheckResult>.Ok(await compute.ValidatePlanAsync(
                new PlanCheckRequest(land.ProjectId, land.Id, land.Land, setbacks, counts, geometry, geometryJson, geometryHash,
                    resolved?.Constraints), token).ConfigureAwait(false));
        }
        catch (DependencyFailureException failure)
        {
            return LandService.DependencyFailure<PlanCheckResult>(failure);
        }
    }

    internal static IssuedValidationEvidence IssueEvidence(Guid projectId, Guid planId, string geometryHash, PlanCheckResult check,
        string evidenceStatus, DateTimeOffset now)
    {
        var blocking = !check.GeometryValid || check.Diagnostics.Any(d => d.Severity == DiagnosticSeverities.Critical);
        return new IssuedValidationEvidence(projectId, planId, new PlanValidationReferenceDto
        {
            ValidationId = Guid.NewGuid(), ValidatorVersion = check.ValidatorVersion, GeometryHash = geometryHash,
            GeometryValid = check.GeometryValid, RequirementsMatch = check.RequirementsMatch,
            RegulatoryEvidenceStatus = evidenceStatus, HasBlockingIssues = blocking, ValidatedAtUtc = now,
        }, check.Diagnostics);
    }
}
