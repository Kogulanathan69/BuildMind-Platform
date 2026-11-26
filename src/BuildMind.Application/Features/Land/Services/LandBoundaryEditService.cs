using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Contracts;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Land.Services;

public sealed class LandBoundaryEditService(
    ICurrentUser currentUser,
    IProjectRepository projects,
    ILandRevisionRepository revisions,
    ILandGeometryValidator validator)
{
    public async Task<LandBoundaryEditResult> EditAsync(
        Guid projectId,
        LandBoundaryEditRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Geometry);

        if (!currentUser.IsAuthenticated)
            throw new UnauthenticatedAccessException();

        Guid actorId = currentUser.GetRequiredUserId();

        if (actorId == Guid.Empty || currentUser.UserId != actorId)
            throw new UnauthenticatedAccessException();

        if (projectId == Guid.Empty)
            throw new ArgumentException("INVALID_PROJECT_ID", nameof(projectId));

        if (request.ExpectedBaseRevisionId == Guid.Empty)
            throw new ArgumentException("INVALID_BASE_REVISION_ID");

        var project = await projects.GetByIdAndOwnerAsync(
            projectId, actorId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (project is null)
            throw new KeyNotFoundException("PROJECT_NOT_FOUND");

        var latest = await revisions.GetLatestAsync(
            projectId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        var validation = await validator.ValidateAsync(
            request.Geometry, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (!validation.IsValid)
        {
            return new LandBoundaryEditResult(
                LandBoundaryEditStatus.InvalidGeometry,
                DiagnosticCode: validation.DiagnosticCode ?? "LAND_GEOMETRY_INVALID");
        }

        if (string.IsNullOrWhiteSpace(validation.GeoJsonJson)
            || validation.Measurements is null
            || validation.GeometryCrs != "EPSG:4326")
        {
            return new LandBoundaryEditResult(
                LandBoundaryEditStatus.InvalidGeometry,
                DiagnosticCode: "VALIDATION_RESPONSE_INCOMPLETE");
        }

        var proposed = LandRevision.Create(
            Guid.NewGuid(),
            projectId,
            checked((latest?.RevisionNumber ?? 0) + 1),
            latest?.GeometrySchemaVersion ?? "land-v1",
            validation.GeoJsonJson,
            validation.Measurements.AreaM2,
            validation.Measurements.PerimeterM,
            DateTimeOffset.UtcNow,
            latest?.ReportedArea,
            latest?.Location);

        var save = await revisions.TrySaveAtomicallyAsync(
            actorId,
            project.AuthorizationVersion,
            request.ExpectedBaseRevisionId,
            proposed,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        return save.Status switch
        {
            LandRevisionSaveStatus.Saved when save.Revision is not null =>
                new LandBoundaryEditResult(
                    LandBoundaryEditStatus.Saved,
                    save.Revision),

            LandRevisionSaveStatus.RevisionConflict =>
                new LandBoundaryEditResult(
                    LandBoundaryEditStatus.RevisionConflict,
                    DiagnosticCode: "LAND_REVISION_CONFLICT"),

            LandRevisionSaveStatus.ProjectNotFound =>
                throw new KeyNotFoundException("PROJECT_NOT_FOUND"),

            _ => throw new InvalidOperationException(
                "Unexpected land revision save result.")
        };
    }
}
