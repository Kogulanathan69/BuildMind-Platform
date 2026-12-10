using System.Globalization;
using System.Text.Json;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Domain.ValueObjects.Land;

namespace BuildMind.Application.Features.Planning;

/// <summary>
/// The location the customer pinned for a project before (or independently of) any boundary. Always user selected,
/// never verified, and never derived from a survey document.
/// </summary>
public sealed record ProjectLocationPin(Guid ProjectId, double Latitude, double Longitude, string LocalityName, int Version,
    Guid UpdatedBy, DateTimeOffset UpdatedAtUtc);

public sealed record ProjectLocationView(ProjectLocationPin? Pin);

public interface IProjectLocationPinStore
{
    Task<ProjectLocationPin?> GetAsync(Guid projectId, CancellationToken token);

    /// <summary>Protected write (project lock + owner + authorization version); version must be the stored one + 1.</summary>
    Task<ProtectedWriteStatus> SaveAsync(ProjectLocationPin pin, long authorizationVersion, CancellationToken token);
}

public sealed class ProjectLocationService(PlanningAccess access, IProjectLocationPinStore pins, TimeProvider time)
{
    public async Task<PlanningResult<ProjectLocationView>> GetAsync(Guid projectId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        return PlanningResult<ProjectLocationView>.Ok(new(await pins.GetAsync(projectId, token).ConfigureAwait(false)));
    }

    public async Task<PlanningResult<ProjectLocationView>> SaveAsync(Guid projectId, int expectedVersion, double latitude, double longitude,
        string? localityName, CancellationToken token)
    {
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var name = localityName?.Trim() ?? "";
        if (expectedVersion < 0 || name.Length is 0 or > 200 || name.Any(char.IsControl)
            || !double.IsFinite(latitude) || latitude is < -90 or > 90 || !double.IsFinite(longitude) || longitude is < -180 or > 180)
            return new(PlanningStatus.ValidationFailed, Code: "LAND_LOCATION_INVALID");
        try
        {
            _ = LandLocation.Create(name, LandLocationSource.UserSelected, null, latitude, longitude,
                LandLocationVerificationStatus.NotVerified, verificationProvider: null, verifiedAtUtc: null);
        }
        catch (ArgumentException)
        {
            return new(PlanningStatus.ValidationFailed, Code: "LAND_LOCATION_INVALID");
        }
        var pin = new ProjectLocationPin(projectId, latitude, longitude, name, checked(expectedVersion + 1), actor, PlanningClock.Now(time));
        return await pins.SaveAsync(pin, version, token).ConfigureAwait(false) switch
        {
            ProtectedWriteStatus.Written => PlanningResult<ProjectLocationView>.Ok(new(pin)),
            ProtectedWriteStatus.Conflict => new(PlanningStatus.Conflict, Code: "STALE_LOCATION"),
            _ => new(PlanningStatus.NotFound),
        };
    }
}

/// <summary>The location being compared: from the current land revision, or else the saved pin.</summary>
public sealed record SelectedProjectLocation(string LocalityName, double? Latitude, double? Longitude, string Origin);

public sealed record LocationEvidence(string Source, string Field, string Value);

/// <summary>How the selected location compares with the survey's stated location. The exact parcel is never verified.</summary>
public sealed record LocationComparison(string Outcome, string ExactParcel, IReadOnlyList<string> Reasons,
    IReadOnlyList<LocationEvidence> Evidence, double? DistanceMetres, bool RequiresAcknowledgement, IReadOnlyList<string> Uncertainty);

public sealed record SurveyLocationView(LocationComparison Comparison, SelectedProjectLocation? Selected,
    LocationAcknowledgement? Acknowledgement);

/// <summary>Private, offline comparison. Failures throw DependencyFailureException.</summary>
public interface ILocationComparisonClient
{
    Task<LocationComparison> CompareAsync(SelectedProjectLocation? selected, IReadOnlyDictionary<string, string> survey,
        CancellationToken token);
}

/// <summary>
/// Compares where the customer says the land is with where the survey says it is. Read only: it never moves the pin,
/// replaces a boundary or verifies a parcel.
/// </summary>
public sealed class SurveyLocationService(PlanningAccess access, ISurveyExtractionReader extractions, ISurveyFieldReviewStore reviews,
    IProjectLocationPinStore pins, ILandRevisionStore lands, ILocationComparisonClient comparisons)
{
    private static readonly IReadOnlySet<string> Compared = new HashSet<string>
    {
        "district", "province", "coordinates", "village", "town", "street", "gn_division", "ds_division", "postal_address",
    };

    public async Task<PlanningResult<SurveyLocationView>> GetAsync(Guid projectId, Guid surveyId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var extraction = await extractions.GetAsync(projectId, surveyId, token).ConfigureAwait(false);
        if (extraction is null) return new(PlanningStatus.NotFound);
        var history = await reviews.ListAsync(projectId, surveyId, token).ConfigureAwait(false);
        var latest = history.Count == 0 ? null : history.MaxBy(r => r.Version);
        if (latest is not null && latest.ExtractionId != extraction.ExtractionId) latest = null;
        var view = await EvaluateAsync(projectId, extraction, latest?.Fields ?? [], token).ConfigureAwait(false);
        return PlanningResult<SurveyLocationView>.Ok(view with { Acknowledgement = latest?.LocationAcknowledgement });
    }

    internal async Task<SurveyLocationView> EvaluateAsync(Guid projectId, SurveyExtractionView extraction,
        IReadOnlyList<ReviewedField> reviewed, CancellationToken token)
    {
        var selected = await SelectedAsync(projectId, token).ConfigureAwait(false);
        try
        {
            return new(await comparisons.CompareAsync(selected, Places(extraction.ExtractionJson, reviewed), token)
                .ConfigureAwait(false), selected, null);
        }
        catch (DependencyFailureException)
        {
            return new(new LocationComparison("VALIDATION_UNAVAILABLE", "NOT_VERIFIED",
                ["The location comparison service is not reachable right now."], [], null, false,
                ["Nothing was compared."]), selected, null);
        }
    }

    private async Task<SelectedProjectLocation?> SelectedAsync(Guid projectId, CancellationToken token)
    {
        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        if (land?.Location is { LocalityName: { } name } location)
            return new(name, location.Latitude, location.Longitude, "LAND");
        var pin = await pins.GetAsync(projectId, token).ConfigureAwait(false);
        return pin is null ? null : new(pin.LocalityName, pin.Latitude, pin.Longitude, "PIN");
    }

    /// <summary>The survey's place values, with the customer's corrections applied and rejected readings left out.</summary>
    private static Dictionary<string, string> Places(string extractionJson, IReadOnlyList<ReviewedField> reviewed)
    {
        var places = new Dictionary<string, string>();
        using var document = JsonDocument.Parse(extractionJson);
        if (document.RootElement.TryGetProperty("fields", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            var index = -1;
            foreach (var item in list.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("key", out var k) || k.GetString() is not { } key
                    || !Compared.Contains(key) || places.ContainsKey(key)) continue;
                var decision = reviewed.FirstOrDefault(r => r.FieldIndex == index && r.Key == key);
                var value = decision is not null ? decision.Value
                    : item.TryGetProperty("value", out var v) ? v.GetString() : null;
                if (!string.IsNullOrWhiteSpace(value)) places[key] = value.Length > 300 ? value[..300] : value;
            }
        }
        foreach (var supplied in reviewed.Where(r => r.Action == "SUPPLY" && Compared.Contains(r.Key) && r.Value is not null))
            places[supplied.Key] = supplied.Value!;
        return places;
    }
}

/// <summary>One page of a stored survey as a PNG. Failures throw DependencyFailureException.</summary>
public sealed record SurveyPageImage(int PageNumber, int PageCount, int Width, int Height, byte[] Png);

public interface ISurveyPageRenderer
{
    /// <returns>Null when the document has no such page or cannot be drawn.</returns>
    Task<SurveyPageImage?> RenderAsync(byte[] pdf, string sha256, int pageNumber, CancellationToken token);
}

/// <summary>One customer decision about one survey field. <c>FieldIndex</c> is the position in the stored evidence.</summary>
public sealed record SurveyFieldDecision(string Key, int? FieldIndex, string Action, string? Value, bool AcknowledgeConflict = false);

/// <summary>The extracted value is always kept beside what the customer decided.</summary>
public sealed record ReviewedField(string Key, int? FieldIndex, string Action, string? ExtractedValue, string? Value, string? Unit,
    double? Number, string Basis, string? Classification);

/// <summary>The customer's explanation for continuing although the survey and the selected location disagree.</summary>
public sealed record LocationAcknowledgement(string Outcome, string Explanation);

public sealed record SurveyFieldReview(Guid ReviewId, Guid ExtractionId, Guid SurveyId, int Version, Guid ReviewedBy,
    DateTimeOffset CreatedAtUtc, IReadOnlyList<ReviewedField> Fields, LocationAcknowledgement? LocationAcknowledgement, string? Note);

public sealed record SurveyFieldReviewHistory(IReadOnlyList<SurveyFieldReview> Reviews);

public interface ISurveyFieldReviewStore
{
    /// <summary>Newest version first.</summary>
    Task<IReadOnlyList<SurveyFieldReview>> ListAsync(Guid projectId, Guid surveyId, CancellationToken token);

    /// <summary>Protected append (project lock + owner + authorization version); version must be latest + 1.</summary>
    Task<ProtectedWriteStatus> AppendAsync(SurveyFieldReview review, Guid projectId, long authorizationVersion, CancellationToken token);
}

/// <summary>
/// Customer confirmation, correction, rejection and supply of individual survey values. Every revision is immutable and
/// cumulative. Reviewed values stay customer-asserted evidence: nothing here confirms land or creates geometry.
/// </summary>
public sealed class SurveyFieldReviewService(PlanningAccess access, ISurveyExtractionReader extractions, ISurveyFieldReviewStore reviews,
    TimeProvider time, SurveyLocationService? location = null)
{
    public const int MaxDecisions = 100;
    public const int MaxReviewedFields = 250;
    public const int MaxValueLength = 300;

    private static readonly IReadOnlyDictionary<string, string> AreaUnits = new Dictionary<string, string>
    {
        ["area_m2"] = "m2", ["area_ft2"] = "ft2", ["area_perches"] = "perch", ["area_roods"] = "rood", ["area_acres"] = "acre",
        ["area_hectares"] = "hectare", ["area_lachchams"] = "lachcham", ["area_kulies"] = "kuli",
    };

    private static readonly IReadOnlySet<string> Supplyable = new HashSet<string>(AreaUnits.Keys)
    {
        "lot_number", "survey_plan_number", "survey_date", "country", "province", "district", "ds_division", "gn_division", "village",
        "town", "street", "assessment_number", "ward", "postal_address", "local_authority", "road", "access_lane",
    };

    public async Task<PlanningResult<SurveyFieldReviewHistory>> ListAsync(Guid projectId, Guid surveyId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        return PlanningResult<SurveyFieldReviewHistory>.Ok(new(await reviews.ListAsync(projectId, surveyId, token).ConfigureAwait(false)));
    }

    public async Task<PlanningResult<SurveyFieldReview>> ReviewAsync(Guid projectId, Guid surveyId, Guid extractionId, int expectedVersion,
        IReadOnlyList<SurveyFieldDecision>? decisions, LocationAcknowledgement? acknowledgement, string? note, CancellationToken token)
    {
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        decisions ??= [];
        if (expectedVersion < 0 || decisions.Count > MaxDecisions || note is { Length: > 1000 }
            || (decisions.Count == 0 && acknowledgement is null) || decisions.Any(d => d is null || string.IsNullOrEmpty(d.Key)))
            return Invalid("REVIEW_INVALID");
        if (acknowledgement is not null
            && (acknowledgement.Outcome is not ("POSSIBLE_MISMATCH" or "CLEAR_MISMATCH")
                || acknowledgement.Explanation?.Trim() is not { Length: >= 10 and <= 500 }))
            return Invalid("LOCATION_EXPLANATION_INVALID");
        if (decisions.Select(d => (d.Key, d.FieldIndex)).Distinct().Count() != decisions.Count)
            return Invalid("DUPLICATE_DECISION");

        var extraction = await extractions.GetAsync(projectId, surveyId, token).ConfigureAwait(false);
        if (extraction is null) return new(PlanningStatus.NotFound);
        if (extraction.ExtractionId != extractionId) return new(PlanningStatus.Conflict, Code: "STALE_EXTRACTION");
        var history = await reviews.ListAsync(projectId, surveyId, token).ConfigureAwait(false);
        var latest = history.Count == 0 ? null : history.MaxBy(r => r.Version);
        if ((latest?.Version ?? 0) != expectedVersion) return new(PlanningStatus.Conflict, Code: "STALE_REVIEW_VERSION");

        var merged = new List<ReviewedField>(latest?.ExtractionId == extractionId ? latest.Fields : []);
        using var document = JsonDocument.Parse(extraction.ExtractionJson);
        var evidence = document.RootElement.TryGetProperty("fields", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().ToArray() : [];
        foreach (var decision in decisions)
        {
            var (entry, error) = Decide(decision, evidence);
            if (entry is null) return Invalid(error!);
            merged.RemoveAll(f => f.Key == entry.Key && f.FieldIndex == entry.FieldIndex);
            merged.Add(entry);
        }
        if (merged.Count > MaxReviewedFields) return Invalid("REVIEW_INVALID");

        var explained = acknowledgement is null ? latest?.LocationAcknowledgement
            : acknowledgement with { Explanation = acknowledgement.Explanation.Trim() };
        if (location is not null && decisions.Any(d => d.Action != "REJECT"))
        {
            // Accepting survey values although the survey points somewhere else needs the customer's recorded reason.
            var comparison = (await location.EvaluateAsync(projectId, extraction, merged, token).ConfigureAwait(false)).Comparison;
            if (comparison.RequiresAcknowledgement && explained?.Outcome != comparison.Outcome)
                return Invalid("LOCATION_MISMATCH_UNACKNOWLEDGED");
        }

        var review = new SurveyFieldReview(Guid.NewGuid(), extractionId, surveyId, checked(expectedVersion + 1), actor, PlanningClock.Now(time),
            merged, explained, note?.Trim());
        return await reviews.AppendAsync(review, projectId, version, token).ConfigureAwait(false) switch
        {
            ProtectedWriteStatus.Written => PlanningResult<SurveyFieldReview>.Ok(review),
            ProtectedWriteStatus.Conflict => new(PlanningStatus.Conflict, Code: "STALE_REVIEW_VERSION"),
            _ => new(PlanningStatus.NotFound),
        };
    }

    /// <summary>True when the newest review confirms, corrects or supplies exactly this reported area in this unit.</summary>
    public static bool ConfirmsArea(IReadOnlyList<SurveyFieldReview> history, double value, string unit)
    {
        var key = unit switch { "M2" => "area_m2", "FT2" => "area_ft2", _ => null };
        if (key is null || history.Count == 0) return false;
        return history.MaxBy(r => r.Version)!.Fields.Any(f => f.Key == key && f.Action != "REJECT"
            && f.Number is { } number && Math.Abs(number - value) <= 0.005);
    }

    private static PlanningResult<SurveyFieldReview> Invalid(string code) => new(PlanningStatus.ValidationFailed, Code: code);

    private static (ReviewedField? Entry, string? Error) Decide(SurveyFieldDecision decision, JsonElement[] evidence)
    {
        if (decision.Action is not ("CONFIRM" or "CORRECT" or "REJECT" or "SUPPLY")) return (null, "ACTION_INVALID");
        var supplied = decision.Action == "SUPPLY";
        string? extracted = null, classification = null, unit = AreaUnits.GetValueOrDefault(decision.Key);
        double? number = null;
        if (supplied)
        {
            if (decision.FieldIndex is not null) return (null, "ACTION_INVALID");
            if (!Supplyable.Contains(decision.Key)) return (null, "FIELD_NOT_SUPPLYABLE");
        }
        else
        {
            if (decision.FieldIndex is not { } index || index < 0 || index >= evidence.Length || Text(evidence[index], "key") != decision.Key)
                return (null, "FIELD_NOT_FOUND");
            extracted = Text(evidence[index], "value");
            classification = Text(evidence[index], "classification");
            unit = Text(evidence[index], "unit") ?? unit;
            number = evidence[index].TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetDouble() : null;
        }

        switch (decision.Action)
        {
            case "CONFIRM":
                if (decision.Value is not null) return (null, "CONFIRM_TAKES_NO_VALUE");
                if (classification == "CONFLICTING" && !decision.AcknowledgeConflict) return (null, "CONFLICT_NOT_ACKNOWLEDGED");
                if (extracted is null) return (null, "FIELD_NOT_FOUND");
                return (new(decision.Key, decision.FieldIndex, "CONFIRM", extracted, extracted, unit, number, "EXTRACTED_VALUE_CONFIRMED", classification), null);
            case "REJECT":
                if (decision.Value is not null) return (null, "REJECT_TAKES_NO_VALUE");
                return (new(decision.Key, decision.FieldIndex, "REJECT", extracted, null, unit, null, "CUSTOMER_REJECTED", classification), null);
            default:
                var value = decision.Value?.Trim();
                if (string.IsNullOrEmpty(value)) return (null, "VALUE_REQUIRED");
                if (value.Length > MaxValueLength || value.Any(char.IsControl)) return (null, "VALUE_INVALID");
                number = null;
                if (AreaUnits.ContainsKey(decision.Key))
                {
                    if (!double.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed)
                        || !double.IsFinite(parsed) || parsed < 0 || parsed > 1e9
                        || (parsed == 0 && decision.Key is not ("area_lachchams" or "area_kulies" or "area_roods" or "area_acres")))
                        return (null, "VALUE_INVALID");
                    number = parsed;
                }
                return (new(decision.Key, decision.FieldIndex, decision.Action, extracted, value, unit, number,
                    supplied ? "CUSTOMER_SUPPLIED" : "CUSTOMER_CORRECTED", classification), null);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
