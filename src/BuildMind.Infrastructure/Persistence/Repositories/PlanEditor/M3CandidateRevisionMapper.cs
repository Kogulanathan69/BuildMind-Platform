using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Reconstructs immutable apply material only from the locked persisted
/// candidate. Request values are deliberately not accepted by this mapper.
/// </summary>
internal static class M3CandidateRevisionMapper
{
    internal static PreparedRevisionSnapshot ToPreparedRevision(
        PlanEditCandidateRecord candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        try
        {
            var geometry = FrozenGeometrySnapshot.Create(
                candidate.GeometrySchemaVersion,
                candidate.GeometryJson,
                candidate.GeometryHash);

            if (geometry.ProjectId != candidate.ProjectId ||
                geometry.PlanId != candidate.PlanId ||
                geometry.LandRevisionId != candidate.LandRevisionId ||
                geometry.RequirementsRevisionId !=
                    candidate.RequirementsRevisionId)
            {
                throw new ArgumentException(
                    "Persisted geometry scope does not match its candidate.",
                    nameof(candidate));
            }

            var validation = FrozenValidationEvidence.Create(
                candidate.ValidationId,
                candidate.ValidatorVersion,
                candidate.ValidationGeometryHash,
                candidate.LandRevisionId,
                candidate.RequirementsRevisionId,
                candidate.GeometryValid,
                candidate.RequirementsMatch,
                candidate.RegulatoryEvidenceStatus,
                candidate.HasBlockingIssues,
                candidate.ValidatedAtUtc,
                ReadIssueCodes(candidate.ValidationIssueCodesJson));

            return PreparedRevisionSnapshot.Create(
                candidate.BaseRevisionId,
                candidate.LandRevisionId,
                candidate.RequirementsRevisionId,
                geometry,
                validation);
        }
        catch (Exception exception) when (
            exception is ArgumentException or JsonException)
        {
            throw new InvalidDataException(
                "Persisted candidate cannot be mapped to an exact revision.",
                exception);
        }
    }

    private static string[] ReadIssueCodes(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException(
                "Persisted validation issue codes are missing.");

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException(
                    "Persisted validation issue codes are not an array.");

            return document.RootElement.EnumerateArray()
                .Select(element => element.ValueKind == JsonValueKind.String
                    ? element.GetString()
                    : throw new InvalidDataException(
                        "Persisted validation issue code is not a string."))
                .Select(code => code ?? throw new InvalidDataException(
                    "Persisted validation issue code is null."))
                .ToArray();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "Persisted validation issue codes are invalid JSON.",
                exception);
        }
    }
}
