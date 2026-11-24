using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Requirements.Integration;

/// <summary>
/// M5-owned isolation-only full/section preparation. No registration, durable persistence,
/// or automatic retry. An M4-approved persistence implementation is required for execution.
/// </summary>
public static class M5C01IsolatedSectionComposer
{
    public static SaveRequirementsRequest Spaces(RequirementRevisionDto current, SaveAdditionalSpacesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireExactBase(current, request.ExpectedRevisionId, request.CatalogueVersion);
        return new(request.ExpectedRevisionId, request.CatalogueVersion, current.FloorCount,
            current.GroundFloorRooms, request.AdditionalSpaces, current.Relationships, current.DesignMethod);
    }

    public static SaveRequirementsRequest Relationships(RequirementRevisionDto current, SaveRoomRelationshipsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireExactBase(current, request.ExpectedRevisionId, request.CatalogueVersion);
        return new(request.ExpectedRevisionId, request.CatalogueVersion, current.FloorCount,
            current.GroundFloorRooms, current.AdditionalSpaces, request.Relationships, current.DesignMethod);
    }

    public static SaveRequirementsRequest DesignMethod(RequirementRevisionDto current, SaveDesignMethodRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireExactBase(current, request.ExpectedRevisionId, request.CatalogueVersion);
        return new(request.ExpectedRevisionId, request.CatalogueVersion, current.FloorCount,
            current.GroundFloorRooms, current.AdditionalSpaces, current.Relationships, request.DesignMethod);
    }

    private static void RequireExactBase(RequirementRevisionDto current, Guid expected, string catalogue)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.ProjectId == Guid.Empty || current.RevisionId == Guid.Empty ||
            current.RevisionNumber < 1 || current.RevisionId != expected)
            throw new M5C01StaleSectionException();
        if (!string.Equals(current.CatalogueVersion, catalogue, StringComparison.Ordinal))
            throw new M5C01StaleSectionException();
    }
}

/// <summary>A stale base must fail closed; never silently rebase a section.</summary>
public sealed class M5C01StaleSectionException : Exception
{
    public M5C01StaleSectionException() : base("Section base revision or catalogue changed; no write permitted.") { }
}

/// <summary>
/// Reads must independently enforce trusted actor authorization. An M5 preflight alone is
/// NOT authorization for a durable read. Implementations must not expose protected data.
/// </summary>
public interface IM5C01AuthorizedSnapshotReadPort
{
    Task<RequirementRevisionDto?> ReadAuthorizedAsync(Guid projectId, CancellationToken token);
}

/// <summary>
/// Implements full catalogue/policy validation and prepares an immutable revision without
/// writing. The caller must supply the original expected revision, never an auto-rebased head.
/// </summary>
public interface IM5C01ValidatedRevisionPreparationPort
{
    Task<RequirementRevision> PrepareValidatedAsync(Guid projectId, SaveRequirementsRequest request,
        long nextRevisionNumber, CancellationToken token);
}

/// <summary>
/// Isolated full/section choreography only. M4 independently owns transaction-time authority,
/// CAS, durable idempotency and reconciliation. This class is NOT a production save service.
/// </summary>
public sealed class M5C01IsolatedFullSectionOrchestrator
{
    private readonly IM5C01AuthorizedSnapshotReadPort _read;
    private readonly IM5C01ValidatedRevisionPreparationPort _validate;
    private readonly M5C01IsolatedWorkflow _workflow;

    public M5C01IsolatedFullSectionOrchestrator(IM5C01AuthorizedSnapshotReadPort read,
        IM5C01ValidatedRevisionPreparationPort validate, M5C01IsolatedWorkflow workflow)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _validate = validate ?? throw new ArgumentNullException(nameof(validate));
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    }

    public Task<M5C01Outcome> SaveFullAsync(Guid projectId, Guid operationId,
        SaveRequirementsRequest request, CancellationToken token) =>
        ExecuteAsync(projectId, operationId, request, token);

    public Task<M5C01Outcome> SaveSpacesAsync(Guid projectId, Guid operationId,
        SaveAdditionalSpacesRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteSectionAsync(projectId, operationId, request.ExpectedRevisionId,
            current => M5C01IsolatedSectionComposer.Spaces(current, request), token);
    }

    public Task<M5C01Outcome> SaveRelationshipsAsync(Guid projectId, Guid operationId,
        SaveRoomRelationshipsRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteSectionAsync(projectId, operationId, request.ExpectedRevisionId,
            current => M5C01IsolatedSectionComposer.Relationships(current, request), token);
    }

    public Task<M5C01Outcome> SaveDesignMethodAsync(Guid projectId, Guid operationId,
        SaveDesignMethodRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteSectionAsync(projectId, operationId, request.ExpectedRevisionId,
            current => M5C01IsolatedSectionComposer.DesignMethod(current, request), token);
    }

    private async Task<M5C01Outcome> ExecuteSectionAsync(Guid projectId, Guid operationId,
        Guid expectedRevisionId, Func<RequirementRevisionDto, SaveRequirementsRequest> compose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || operationId == Guid.Empty) throw new ArgumentException("Project and operation IDs are required.");
        var current = await _read.ReadAuthorizedAsync(projectId, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (current is null || current.RevisionId != expectedRevisionId)
            return new M5C01Outcome(M5C01OutcomeKind.RequirementRevisionConflict);
        if (current.ProjectId != projectId || current.RevisionNumber < 1)
            throw new InvalidOperationException("Authorized read returned inconsistent project evidence.");
        try { return await ExecutePreparedAsync(projectId, operationId, compose(current), current, token).ConfigureAwait(false); }
        catch (M5C01StaleSectionException) { return new M5C01Outcome(M5C01OutcomeKind.RequirementRevisionConflict); }
    }

    private async Task<M5C01Outcome> ExecuteAsync(Guid projectId, Guid operationId,
        SaveRequirementsRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || operationId == Guid.Empty) throw new ArgumentException("Project and operation IDs are required.");
        if (request.ExpectedRevisionId == Guid.Empty)
            throw new ArgumentException("Empty expected revision is invalid.", nameof(request));
        var current = await _read.ReadAuthorizedAsync(projectId, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (current is not null && (current.ProjectId != projectId || current.RevisionId == Guid.Empty || current.RevisionNumber < 1))
            throw new InvalidOperationException("Authorized read returned inconsistent project evidence.");
        if (current?.RevisionId != request.ExpectedRevisionId)
            return new M5C01Outcome(M5C01OutcomeKind.RequirementRevisionConflict);
        return await ExecutePreparedAsync(projectId, operationId, request, current, token).ConfigureAwait(false);
    }

    private async Task<M5C01Outcome> ExecutePreparedAsync(Guid projectId, Guid operationId,
        SaveRequirementsRequest request, RequirementRevisionDto? current, CancellationToken token)
    {
        long next = checked((current?.RevisionNumber ?? 0L) + 1);
        var prepared = await _validate.PrepareValidatedAsync(projectId, request, next, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Validation preparation returned no revision.");
        token.ThrowIfCancellationRequested();
        if (prepared.ProjectId != projectId || prepared.Id == Guid.Empty ||
            prepared.RevisionNumber != next || prepared.Id == current?.RevisionId ||
            prepared.Content.FloorCount != request.FloorCount ||
            prepared.Content.DesignMethod != request.DesignMethod ||
            !string.Equals(prepared.CatalogueVersion, request.CatalogueVersion, StringComparison.Ordinal) ||
            !prepared.Content.GroundFloorRooms.Select(x => new RoomCountInput(x.RoomType, x.Count))
                .SequenceEqual(request.GroundFloorRooms ?? []) ||
            !prepared.Content.AdditionalSpaces.Select(x => new AdditionalSpaceInput(x.Option, x.OtherText))
                .SequenceEqual(request.AdditionalSpaces) ||
            !prepared.Content.Relationships.Select(x => new RoomRelationshipInput(x.SourceRoomType, x.TargetRoomType, x.Kind))
                .SequenceEqual(request.Relationships))
            throw new InvalidOperationException("Validated revision does not match submitted immutable content.");
        // This delegates to M5 authorization preflight and exactly-one M4-owned write port.
        // Durable transaction-time ownership/CAS validation MUST be implemented by M4.
        return await _workflow.ExecuteOnceAsync(projectId, operationId, request.ExpectedRevisionId,
            prepared, token).ConfigureAwait(false);
    }
}