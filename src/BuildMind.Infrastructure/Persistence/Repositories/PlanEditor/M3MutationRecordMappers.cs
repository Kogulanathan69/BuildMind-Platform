using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Maps an already validated prepared revision to an immutable persistence
/// record. Revision identity, sequence and creation time must be supplied by
/// the protected persistence operation, never by a public request.
/// </summary>
internal static class M3PlanRevisionRecordMapper
{
    internal static PlanRevisionRecord ToRecord(
        CandidateApplyMutationRequest request,
        Guid revisionId,
        long versionNumber,
        DateTimeOffset createdAtUtc,
        Guid? editCommandId = null,
        string? changeSummary = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ToRecord(
            request.Scope,
            request.PreparedRevision,
            revisionId,
            versionNumber,
            createdAtUtc,
            editCommandId,
            changeSummary);
    }

    internal static PlanRevisionRecord ToRecord(
        PlanRevisionAppendMutationRequest request,
        Guid revisionId,
        long versionNumber,
        DateTimeOffset createdAtUtc,
        Guid? editCommandId = null,
        string? changeSummary = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ToRecord(
            request.Scope,
            request.PreparedRevision,
            revisionId,
            versionNumber,
            createdAtUtc,
            editCommandId,
            changeSummary);
    }

    private static PlanRevisionRecord ToRecord(
        AtomicMutationScope scope,
        PreparedRevisionSnapshot prepared,
        Guid revisionId,
        long versionNumber,
        DateTimeOffset createdAtUtc,
        Guid? editCommandId,
        string? changeSummary)
    {

        RequireIdentity(revisionId, nameof(revisionId));
        if (revisionId == prepared.ExpectedBaseRevisionId)
            throw new ArgumentException(
                "Revision identity must differ from its parent.",
                nameof(revisionId));
        if (versionNumber < 2)
            throw new ArgumentOutOfRangeException(
                nameof(versionNumber),
                "An appended revision must follow an existing base revision.");
        RequireUtcMicroseconds(createdAtUtc, nameof(createdAtUtc));

        if (editCommandId == Guid.Empty)
            throw new ArgumentException(
                "Edit command identity cannot be empty.",
                nameof(editCommandId));
        if (changeSummary is not null &&
            (string.IsNullOrWhiteSpace(changeSummary) ||
             changeSummary.Length > PlanRevisionRecord.ChangeSummaryMaxLength))
        {
            throw new ArgumentException(
                "Change summary is empty or exceeds the persistence limit.",
                nameof(changeSummary));
        }

        var geometry = prepared.Geometry;
        var validation = prepared.Validation;
        if (geometry.ProjectId != scope.ProjectId ||
            geometry.PlanId != scope.PlanId ||
            geometry.LandRevisionId != prepared.LandRevisionId ||
            geometry.RequirementsRevisionId !=
                prepared.RequirementsRevisionId ||
            validation.LandRevisionId != prepared.LandRevisionId ||
            validation.RequirementsRevisionId !=
                prepared.RequirementsRevisionId ||
            !string.Equals(geometry.GeometryHash,
                validation.GeometryHash, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Prepared revision is not bound to the protected scope.",
                nameof(prepared));
        }

        return new PlanRevisionRecord
        {
            ProjectId = scope.ProjectId,
            PlanId = scope.PlanId,
            RevisionId = revisionId,
            ParentRevisionId = prepared.ExpectedBaseRevisionId,
            VersionNumber = versionNumber,
            GeometrySchemaVersion = geometry.SchemaVersion,
            GeometryJson = geometry.ExactJson,
            GeometryHash = geometry.GeometryHash,
            LandRevisionId = prepared.LandRevisionId,
            RequirementsRevisionId = prepared.RequirementsRevisionId,
            EditCommandId = editCommandId,
            CreatedBy = scope.TrustedActorId,
            CreatedAtUtc = createdAtUtc,
            ChangeSummary = changeSummary,
            ValidationId = validation.ValidationId,
            ValidatorVersion = validation.ValidatorVersion,
            ValidationGeometryHash = validation.GeometryHash,
            GeometryValid = validation.GeometryValid,
            RequirementsMatch = validation.RequirementsMatch,
            RegulatoryEvidenceStatus =
                validation.RegulatoryEvidenceStatus,
            HasBlockingIssues = validation.HasBlockingIssues,
            ValidationIssueCodesJson =
                JsonSerializer.Serialize(validation.IssueCodes),
            ValidatedAtUtc = validation.ValidatedAtUtc
        };
    }

    private static void RequireIdentity(Guid value, string parameter)
    {
        if (value == Guid.Empty)
            throw new ArgumentException(
                "A non-empty identity is required.", parameter);
    }

    internal static void RequireUtcMicroseconds(
        DateTimeOffset value,
        string parameter)
    {
        if (value == default ||
            value.Offset != TimeSpan.Zero ||
            value.Ticks % 10 != 0)
        {
            throw new ArgumentException(
                "A whole-microsecond UTC timestamp is required.",
                parameter);
        }
    }
}

/// <summary>
/// Maps an exact confirmation request to its durable record using only a
/// provider-created identity and authoritative database time.
/// </summary>
internal static class M3FinalConfirmationRecordMapper
{
    internal static FinalPlanConfirmationRecord ToRecord(
        FinalPlanConfirmationMutationRequest request,
        Guid confirmationId,
        DateTimeOffset confirmedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (confirmationId == Guid.Empty)
            throw new ArgumentException(
                "Confirmation identity is required.",
                nameof(confirmationId));
        M3PlanRevisionRecordMapper.RequireUtcMicroseconds(
            confirmedAtUtc, nameof(confirmedAtUtc));

        var scope = request.Scope;
        var confirmation = request.Confirmation;

        return new FinalPlanConfirmationRecord
        {
            ProjectId = scope.ProjectId,
            PlanId = scope.PlanId,
            ConfirmationId = confirmationId,
            ExactRevisionId = confirmation.ExactRevisionId,
            LandRevisionId = confirmation.LandRevisionId,
            RequirementsRevisionId =
                confirmation.RequirementsRevisionId,
            GeometryHash = confirmation.GeometryHash,
            ValidationEvidenceId =
                confirmation.ValidationEvidenceId,
            ConfirmedBy = scope.TrustedActorId,
            WarningAcknowledged = confirmation.WarningAcknowledged,
            ConfirmedAtUtc = confirmedAtUtc
        };
    }
}
