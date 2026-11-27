using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;

namespace BuildMind.Application.Features.Generation.Services;

/// <summary>
/// Defensive application-layer checks for M4 repository responses. These checks are NOT a
/// substitute for M4's project-owner row lock, unique idempotency constraint, atomic
/// compare-and-swap, or durable MySQL transaction.
/// </summary>
public static class GenerationJobRepositoryResponseGuard
{
    /// <summary>Only the exact created QUEUED snapshot may be accepted after insert.</summary>
    public static bool MatchesCreated(GenerationJobDto submitted, GenerationJobDto? stored) =>
        submitted.State == GenerationJobStates.Queued && MatchesExactSnapshot(submitted, stored);

    /// <summary>
    /// Replays may have advanced to any valid job state, but must be for the same scoped
    /// operation, idempotency key, authoritative revisions, seed, and input fingerprint.
    /// </summary>
    public static bool MatchesReplay(GenerationJobDto requested, GenerationJobDto? stored)
    {
        if (!IsValid(requested) || !IsValid(stored) || requested.State != GenerationJobStates.Queued)
            return false;

        return requested.ProjectId == stored!.ProjectId &&
            requested.LandRevisionId == stored.LandRevisionId &&
            requested.RequirementsRevisionId == stored.RequirementsRevisionId &&
            requested.Seed == stored.Seed &&
            string.Equals(requested.InputFingerprint, stored.InputFingerprint, StringComparison.Ordinal) &&
            string.Equals(requested.Idempotency.Key, stored.Idempotency.Key, StringComparison.Ordinal) &&
            string.Equals(requested.Idempotency.Operation, stored.Idempotency.Operation, StringComparison.Ordinal) &&
            requested.Idempotency.ProjectId == stored.Idempotency.ProjectId;
    }

    /// <summary>For successful CAS, the returned snapshot must be precisely the proposed snapshot.</summary>
    public static bool MatchesExactSnapshot(GenerationJobDto expected, GenerationJobDto? stored)
    {
        if (!IsValid(expected) || !IsValid(stored))
            return false;

        // Deterministic DTO serializer checks nested result, failure and idempotency content as
        // well as all identity fields, rather than trusting just the repository status enum.
        return string.Equals(
            JsonSerializer.Serialize(expected, GenerationContractJson.StrictOptions),
            JsonSerializer.Serialize(stored, GenerationContractJson.StrictOptions),
            StringComparison.Ordinal);
    }

    /// <summary>Never publish a repository lookup response from another project or job.</summary>
    public static bool MatchesLookup(Guid projectId, Guid jobId, GenerationJobDto? stored) =>
        projectId != Guid.Empty && jobId != Guid.Empty && IsValid(stored) &&
        stored!.ProjectId == projectId && stored.JobId == jobId;

    private static bool IsValid(GenerationJobDto? job)
    {
        if (job is null)
            return false;

        try
        {
            GenerationContractValidation.Validate(job);
            return true;
        }
        catch (GenerationContractException)
        {
            return false;
        }
    }
}
