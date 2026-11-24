using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.Features.Requirements.Integration;

/// <summary>
/// Isolated M5 application preflight. M4 durable reconciliation MUST independently enforce
/// trusted actor, current ownership, authorization version, OperationId and fingerprint
/// in its authoritative transaction/read boundary. Never interpret unknown as success.
/// </summary>
public static class M5C01IsolatedReconciliationGuard
{
    public static M5C01OutcomeKind? EvaluateAuthority(
        ProjectAuthorizationSnapshot original, ProjectAuthorizationSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(current);
        if (original.ProjectId != current.ProjectId || original.ActorId != current.ActorId)
            return M5C01OutcomeKind.AccessDenied;
        if (!original.Version.IsValid || !current.Version.IsValid || original.Version != current.Version)
            return M5C01OutcomeKind.AuthorizationChanged;
        return null;
    }

    public static void ValidateFingerprint(string fingerprint)
    {
        // STEP105 isolated draft uses lowercase SHA-256 in hexadecimal. Final wire profile
        // is NOT frozen and must be reconciled with M4 before shared persistence.
        if (fingerprint is null || fingerprint.Length != 64 ||
            fingerprint.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
            throw new ArgumentException("A valid isolated fingerprint is required.", nameof(fingerprint));
    }

    public static bool NeedsAuthoritativeReconciliation(M5C01Outcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.Kind == M5C01OutcomeKind.CommitOutcomeUnknown;
    }

    public static bool IsConfirmedSuccess(M5C01Outcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.Kind is M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay;
    }

    public static void EnsureMatchingReceipt(M5C01PreparedCommand command, M5C01Outcome outcome)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(outcome);
        if (IsConfirmedSuccess(outcome) && outcome.SavedRevisionId != command.Revision.Id)
            throw new InvalidOperationException("Authoritative receipt identity differs; never retry blindly.");
    }
}