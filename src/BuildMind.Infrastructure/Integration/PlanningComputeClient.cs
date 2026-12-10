using BuildMind.Application.Features.PlanEditor.Contracts;
using System.Text.Json;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Planning;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// Captain routes on the private Python service (python-services/app/main.py): land validation, generation and plan
/// validation. Same hardened transport and internal token as <see cref="PythonServiceClient"/>; never retried.
/// Generation responses are accepted only after the existing strict M6 contract boundary parses them
/// (<see cref="GenerationContractBoundary"/>), which is the live C#↔Python contract-parity check.
/// </summary>
internal sealed class PlanningComputeClient(PythonServiceClient python, CaptainIntegration.V3.V3RunCapture? v3Capture = null)
    : IPlanningComputeClient
{
    private const string LandSchema = "captain-land-validation/1";
    private const string FeasibilitySchema = "captain-land-feasibility/1";
    private const string RunSchema = "captain-generation-run/1";
    private const string RunSchemaV2 = "captain-generation-run/2";
    private const string RunSchemaV3 = "captain-generation-run/3";
    private const string PlanSchema = "captain-plan-validation/2";

    public async Task<LandCheckResult> ValidateLandAsync(Guid projectId, Guid landRevisionId, MetricLandDto land, CancellationToken token)
    {
        var wire = await python.PostJsonAsync<object, LandWire>("internal/v1/land/validate",
            new { schemaVersion = LandSchema, projectId, landRevisionId, land },
            r => r.SchemaVersion == LandSchema && !string.IsNullOrWhiteSpace(r.Code)
                 && (!r.Valid || r.AreaM2 is > 0 && double.IsFinite(r.AreaM2.Value) && r.EdgeCount is >= 3),
            token).ConfigureAwait(false);
        return new LandCheckResult(wire.Valid, wire.Code, wire.AreaM2, wire.EdgeCount);
    }

    public async Task<LandFrameResult> BuildLandFrameAsync(LandFrameInput input, CancellationToken token)
    {
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/land/frame", new
        {
            schemaVersion = "captain-land-frame/1", sourceCrs = input.SourceCrs, sourceUnit = input.SourceUnit, calculationCrs = input.CalculationCrs,
            exterior = input.Exterior.Select(p => new[] { p.X, p.Y }).ToArray(),
            previousEdges = (input.PreviousEdges ?? []).Select(e => new { edgeId = e.EdgeId.ToString("D"), start = e.Start, end = e.End }).ToArray(),
            previousCrs = input.PreviousCrs,
            previousAnchor = input.PreviousAnchor,
        }, (_, _) => true, token).ConfigureAwait(false);
        try
        {
            if (!raw.GetProperty("valid").GetBoolean())
                return new LandFrameResult(false, raw.GetProperty("code").GetString() ?? "LAND_FRAME_INVALID", null, null, null, null, null, null);
            var frame = raw.GetProperty("frame");
            var crs = frame.GetProperty("crs").GetString()!;
            var anchor = frame.GetProperty("anchor").EnumerateArray().Select(a => a.GetDouble()).ToArray();
            var local = raw.GetProperty("localExterior").EnumerateArray()
                .Select(p => new CoordinatePointDto { X = p.GetProperty("x").GetDouble(), Y = p.GetProperty("y").GetDouble() }).ToArray();
            var digest = raw.GetProperty("geometryDigest").GetString()!;
            // Cross-runtime parity is enforced: the API recomputes the canonical digest and refuses any mismatch.
            if (anchor.Length != 2 || local.Length < 3 || LandFrameDigest.Compute(crs, anchor[0], anchor[1], local.Select(p => (p.X, p.Y)).ToArray()) != digest)
                throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
            var edges = raw.GetProperty("edges").EnumerateArray().Select(e => new LandEdge(
                Guid.Parse(e.GetProperty("edgeId").GetString()!), e.GetProperty("start").EnumerateArray().Select(v => v.GetDouble()).ToArray(),
                e.GetProperty("end").EnumerateArray().Select(v => v.GetDouble()).ToArray(), e.GetProperty("lengthM").GetDouble(),
                e.GetProperty("gridBearingDeg").GetDouble(), e.GetProperty("role").GetString()!,
                e.GetProperty("parentEdgeId").ValueKind == JsonValueKind.Null ? null : Guid.Parse(e.GetProperty("parentEdgeId").GetString()!))).ToArray();
            return new LandFrameResult(true, "VALID", local, frame.GetRawText(), digest, edges, crs, anchor);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }

    public Task<FeasibilityResultDto> AssessFeasibilityAsync(GenerationInputDto input, bool syntheticReviewedSetbacks, CancellationToken token) =>
        AssessFeasibilityAsync(input, syntheticReviewedSetbacks, null, token);

    public async Task<FeasibilityResultDto> AssessFeasibilityAsync(
        GenerationInputDto input, bool syntheticReviewedSetbacks,
        ApplicableRegulatoryConstraintsDto? applicableConstraints, CancellationToken token)
    {
        var groundRooms = input.RoomProgram.Rooms.Where(r => r.AssignedFloorLevel == 0).ToArray();
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/land/feasibility",
            new
            {
                schemaVersion = FeasibilitySchema,
                projectId = input.ProjectId,
                landRevisionId = input.LandRevisionId,
                requirementsRevisionId = input.RequirementsRevisionId,
                land = input.Land,
                roomProgram = new
                {
                    level = 0,
                    floorCount = input.RoomProgram.EffectiveFloorCount,
                    catalogueVersion = input.RoomProgram.CatalogueVersion,
                    rooms = (groundRooms.Length > 0 ? groundRooms : input.RoomProgram.Rooms).Select(r => new
                    {
                        slotId = r.SlotId,
                        roomType = r.RoomType,
                        dimensions = r.Dimensions,
                        floorLevel = r.AssignedFloorLevel,
                    }),
                },
                regulatoryEvidence = input.RegulatoryEvidence,
                syntheticReviewedSetbacks,
                applicableConstraints,
            }, (_, _) => true, token).ConfigureAwait(false);
        try
        {
            return GenerationContractBoundary.Parse<FeasibilityResultDto>(raw.GetRawText());
        }
        catch (GenerationContractException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }

    public Task<GenerationResultDto> RunGenerationAsync(GenerationInputDto input, bool syntheticReviewedSetbacks, CancellationToken token) =>
        RunGenerationAsync(input, syntheticReviewedSetbacks, null, token);

    public async Task<GenerationResultDto> RunGenerationAsync(
        GenerationInputDto input, bool syntheticReviewedSetbacks,
        ApplicableRegulatoryConstraintsDto? applicableConstraints, CancellationToken token)
    {
        var isStrictV1 = input.RoomProgram.EffectiveFloorCount == 1
            && input.RoomProgram.CatalogueVersion == GenerationSchemas.RoomCatalogue
            && input.RoomProgram.Rooms.All(r => GenerationRoomTypes.Core.Contains(r.RoomType) && r.AssignedFloorLevel == 0);
        object payload = isStrictV1
            ? new { schemaVersion = RunSchema, input, syntheticReviewedSetbacks, applicableConstraints }
            : new
            {
                schemaVersion = RunSchemaV2,
                input = ExtendedInput(input),
                syntheticReviewedSetbacks,
                applicableConstraints,
            };
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/generation/run",
            payload, (_, _) => true, token).ConfigureAwait(false);
        try
        {
            var bodyJson = raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("v3", out _)
                ? StripV3Property(raw)
                : raw.GetRawText();
            return GenerationContractBoundary.Parse<GenerationResultDto>(bodyJson);
        }
        catch (GenerationContractException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }

    private static readonly JsonSerializerOptions RegulationContextJson = new(JsonSerializerDefaults.Web); // as InternalServiceClient sends

    public async Task<EnvelopeLimits?> EnvelopeLimitsAsync(GenerationInputDto input, V3GenerationContext context, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(context);
        var (site, regulation, design) = (context.Site, context.Regulation, context.Design);
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v3/envelope/evaluate",
            new
            {
                schemaVersion = "captain-envelope-evaluate/3",
                projectId = input.ProjectId.ToString("D"),
                landRevisionId = input.LandRevisionId.ToString("D"),
                land = input.Land,
                site = new
                {
                    northBearingDeg = site.NorthBearingDeg,
                    boundaryProvenance = site.BoundaryProvenance,
                    edgeRoles = site.EdgeRoles,
                    roadCentrelines = site.RoadCentrelines,
                    exclusions = site.Exclusions.Select(e => new { kind = e.Kind, polygon = e.Polygon, provenance = e.Provenance, label = e.Label }),
                },
                regulation = new
                {
                    jurisdictionId = regulation.JurisdictionId,
                    onDate = regulation.OnDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    zone = regulation.Zone,
                    buildingUse = regulation.BuildingUse,
                    buildingType = regulation.BuildingType,
                    roadClass = regulation.RoadClass,
                    rules = regulation.Rules,
                    realRuleActivationAuthorised = false,
                },
                design = new { floorToFloorM = design.FloorToFloorM, plinthM = design.PlinthM, parapetM = design.ParapetM },
                floors = input.RoomProgram.EffectiveFloorCount,
            }, (_, _) => true, token).ConfigureAwait(false);
        return ReadEnvelopeLimits(raw, site.EdgeRoles.Count);
    }

    internal static EnvelopeLimits? ReadEnvelopeLimits(JsonElement document, int edgeCount)
    {
        if (edgeCount < 3 || !document.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.Array)
            return null;
        var setbacks = new double?[edgeCount];
        foreach (var item in evidence.EnumerateArray())
        {
            if (item.GetProperty("category").GetString() is not ("SETBACK_FRONT" or "SETBACK_REAR" or "SETBACK_SIDE")
                || item.GetProperty("status").GetString() != "APPLIED" || item.GetProperty("value").ValueKind != JsonValueKind.Number)
                continue;
            var value = item.GetProperty("value").GetDouble();
            foreach (var edge in item.GetProperty("edges").EnumerateArray().Select(e => e.GetInt32()))
                if (edge >= 0 && edge < edgeCount)
                    setbacks[edge] = Math.Max(value, setbacks[edge] ?? 0);
        }
        if (setbacks.Any(s => s is null)) return null; // nothing is invented for a side without an established setback
        double? Number(string name) => document.TryGetProperty(name, out var max) && max.ValueKind == JsonValueKind.Number
            ? max.GetDouble()
            : null;
        return new EnvelopeLimits(setbacks.Select(s => s!.Value).ToArray(), Number("maxFootprintM2"),
            Number("maxGrossFloorAreaM2"), (int?)Number("maxFloors"));
    }

    public Task<GenerationResultDto> RunGenerationV3Async(GenerationInputDto input, SiteContextV3Dto site,
        RegulationContextV3Dto regulation, DesignInputsV3Dto design, CancellationToken token) =>
        RunGenerationV3Async(input, site, regulation, design, null, token);

    public async Task<GenerationResultDto> RunGenerationV3Async(GenerationInputDto input, SiteContextV3Dto site,
        RegulationContextV3Dto regulation, DesignInputsV3Dto design, JsonElement? requirements, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(regulation);
        ArgumentNullException.ThrowIfNull(design);
        if (v3Capture is not null)
            v3Capture.LastInputStamp = PlanningInputStamp.Of(new V3GenerationContext(site, regulation, design, requirements));
        var payload = new
        {
            schemaVersion = RunSchemaV3,
            input = ExtendedInput(input),
            site = new
            {
                northBearingDeg = site.NorthBearingDeg,
                boundaryProvenance = site.BoundaryProvenance,
                edgeRoles = site.EdgeRoles,
                roadCentrelines = site.RoadCentrelines,
                exclusions = site.Exclusions.Select(e => new { kind = e.Kind, polygon = e.Polygon, provenance = e.Provenance, label = e.Label }),
            },
            regulation = new
            {
                jurisdictionId = regulation.JurisdictionId,
                onDate = regulation.OnDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                zone = regulation.Zone,
                buildingUse = regulation.BuildingUse,
                buildingType = regulation.BuildingType,
                roadClass = regulation.RoadClass,
                rules = regulation.Rules,
                realRuleActivationAuthorised = false, // STEP 8B / G06 hold: never true from this client
            },
            design = new { floorToFloorM = design.FloorToFloorM, plinthM = design.PlinthM, parapetM = design.ParapetM },
            requirements, // bm-requirements/3.0 or null (WP01)
            correlationId = v3Capture?.CorrelationId ?? System.Diagnostics.Activity.Current?.TraceId.ToString(),
            timeLimitSeconds = v3Capture?.TimeLimitSeconds,
        };
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/generation/run",
            payload, (_, _) => true, token).ConfigureAwait(false);
        if (v3Capture is not null)
        {
            v3Capture.LastV3Block = raw.TryGetProperty("v3", out var v3Block) ? v3Block.Clone() : null;
            v3Capture.LastV3Outcome = CaptainIntegration.V3.V3RunOutcome.From(v3Capture.LastV3Block);
            // A V3 request that comes back without the V3 contract, or reporting another engine, is a dependency
            // failure: V2 output is never passed off as a V3 result (WP08).
            if (v3Capture.LastV3Outcome is not { EngineVersion: "v3" })
                throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.UnexpectedResponse);
            // The exact land + regulation context of this run (serialised as sent), kept for per-revision evidence.
            var sent = JsonSerializer.SerializeToElement(payload, RegulationContextJson);
            int? parking = requirements is { ValueKind: JsonValueKind.Object } rq && rq.TryGetProperty("parkingSpaces", out var ps)
                && ps.ValueKind == JsonValueKind.Number ? ps.GetInt32() : null;
            v3Capture.LastRegulationContextJson = JsonSerializer.Serialize(new
            {
                land = sent.GetProperty("input").GetProperty("land"), regulation = sent.GetProperty("regulation"), parkingSpaces = parking,
            }, RegulationContextJson);
        }
        try
        {
            var bodyJson = raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("v3", out _)
                ? StripV3Property(raw)
                : raw.GetRawText();
            return GenerationContractBoundary.Parse<GenerationResultDto>(bodyJson);
        }
        catch (GenerationContractException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }


    private static string StripV3Property(JsonElement obj)
    {
        using var buffer = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var prop in obj.EnumerateObject())
            {
                if (!string.Equals(prop.Name, "v3", StringComparison.Ordinal))
                    prop.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static object ExtendedInput(GenerationInputDto input) =>
        new
        {
            schemaVersion = input.SchemaVersion,
            projectId = input.ProjectId,
            landRevisionId = input.LandRevisionId,
            requirementsRevisionId = input.RequirementsRevisionId,
            land = input.Land,
            floorCount = input.RoomProgram.EffectiveFloorCount,
            roomProgram = new
            {
                level = 0,
                catalogueVersion = input.RoomProgram.CatalogueVersion,
                rooms = input.RoomProgram.Rooms.Select(r => new
                {
                    slotId = r.SlotId,
                    roomType = r.RoomType,
                    dimensions = r.Dimensions,
                    floorLevel = r.AssignedFloorLevel,
                }),
            },
            adjacencyPreferences = input.AdjacencyPreferences,
            regulatoryEvidence = input.RegulatoryEvidence,
            seed = input.Seed,
        };

    public async Task<PlanCheckResult> ValidatePlanAsync(PlanCheckRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.GeometryJson)
            || string.IsNullOrWhiteSpace(request.GeometryHash))
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);

        var utf8 = new System.Text.UTF8Encoding(false, true);
        string computedHash;

        try
        {
            var bytes = utf8.GetBytes(request.GeometryJson);
            if (bytes.Length > 1048576)
                throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);

            computedHash = "sha256:" + Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(bytes));
        }
        catch (System.Text.EncoderFallbackException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }

        if (!string.Equals(computedHash, request.GeometryHash, StringComparison.Ordinal))
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);

        try
        {
            var options = BuildMind.Application.Features.PlanEditor.Contracts.PlanEditorJson.StrictOptions;

            var exactGeometry = JsonSerializer.Deserialize<
                BuildMind.Application.Features.PlanEditor.Contracts.PlanGeometryDto>(
                    request.GeometryJson, options);

            if (exactGeometry is null
                || request.Geometry is null
                || exactGeometry.ProjectId != request.ProjectId
                || exactGeometry.LandRevisionId != request.LandRevisionId
                || !JsonSerializer.SerializeToUtf8Bytes(exactGeometry, options)
                    .AsSpan().SequenceEqual(
                        JsonSerializer.SerializeToUtf8Bytes(request.Geometry, options)))
            {
                throw new DependencyFailureException(
                    PythonServiceClient.DependencyName,
                    DependencyFailureKind.MalformedResponse);
            }
        }
        catch (JsonException)
        {
            throw new DependencyFailureException(
                PythonServiceClient.DependencyName,
                DependencyFailureKind.MalformedResponse);
        }
        catch (ArgumentException)
        {
            throw new DependencyFailureException(
                PythonServiceClient.DependencyName,
                DependencyFailureKind.MalformedResponse);
        }

        var wire = await python.PostJsonVerifiedAsync<object, PlanWire>("internal/v2/plans/validate",
            new
            {
                schemaVersion = PlanSchema, projectId = request.ProjectId, landRevisionId = request.LandRevisionId,
                land = request.Land, setbackDistancesM = request.SetbackDistancesM,
                expectedRoomCounts = request.ExpectedRoomCounts,
                applicableConstraints = request.ApplicableConstraints,
                geometryJson = request.GeometryJson, geometryHash = computedHash,
            },
            (r, raw) => HasRequiredPlanResponseFields(raw)
                 && r.SchemaVersion == PlanSchema
                 && r.ValidatorVersion == PlanSchema
                 && string.Equals(r.GeometryHash, computedHash, StringComparison.Ordinal)
                 && r.Diagnostics is not null
                 && r.Diagnostics.All(d =>
                     d is not null
                     && !string.IsNullOrWhiteSpace(d.Code)
                     && !string.IsNullOrWhiteSpace(d.Message)
                     && d.Severity is (DiagnosticSeverities.Critical or DiagnosticSeverities.Warning)
                     && d.RelatedEntityIds is not null
                     && d.SourceReferenceIds is not null
                     && d.SourceReferenceIds.All(id => !string.IsNullOrWhiteSpace(id)))
                 && (r.GeometryValid
                     ? !r.Diagnostics.Any(d => d.Severity == DiagnosticSeverities.Critical)
                     : r.Diagnostics.Any(d => d.Severity == DiagnosticSeverities.Critical)),
            token).ConfigureAwait(false);
        return new PlanCheckResult(wire.GeometryValid, wire.RequirementsMatch, wire.ValidatorVersion, wire.Diagnostics);
    }

    public async Task<PlanComparisonResultDto> CompareAlternativesAsync(
        Guid projectId, Guid jobId, Guid landRevisionId, Guid requirementsRevisionId,
        IReadOnlyList<GenerationCandidate> candidates, CancellationToken token)
    {
        var payload = new
        {
            jobId = jobId.ToString("D"),
            projectId = projectId.ToString("D"),
            landRevisionId = landRevisionId.ToString("D"),
            requirementsRevisionId = requirementsRevisionId.ToString("D"),
            alternatives = candidates.Select(c => new
            {
                alternativeId = c.Id.ToString("D"),
                geometry = c.Geometry,
            }).ToArray(),
        };
        var raw = await python.PostJsonVerifiedAsync<object, PlanComparisonResultDto>("internal/v1/plans/compare",
            payload, (r, _) => r.JobId == jobId && r.ProjectId == projectId, token).ConfigureAwait(false);
        return raw;
    }

    private static bool HasRequiredPlanResponseFields(JsonElement raw) =>
        raw.ValueKind == JsonValueKind.Object
        && raw.TryGetProperty("schemaVersion", out var schema)
        && schema.ValueKind == JsonValueKind.String
        && raw.TryGetProperty("validatorVersion", out var validator)
        && validator.ValueKind == JsonValueKind.String
        && raw.TryGetProperty("geometryValid", out var valid)
        && valid.ValueKind is (JsonValueKind.True or JsonValueKind.False)
        && raw.TryGetProperty("requirementsMatch", out var requirements)
        && requirements.ValueKind is (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null)
        && raw.TryGetProperty("geometryHash", out var hash)
        && hash.ValueKind == JsonValueKind.String
        && raw.TryGetProperty("diagnostics", out var diagnostics)
        && diagnostics.ValueKind == JsonValueKind.Array;

    private sealed record LandWire(string SchemaVersion, bool Valid, string Code, double? AreaM2, int? EdgeCount);

    private sealed record PlanWire(string SchemaVersion, string ValidatorVersion, bool GeometryValid, bool? RequirementsMatch,
        string? GeometryHash, DiagnosticDto[] Diagnostics);
}

/// <summary>
/// Captain survey extraction route (<c>POST /internal/v1/survey/extract</c>). The response is validated strictly: the
/// extraction and file identities must echo the request, the outcome must be a known terminal value and the stored
/// evidence is bounded. Anything else is a malformed dependency response.
/// </summary>
internal sealed class SurveyExtractionClient(PythonServiceClient python) : ISurveyExtractionClient
{
    private const string Schema = "captain-survey-extract/1";

    public async Task<SurveyExtractionOutput> ExtractAsync(SurveyExtractionInput input, CancellationToken token)
    {
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/survey/extract", new
        {
            schemaVersion = Schema, extractionId = input.ExtractionId, fileId = input.FileId, mediaType = input.MediaType,
            byteLength = input.Content.Length, sha256 = input.Sha256, contentBase64 = Convert.ToBase64String(input.Content),
        }, (_, _) => true, token).ConfigureAwait(false);
        try
        {
            if (raw.GetProperty("schemaVersion").GetString() != Schema)
                throw new FormatException();
            var method = raw.GetProperty("method").GetString();
            var extraction = raw.GetProperty("extraction");
            var outcome = extraction.GetProperty("status").GetString();
            if (method is not ("PDF_TEXT" or "OCR") || outcome is not ("COMPLETED" or "NEEDS_REVIEW" or "FAILED")
                || extraction.GetProperty("extraction_id").GetGuid() != input.ExtractionId
                || extraction.GetProperty("file_id").GetGuid() != input.FileId
                || extraction.GetProperty("measurements").GetArrayLength() > 200
                || extraction.GetProperty("diagnostics").GetArrayLength() > 20)
                throw new FormatException();
            var json = extraction.GetRawText();
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 512 * 1024)
                throw new FormatException();
            return new SurveyExtractionOutput(outcome, method, json);
        }
        catch (Exception exception) when (exception is FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }
}

/// <summary>
/// Offline location comparison (<c>POST /internal/v1/survey/location-check</c>). Only the selected location and the
/// survey's place names are sent to the private service; no document and no external provider.
/// </summary>
internal sealed class LocationComparisonClient(PythonServiceClient python) : ILocationComparisonClient
{
    private const string Schema = "captain-survey-location/1";

    public async Task<LocationComparison> CompareAsync(SelectedProjectLocation? selected, IReadOnlyDictionary<string, string> survey,
        CancellationToken token)
    {
        var raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/survey/location-check", new
        {
            schemaVersion = Schema,
            selected = selected is null ? null : new { localityName = selected.LocalityName, latitude = selected.Latitude, longitude = selected.Longitude },
            survey,
        }, (_, _) => true, token).ConfigureAwait(false);
        try
        {
            var outcome = raw.GetProperty("outcome").GetString();
            if (raw.GetProperty("schemaVersion").GetString() != Schema || raw.GetProperty("exactParcel").GetString() != "NOT_VERIFIED"
                || outcome is not ("CONSISTENT" or "POSSIBLE_MATCH" or "POSSIBLE_MISMATCH" or "CLEAR_MISMATCH"
                    or "INSUFFICIENT_INFORMATION" or "VALIDATION_UNAVAILABLE" or "APPROXIMATE_CONSISTENT" or "GEOCODING_UNAVAILABLE"))
                throw new FormatException();
            var distance = raw.GetProperty("distanceMetres");
            return new LocationComparison(outcome, "NOT_VERIFIED", Strings(raw.GetProperty("reasons")),
                raw.GetProperty("evidence").EnumerateArray().Take(20).Select(e => new LocationEvidence(
                    e.GetProperty("source").GetString() ?? "", e.GetProperty("field").GetString() ?? "",
                    e.GetProperty("value").GetString() ?? "")).ToArray(),
                distance.ValueKind == JsonValueKind.Number ? distance.GetDouble() : null,
                // Derived here, so a faulty answer can never switch the acknowledgement off.
                outcome is "POSSIBLE_MISMATCH" or "CLEAR_MISMATCH", Strings(raw.GetProperty("uncertainty")));
        }
        catch (Exception exception) when (exception is FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }

    private static string[] Strings(JsonElement list) => list.EnumerateArray().Take(20).Select(e => e.GetString() ?? "").ToArray();
}

/// <summary>Draws one page of a stored survey PDF (<c>POST /internal/v1/survey/page-image</c>) for the viewer.</summary>
internal sealed class SurveyPageRenderer(PythonServiceClient python) : ISurveyPageRenderer
{
    private const string Schema = "captain-survey-page/1";

    public async Task<SurveyPageImage?> RenderAsync(byte[] pdf, string sha256, int pageNumber, CancellationToken token)
    {
        JsonElement raw;
        try
        {
            raw = await python.PostJsonVerifiedAsync<object, JsonElement>("internal/v1/survey/page-image", new
            {
                schemaVersion = Schema, mediaType = "application/pdf", pageNumber, byteLength = pdf.Length, sha256,
                contentBase64 = Convert.ToBase64String(pdf),
            }, (_, _) => true, token).ConfigureAwait(false);
        }
        catch (DependencyFailureException failure) when (failure is { Kind: DependencyFailureKind.UnexpectedResponse, StatusCode: 422 })
        {
            return null; // no such page, or a document that cannot be drawn
        }
        try
        {
            if (raw.GetProperty("schemaVersion").GetString() != Schema || raw.GetProperty("mediaType").GetString() != "image/png")
                throw new FormatException();
            var png = Convert.FromBase64String(raw.GetProperty("contentBase64").GetString() ?? "");
            if (png.Length is 0 or > 3_000_000 || png.Length < 8 || png[0] != 0x89 || png[1] != 0x50)
                throw new FormatException();
            var (number, count) = (raw.GetProperty("pageNumber").GetInt32(), raw.GetProperty("pageCount").GetInt32());
            if (number != pageNumber || count is < 1 or > 500) throw new FormatException();
            return new SurveyPageImage(number, count, raw.GetProperty("width").GetInt32(), raw.GetProperty("height").GetInt32(), png);
        }
        catch (Exception exception) when (exception is FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.MalformedResponse);
        }
    }
}
