using System.Security.Cryptography;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.PlanEditor.Mutations;

public interface IAtomicCandidateExpireService
{
    Task<CandidateStateMutationResponse> ExpireAsync(Guid projectId, Guid planId,
        Guid candidateId, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken);
}

/// <summary>Builds the user-authorized expiration command from trusted identity and fresh ownership.</summary>
public sealed class AtomicCandidateExpireService(ICurrentUser currentUser,
    IProjectAuthorizationPort authorization, AtomicPlanMutationConsumer mutations)
    : IAtomicCandidateExpireService
{
    public async Task<CandidateStateMutationResponse> ExpireAsync(Guid projectId, Guid planId,
        Guid candidateId, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || planId == Guid.Empty || candidateId == Guid.Empty ||
            expiresAtUtc.Offset != TimeSpan.Zero || expiresAtUtc.UtcTicks % 10 != 0)
            return Failed(AtomicMutationStatus.InvalidDependencyResponse);
        Guid actorId;
        try { actorId = currentUser.GetRequiredUserId(); }
        catch (UnauthenticatedAccessException) { return Failed(AtomicMutationStatus.AuthorizationDenied); }

        var result = await authorization.AuthorizeOwnerAsync(projectId, actorId, cancellationToken)
            .ConfigureAwait(false);
        if (result is null) return Failed(AtomicMutationStatus.InvalidDependencyResponse);
        if (result.Status == ProjectAuthorizationStatus.Denied)
            return result.Snapshot is null ? Failed(AtomicMutationStatus.AuthorizationDenied)
                : Failed(AtomicMutationStatus.InvalidDependencyResponse);
        if (result.Status != ProjectAuthorizationStatus.Authorized || result.Snapshot is not { } snapshot ||
            snapshot.ProjectId != projectId || snapshot.ActorId != actorId || !snapshot.Version.IsValid)
            return Failed(AtomicMutationStatus.InvalidDependencyResponse);

        var operationId = CreateOperationId(projectId, planId, candidateId);
        var scope = AtomicMutationScope.Create(projectId, planId, operationId,
            ProvisionalMutationOperation.CandidateExpire, actorId, snapshot.Version);
        var input = new CandidateExpireFingerprintInput(scope.ToFingerprintScope(), candidateId, expiresAtUtc);
        var request = CandidateExpireMutationRequest.Create(scope,
            new AuthorizationBinding(projectId, actorId, snapshot.Version),
            new MutationIdentity(operationId, scope.Operation, MutationFingerprintProfileV1.ProfileNumber,
                MutationFingerprintProfileV1.Compute(input)), candidateId, expiresAtUtc);
        return await mutations.ExpireCandidateAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static CandidateStateMutationResponse Failed(AtomicMutationStatus status) =>
        CandidateStateMutationResponse.Failed(new AtomicMutationResult(status));

    private static Guid CreateOperationId(Guid projectId, Guid planId, Guid candidateId)
    {
        ReadOnlySpan<byte> domain = "BuildMind/F02/CandidateExpire/OperationId/V1"u8;
        Span<byte> material = stackalloc byte[domain.Length + 48];
        domain.CopyTo(material); projectId.TryWriteBytes(material[domain.Length..], true, out _);
        planId.TryWriteBytes(material[(domain.Length + 16)..], true, out _);
        candidateId.TryWriteBytes(material[(domain.Length + 32)..], true, out _);
        Span<byte> digest = stackalloc byte[32]; SHA256.HashData(material, digest);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80); digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return new Guid(digest[..16], true);
    }
}
