using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;

namespace BuildMind.Application.Features.Generation.Abstractions;

/// <summary>
/// M2/M5/M7 integration seam. The implementation MUST independently obtain canonical,
/// versioned metric geometry (including frame/edge lineage), translate the exact M5
/// requirements under the approved catalogue, and independently verify M7 evidence
/// provenance/review and applicability. Never use client-supplied geometry or evidence.
/// The provisional M2 boundary JSON and M5 readiness result alone do not establish
/// these properties. This port has no production implementation or DI registration.
/// </summary>
public interface IGenerationCanonicalInputMaterializer
{
    Task<GenerationInputDto?> MaterializeVerifiedAsync(
        GenerationAuthorizationSnapshot authority,
        RequirementReadinessSnapshot readiness,
        ConfirmedLandRevision confirmedLand,
        int seed,
        CancellationToken cancellationToken);
}

/// <summary>
/// Must reauthorize the exact actor and authorization version, and verify current
/// confirmed land, requirements head, metric coordinate frame and reviewed evidence
/// against canonical storage. A false result fails closed. For the final write,
/// M4 must repeat these checks inside its durable conditional transaction:
/// a standalone read here does NOT make a later job commit atomic.
/// Not registered until M1/M2/M4/M5/M7 ownership is agreed and implemented.
/// </summary>
public interface IGenerationCanonicalRevisionVerifier
{
    Task<bool> AreCurrentAsync(
        GenerationAuthorizationSnapshot authority,
        Guid landRevisionId,
        Guid requirementsRevisionId,
        CancellationToken cancellationToken);
}
