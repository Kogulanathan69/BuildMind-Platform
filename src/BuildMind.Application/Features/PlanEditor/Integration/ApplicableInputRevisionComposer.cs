using System;
using BuildMind.Application.Features.PlanEditor.Confirmation;

namespace BuildMind.Application.Features.PlanEditor.Integration;

/// <summary>
/// Composes independently obtained authoritative revision identities.
/// Does not establish authorization, confirmation, freshness,
/// or transaction-level consistency.
/// </summary>
internal static class ApplicableInputRevisionComposer
{
    public static ApplicableInputRevisions Compose(
        Guid projectId,
        Guid landProjectId,
        Guid landRevisionId,
        Guid requirementsProjectId,
        Guid requirementsRevisionId)
    {
        if (projectId == Guid.Empty)
            throw new ArgumentException(
                "Project identity is required.", nameof(projectId));

        if (landProjectId != projectId)
            throw new InvalidOperationException(
                "Land project binding mismatch.");

        if (requirementsProjectId != projectId)
            throw new InvalidOperationException(
                "Requirements project binding mismatch.");

        if (landRevisionId == Guid.Empty)
            throw new ArgumentException(
                "Land revision identity is required.",
                nameof(landRevisionId));

        if (requirementsRevisionId == Guid.Empty)
            throw new ArgumentException(
                "Requirements revision identity is required.",
                nameof(requirementsRevisionId));

        return new ApplicableInputRevisions(
            landRevisionId,
            requirementsRevisionId);
    }
}