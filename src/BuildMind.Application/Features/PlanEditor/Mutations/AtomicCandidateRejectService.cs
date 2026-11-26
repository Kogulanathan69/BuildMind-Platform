using System.Security.Cryptography;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.PlanEditor.Mutations;

public interface IAtomicCandidateRejectService
{
    Task<CandidateStateMutationResponse> RejectAsync(
        Guid projectId,
        Guid planId,
        Guid candidateId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Constructs the sealed Candidate Reject request only from a trusted actor and
/// a fresh owner-scoped authorization snapshot. The bodyless HTTP contract has
/// no caller-generated key, so the stable operation identity is derived from
/// project, plan and candidate under a Reject-specific domain; the raw candidate
/// identity remains the durable outcome.
/// </summary>
public sealed class AtomicCandidateRejectService(
    ICurrentUser currentUser,
    IProjectAuthorizationPort authorization,
    AtomicPlanMutationConsumer mutations) : IAtomicCandidateRejectService
{
    public async Task<CandidateStateMutationResponse> RejectAsync(
        Guid projectId,
        Guid planId,
        Guid candidateId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || planId == Guid.Empty || candidateId == Guid.Empty)
            return Failure(AtomicMutationStatus.InvalidDependencyResponse);

        Guid actorId;
        try
        {
            actorId = currentUser.GetRequiredUserId();
        }
        catch (UnauthenticatedAccessException)
        {
            return Failure(AtomicMutationStatus.AuthorizationDenied);
        }

        var authorizationResult = await authorization.AuthorizeOwnerAsync(
            projectId, actorId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (authorizationResult is null)
            return Failure(AtomicMutationStatus.InvalidDependencyResponse);
        if (authorizationResult.Status == ProjectAuthorizationStatus.Denied)
            return authorizationResult.Snapshot is null
                ? Failure(AtomicMutationStatus.AuthorizationDenied)
                : Failure(AtomicMutationStatus.InvalidDependencyResponse);
        if (authorizationResult.Status != ProjectAuthorizationStatus.Authorized ||
            authorizationResult.Snapshot is not { } snapshot ||
            snapshot.ProjectId != projectId ||
            snapshot.ActorId != actorId ||
            !snapshot.Version.IsValid)
        {
            return Failure(AtomicMutationStatus.InvalidDependencyResponse);
        }

        var operationId = CreateOperationId(projectId, planId, candidateId);
        var scope = AtomicMutationScope.Create(
            projectId,
            planId,
            operationId,
            ProvisionalMutationOperation.CandidateReject,
            actorId,
            snapshot.Version);
        var binding = new AuthorizationBinding(projectId, actorId, snapshot.Version);
        var fingerprint = MutationFingerprintProfileV1.Compute(
            new CandidateRejectFingerprintInput(
                scope.ToFingerprintScope(), candidateId));
        var identity = new MutationIdentity(
            scope.OperationId,
            scope.Operation,
            MutationFingerprintProfileV1.ProfileNumber,
            fingerprint);
        var request = CandidateRejectMutationRequest.Create(
            scope, binding, identity, candidateId);

        return await mutations.RejectCandidateAsync(request, cancellationToken)
            .ConfigureAwait(false);
    }

    private static CandidateStateMutationResponse Failure(AtomicMutationStatus status) =>
        CandidateStateMutationResponse.Failed(new AtomicMutationResult(status));

    private static Guid CreateOperationId(Guid projectId, Guid planId, Guid candidateId)
    {
        ReadOnlySpan<byte> domain = "BuildMind/F02/CandidateReject/OperationId/V1"u8;
        Span<byte> material = stackalloc byte[domain.Length + 48];
        domain.CopyTo(material);
        projectId.TryWriteBytes(material[domain.Length..], bigEndian: true, out _);
        planId.TryWriteBytes(material[(domain.Length + 16)..], bigEndian: true, out _);
        candidateId.TryWriteBytes(material[(domain.Length + 32)..], bigEndian: true, out _);

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(material, digest);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80); // RFC 9562 version 8, application-defined.
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80); // RFC variant.
        return new Guid(digest[..16], bigEndian: true);
    }
}
