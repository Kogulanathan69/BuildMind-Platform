using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Land.Contracts;

public sealed record LandBoundaryEditRequest(
    Guid? ExpectedBaseRevisionId,
    LandGeometryValidationRequest Geometry);

public enum LandBoundaryEditStatus
{
    Saved,
    InvalidGeometry,
    RevisionConflict
}

public sealed record LandBoundaryEditResult(
    LandBoundaryEditStatus Status,
    LandRevision? Revision = null,
    string? DiagnosticCode = null);
