using System.Text.Json;

namespace BuildMind.Application.Features.Planning;

/// <summary>
/// A customer's work-in-progress boundary on a survey document. The JSON holds document-relative points (page space),
/// calibration references, measurement decisions and orientation notes. It is never a land revision: it confirms nothing
/// and is never read by planning, generation or reports.
/// </summary>
public sealed record SurveyBoundaryDraft(Guid SurveyId, Guid ProjectId, Guid ExtractionId, int Version, string Status, string DraftJson,
    Guid UpdatedBy, DateTimeOffset UpdatedAtUtc);

/// <summary>The active draft (or null) plus the stored version a later write must build on.</summary>
public sealed record SurveyBoundaryDraftView(SurveyBoundaryDraft? Draft, int Version);

public interface ISurveyBoundaryDraftStore
{
    /// <summary>The stored row, including a discarded one (its version is needed for the next write).</summary>
    Task<SurveyBoundaryDraft?> GetAsync(Guid projectId, Guid surveyId, CancellationToken token);

    /// <summary>Protected write (project lock + owner + authorization version); version must be the stored one + 1.</summary>
    Task<ProtectedWriteStatus> SaveAsync(SurveyBoundaryDraft draft, long authorizationVersion, CancellationToken token);
}

public sealed class SurveyBoundaryDraftService(PlanningAccess access, ISurveyExtractionReader extractions, ISurveyBoundaryDraftStore drafts,
    TimeProvider time)
{
    public const int MaxChars = 64 * 1024;
    public const int MaxPoints = 500;
    public const int MaxNodes = 5000;
    public const string Active = "ACTIVE";
    public const string Discarded = "DISCARDED";

    public async Task<PlanningResult<SurveyBoundaryDraftView>> GetAsync(Guid projectId, Guid surveyId, CancellationToken token)
    {
        var (status, _, _) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        if (await extractions.GetAsync(projectId, surveyId, token).ConfigureAwait(false) is null) return new(PlanningStatus.NotFound);
        var row = await drafts.GetAsync(projectId, surveyId, token).ConfigureAwait(false);
        return PlanningResult<SurveyBoundaryDraftView>.Ok(new(row is { Status: Active } ? row : null, row?.Version ?? 0));
    }

    public async Task<PlanningResult<SurveyBoundaryDraftView>> SaveAsync(Guid projectId, Guid surveyId, Guid extractionId, int expectedVersion,
        string? draftJson, CancellationToken token)
    {
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        if (expectedVersion < 0) return Invalid("DRAFT_INVALID");
        if (Validate(draftJson) is { } error) return Invalid(error);
        var extraction = await extractions.GetAsync(projectId, surveyId, token).ConfigureAwait(false);
        if (extraction is null) return new(PlanningStatus.NotFound);
        if (extraction.ExtractionId != extractionId) return new(PlanningStatus.Conflict, Code: "STALE_EXTRACTION");
        return await WriteAsync(projectId, surveyId, extractionId, expectedVersion, Active, draftJson!, actor, version, token).ConfigureAwait(false);
    }

    /// <summary>An explicit discard keeps the row (and its version) but removes the content; nothing is deleted.</summary>
    public async Task<PlanningResult<SurveyBoundaryDraftView>> DiscardAsync(Guid projectId, Guid surveyId, int expectedVersion, CancellationToken token)
    {
        var (status, actor, version) = await access.AuthorizeAsync(projectId, token).ConfigureAwait(false);
        if (status != PlanningStatus.Success) return new(status);
        var row = await drafts.GetAsync(projectId, surveyId, token).ConfigureAwait(false);
        if (row is null) return new(PlanningStatus.NotFound);
        return await WriteAsync(projectId, surveyId, row.ExtractionId, expectedVersion, Discarded, "{}", actor, version, token).ConfigureAwait(false);
    }

    private async Task<PlanningResult<SurveyBoundaryDraftView>> WriteAsync(Guid projectId, Guid surveyId, Guid extractionId, int expectedVersion,
        string state, string json, Guid actor, long authorizationVersion, CancellationToken token)
    {
        var stored = await drafts.GetAsync(projectId, surveyId, token).ConfigureAwait(false);
        if ((stored?.Version ?? 0) != expectedVersion) return new(PlanningStatus.Conflict, Code: "STALE_DRAFT");
        var next = new SurveyBoundaryDraft(surveyId, projectId, extractionId, checked(expectedVersion + 1), state, json, actor, PlanningClock.Now(time));
        return await drafts.SaveAsync(next, authorizationVersion, token).ConfigureAwait(false) switch
        {
            ProtectedWriteStatus.Written => PlanningResult<SurveyBoundaryDraftView>.Ok(new(state == Active ? next : null, next.Version)),
            ProtectedWriteStatus.Conflict => new(PlanningStatus.Conflict, Code: "STALE_DRAFT"),
            _ => new(PlanningStatus.NotFound),
        };
    }

    private static PlanningResult<SurveyBoundaryDraftView> Invalid(string code) => new(PlanningStatus.ValidationFailed, Code: code);

    /// <summary>
    /// Shape and size only. A draft may be unfinished, open or self-crossing while the customer works; geometry rules are
    /// enforced by the authoritative land validation when the boundary is confirmed, never here.
    /// </summary>
    public static string? Validate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "DRAFT_INVALID";
        if (json.Length > MaxChars) return "DRAFT_TOO_LARGE";
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "DRAFT_INVALID";
            if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number || schema.GetInt32() != 1) return "DRAFT_INVALID";
            if (!root.TryGetProperty("page", out var page) || page.ValueKind != JsonValueKind.Number || !page.TryGetInt32(out var p) || p is < 1 or > 200)
                return "DRAFT_INVALID";
            if (!root.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array || points.GetArrayLength() > MaxPoints)
                return "DRAFT_INVALID";
            foreach (var point in points.EnumerateArray())
                if (!Coordinate(point, "x") || !Coordinate(point, "y")) return "DRAFT_INVALID";
            var nodes = 0;
            return Scan(root, ref nodes) ? null : "DRAFT_INVALID";
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return "DRAFT_INVALID";
        }
    }

    private static bool Coordinate(JsonElement point, string name) =>
        point.ValueKind == JsonValueKind.Object && point.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetDouble(out var d) && double.IsFinite(d) && Math.Abs(d) <= 100_000;

    private static bool Scan(JsonElement element, ref int nodes)
    {
        if (++nodes > MaxNodes) return false;
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString() ?? "";
                return text.Length <= 500 && !text.Any(char.IsControl);
            case JsonValueKind.Number:
                return element.TryGetDouble(out var d) && double.IsFinite(d);
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) if (!Scan(item, ref nodes)) return false;
                return true;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    if (property.Name.Length > 64 || !Scan(property.Value, ref nodes)) return false;
                return true;
            default:
                return true;
        }
    }
}
