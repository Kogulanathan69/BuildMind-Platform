using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.Requirements.Integration;

/// <summary>
/// M5-owned, isolated adapter. Its dependency is an M4-implemented protected persistence
/// boundary, NOT the legacy IRequirementRevisionRepository.TrySaveAtomicallyAsync method.
/// No DI registration or database implementation is provided by this adapter.
/// </summary>
public sealed class M5C01IsolatedM4Adapter : IM5C01IsolatedProtectedWritePort
{
    private readonly IM5C01AuthoritativeAtomicPort _atomic;

    public M5C01IsolatedM4Adapter(IM5C01AuthoritativeAtomicPort atomic) =>
        _atomic = atomic ?? throw new ArgumentNullException(nameof(atomic));

    public async Task<M5C01Outcome> ExecuteOnceAsync(M5C01PreparedCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        token.ThrowIfCancellationRequested();
        Validate(command);
        // Exactly one call, no automatic retry. M4 must perform transactional authority recheck,
        // project-row-first lock, CAS, durable OperationId and fingerprint processing.
        var result = await _atomic.ExecuteAuthorizedOnceAsync(command, token).ConfigureAwait(false);
        return CheckReceipt(command.Revision.Id, result);
    }

    public async Task<M5C01Outcome> ReconcileReadOnlyAsync(
        Guid projectId, Guid operationId, string fingerprint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || operationId == Guid.Empty)
            throw new ArgumentException("Valid project and operation identities are required.");
        M5C01IsolatedReconciliationGuard.ValidateFingerprint(fingerprint);
        // Application preflight in M5C01IsolatedWorkflow is not the read security boundary.
        // M4 MUST independently check current trusted actor, ownership, version and operation
        // fingerprint against authoritative durable state inside this call. Never guess success.
        var result = await _atomic.ReconcileAuthorizedReadOnlyAsync(
            projectId, operationId, fingerprint, token).ConfigureAwait(false);
        if (result is null) throw new InvalidOperationException("Authoritative reconciliation returned null.");
        return result;
    }

    /// <summary>
    /// Command-bound authoritative reconciliation. Requires matching immutable revision ID.
    /// This is only an M5 receipt check; M4 still owns fresh authorization and durable reads.
    /// </summary>
    public async Task<M5C01Outcome> ReconcileVerifiedAsync(M5C01PreparedCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        token.ThrowIfCancellationRequested();
        Validate(command);
        var result = await ReconcileReadOnlyAsync(
            command.Authority.ProjectId, command.OperationId, command.Fingerprint, token).ConfigureAwait(false);
        return CheckReceipt(command.Revision.Id, result);
    }

    private static void Validate(M5C01PreparedCommand command)
    {
        ProjectAuthorizationSnapshot a = command.Authority;
        if (a.ProjectId != command.Revision.ProjectId ||
            a.ProjectId == Guid.Empty || a.ActorId == Guid.Empty || !a.Version.IsValid ||
            command.OperationId == Guid.Empty || command.Revision.Id == Guid.Empty ||
            command.ExpectedRevisionId == Guid.Empty)
            throw new InvalidOperationException("Invalid trusted command identity.");
        M5C01IsolatedReconciliationGuard.ValidateFingerprint(command.Fingerprint);
    }

    private static M5C01Outcome CheckReceipt(Guid proposedRevision, M5C01Outcome? receipt)
    {
        if (receipt is null)
            throw new InvalidOperationException("Missing authoritative save receipt; outcome may be unknown.");
        if (receipt.Kind is M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay)
        {
            if (receipt.SavedRevisionId != proposedRevision)
                throw new InvalidOperationException("Inconsistent authoritative save receipt; do not retry.");
        }
        return receipt;
    }
}

/// <summary>
/// Provisional contract for an M4-owned atomic implementation.
/// This interface itself DOES NOT make any database operation transactional or idempotent.
/// M1/M3/M4 and Captain must approve final shared contract before use outside isolation.
/// </summary>
public interface IM5C01AuthoritativeAtomicPort
{
    Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(M5C01PreparedCommand command, CancellationToken token);
    Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(
        Guid projectId, Guid operationId, string fingerprint, CancellationToken token);
}