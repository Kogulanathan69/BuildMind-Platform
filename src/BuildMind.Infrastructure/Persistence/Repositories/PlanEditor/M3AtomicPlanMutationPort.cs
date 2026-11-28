using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Persistence.Errors;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Incremental F02 adapter. User-authorized Candidate Reject and Expire plus
/// their reconciliation paths are implemented; all other mutations fail closed.
/// Not registered unless the Development Candidate Reject gate is enabled.
/// </summary>
internal sealed class M3AtomicPlanMutationPort(
    BuildMindDbContext context,
    TransactionRunner transactions,
    ICurrentUser currentUser,
    EmailOtpOptions? otpOptions = null) : IAtomicPlanMutationPort
{
    private readonly M3MutationTransactionBoundary boundary = new(context, transactions, otpOptions);

    public Task<CandidateCreateMutationResponse> CreateCandidateAsync(
        CandidateCreateMutationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(CandidateCreateMutationResponse.Failed(Unsupported()));

    public Task<CandidateApplyMutationResponse> ApplyCandidateAsync(
        CandidateApplyMutationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(CandidateApplyMutationResponse.Failed(Unsupported()));

    public async Task<CandidateStateMutationResponse> RejectCandidateAsync(
        CandidateRejectMutationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var sessionVersion = TrustedSessionVersion(request.Scope);
            return await boundary.ExecuteCandidateTerminalAsync(
                request.Scope,
                sessionVersion,
                token => ExecuteRejectAsync(request, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (M3MutationAuthorizationDeniedException)
        {
            return Failure(AtomicMutationStatus.AuthorizationDenied);
        }
        catch (Exception exception) when (IsUncertain(exception))
        {
            return CandidateStateMutationResponse.OutcomeUnknown(
                request,
                new AtomicMutationResult(
                    AtomicMutationStatus.TransactionOutcomeUnknown,
                    reconciliation: new ReconciliationReference(
                        request.Scope.PlanId,
                        request.CurrentAuthorization,
                        request.Mutation)));
        }
        catch (Exception exception) when (IsReceiptDuplicate(exception))
        {
            return await ReadDuplicateAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return Failure(AtomicMutationStatus.InvalidDependencyResponse);
        }
        catch (Exception exception) when (
            PersistenceErrorClassifier.TryClassifyDatabaseFailure(
                exception, cancellationToken, out var failure))
        {
            return Failure(MapFailure(failure));
        }
    }

    public async Task<CandidateStateMutationResponse> ExpireCandidateAsUserAsync(
        CandidateExpireMutationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var sessionVersion = TrustedSessionVersion(request.Scope);
            return await boundary.ExecuteCandidateTerminalAsync(
                request.Scope, sessionVersion,
                token => ExecuteExpireAsync(request, token), cancellationToken).ConfigureAwait(false);
        }
        catch (M3MutationAuthorizationDeniedException) { return Failure(AtomicMutationStatus.AuthorizationDenied); }
        catch (Exception exception) when (IsUncertain(exception))
        {
            return CandidateStateMutationResponse.OutcomeUnknown(request,
                new AtomicMutationResult(AtomicMutationStatus.TransactionOutcomeUnknown,
                    reconciliation: new ReconciliationReference(request.Scope.PlanId,
                        request.CurrentAuthorization, request.Mutation)));
        }
        catch (Exception exception) when (IsReceiptDuplicate(exception))
        {
            return await ReadDuplicateAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException) { return Failure(AtomicMutationStatus.InvalidDependencyResponse); }
        catch (Exception exception) when (PersistenceErrorClassifier.TryClassifyDatabaseFailure(
            exception, cancellationToken, out var failure)) { return Failure(MapFailure(failure)); }
    }

    public Task<PlanRevisionMutationResponse> AppendPlanRevisionAsync(
        PlanRevisionAppendMutationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(PlanRevisionMutationResponse.Failed(Unsupported()));

    public Task<FinalConfirmationMutationResponse> ConfirmFinalPlanAsync(
        FinalPlanConfirmationMutationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(FinalConfirmationMutationResponse.Failed(Unsupported()));

    public async Task<ReconciliationResult> ReconcileAsync(
        AtomicMutationReconciliationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var reference = request.Reference;
        if (reference.Mutation.Operation is not (ProvisionalMutationOperation.CandidateReject or
            ProvisionalMutationOperation.CandidateExpire))
            return new(ReconciliationStatus.Indeterminate, reference);

        var current = reference.Authorization;
        var scope = AtomicMutationScope.Create(
            current.ProjectId,
            reference.PlanId,
            reference.Mutation.OperationId,
            reference.Mutation.Operation,
            current.AuthenticatedActorId,
            current.Version);

        try
        {
            var sessionVersion = TrustedSessionVersion(scope);
            return await boundary.ExecuteCandidateTerminalAsync(
                scope,
                sessionVersion,
                async token =>
                {
                    var receipt = await ReadReceiptForUpdateAsync(
                        current.ProjectId,
                        reference.PlanId,
                        reference.Mutation.OperationId,
                        token).ConfigureAwait(false);
                    if (receipt is null)
                        return new ReconciliationResult(
                            ReconciliationStatus.ConfirmedAbsent, reference);

                    var historical = request.HistoricalAuthorization;
                    var receiptOperation = reference.Mutation.Operation == ProvisionalMutationOperation.CandidateReject
                        ? AtomicReceiptOperation.CandidateReject : AtomicReceiptOperation.CandidateExpire;
                    var expected = new M3ReceiptExpectation(
                        historical.ProjectId,
                        reference.PlanId,
                        reference.Mutation.OperationId,
                        receiptOperation,
                        historical.AuthenticatedActorId,
                        historical.Version.Value,
                        reference.Mutation.FingerprintProfileVersion,
                        reference.Mutation.Fingerprint);

                    if (M3ReceiptIdentityGuard.Compare(
                            expected,
                            reference.Mutation.OperationId,
                            receiptOperation,
                            receipt) != M3ReceiptIdentityMatch.MetadataMatches)
                    {
                        return new ReconciliationResult(
                            ReconciliationStatus.ConflictingIdentity, reference);
                    }

                    _ = receiptOperation == AtomicReceiptOperation.CandidateReject
                        ? M3CandidateRejectReceiptCodec.Read(receipt, current.ProjectId,
                            reference.PlanId, receipt.DurableOutcomeId)
                        : M3CandidateExpireReceiptCodec.Read(receipt, current.ProjectId,
                            reference.PlanId, receipt.DurableOutcomeId);

                    var evidence = new CommittedMutationEvidence(
                        receipt.DurableOutcomeId,
                        reference.PlanId,
                        historical,
                        reference.Mutation);
                    return new ReconciliationResult(
                        ReconciliationStatus.CommittedMatching,
                        reference,
                        evidence);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (M3MutationAuthorizationDeniedException)
        {
            return new(ReconciliationStatus.UnauthorizedOrNotFound, reference);
        }
        catch (InvalidDataException)
        {
            return new(ReconciliationStatus.Indeterminate, reference);
        }
        catch (Exception exception) when (
            IsUncertain(exception) ||
            PersistenceErrorClassifier.TryClassifyDatabaseFailure(
                exception, cancellationToken, out _))
        {
            return new(ReconciliationStatus.DependencyUnavailable, reference);
        }
    }

    private async Task<CandidateStateMutationResponse> ExecuteRejectAsync(
        CandidateRejectMutationRequest request,
        CancellationToken cancellationToken)
    {
        var scope = request.Scope;
        var existing = await ReadReceiptForUpdateAsync(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
            return Replay(request, existing);

        var candidate = await new M3LockedCandidateReader(context).ReadAsync(
            scope.ProjectId,
            scope.PlanId,
            request.CandidateId,
            scope.TrustedActorId,
            cancellationToken).ConfigureAwait(false);
        if (candidate is null)
            return Failure(AtomicMutationStatus.CandidateStateConflict);

        var authoritativeNow = await new M3DatabaseUtcClock(context)
            .ReadAsync(cancellationToken).ConfigureAwait(false);

        context.Attach(candidate);
        if (!M3CandidateTerminalTransition.TryReject(
                request, candidate, authoritativeNow))
        {
            context.Entry(candidate).State = EntityState.Detached;
            return Failure(AtomicMutationStatus.CandidateStateConflict);
        }

        var payload = AtomicCandidatePayload.Create(
            candidate.CandidateId,
            candidate.ProjectId,
            candidate.PlanId,
            candidate.Status,
            candidate.GeometryHash,
            candidate.ValidationId);
        var receipt = M3CandidateRejectReceiptCodec.Create(
            request, payload, authoritativeNow);
        context.Add(receipt);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return CandidateStateMutationResponse.Succeeded(
            request,
            SuccessResult(request, AtomicMutationStatus.Succeeded),
            payload);
    }

    private async Task<CandidateStateMutationResponse> ExecuteExpireAsync(
        CandidateExpireMutationRequest request, CancellationToken cancellationToken)
    {
        var scope = request.Scope;
        var existing = await ReadReceiptForUpdateAsync(scope.ProjectId, scope.PlanId,
            scope.OperationId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
            return Replay(request, existing);

        var candidate = await new M3LockedCandidateReader(context).ReadAsync(
            scope.ProjectId, scope.PlanId, request.CandidateId, scope.TrustedActorId,
            cancellationToken).ConfigureAwait(false);
        if (candidate is null)
            return Failure(AtomicMutationStatus.CandidateStateConflict);

        var authoritativeNow = await new M3DatabaseUtcClock(context)
            .ReadAsync(cancellationToken).ConfigureAwait(false);
        context.Attach(candidate);
        if (!M3CandidateTerminalTransition.TryExpire(request, candidate, authoritativeNow))
        {
            context.Entry(candidate).State = EntityState.Detached;
            return Failure(AtomicMutationStatus.CandidateStateConflict);
        }

        var payload = AtomicCandidatePayload.Create(candidate.CandidateId, candidate.ProjectId,
            candidate.PlanId, candidate.Status, candidate.GeometryHash, candidate.ValidationId);
        context.Add(M3CandidateExpireReceiptCodec.Create(request, payload, authoritativeNow));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return CandidateStateMutationResponse.Succeeded(request,
            SuccessResult(request, AtomicMutationStatus.Succeeded), payload);
    }

    private async Task<CandidateStateMutationResponse> ReadDuplicateAsync(
        CandidateRejectMutationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var sessionVersion = TrustedSessionVersion(request.Scope);
            return await boundary.ExecuteCandidateTerminalAsync(
                request.Scope,
                sessionVersion,
                async token =>
                {
                    var receipt = await ReadReceiptForUpdateAsync(
                        request.Scope.ProjectId,
                        request.Scope.PlanId,
                        request.Scope.OperationId,
                        token).ConfigureAwait(false);
                    return receipt is null
                        ? Failure(AtomicMutationStatus.PersistenceFailure)
                        : Replay(request, receipt);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (M3MutationAuthorizationDeniedException)
        {
            return Failure(AtomicMutationStatus.AuthorizationDenied);
        }
        catch (Exception exception) when (IsUncertain(exception))
        {
            return CandidateStateMutationResponse.OutcomeUnknown(
                request,
                new AtomicMutationResult(
                    AtomicMutationStatus.TransactionOutcomeUnknown,
                    reconciliation: new ReconciliationReference(
                        request.Scope.PlanId,
                        request.CurrentAuthorization,
                        request.Mutation)));
        }
        catch (Exception exception) when (
            PersistenceErrorClassifier.TryClassifyDatabaseFailure(
                exception, cancellationToken, out var failure))
        {
            return Failure(MapFailure(failure));
        }
    }

    private async Task<CandidateStateMutationResponse> ReadDuplicateAsync(
        CandidateExpireMutationRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var sessionVersion = TrustedSessionVersion(request.Scope);
            return await boundary.ExecuteCandidateTerminalAsync(request.Scope, sessionVersion,
                async token =>
                {
                    var receipt = await ReadReceiptForUpdateAsync(request.Scope.ProjectId,
                        request.Scope.PlanId, request.Scope.OperationId, token).ConfigureAwait(false);
                    return receipt is null ? Failure(AtomicMutationStatus.PersistenceFailure)
                        : Replay(request, receipt);
                }, cancellationToken).ConfigureAwait(false);
        }
        catch (M3MutationAuthorizationDeniedException) { return Failure(AtomicMutationStatus.AuthorizationDenied); }
        catch (Exception exception) when (IsUncertain(exception))
        {
            return CandidateStateMutationResponse.OutcomeUnknown(request,
                new AtomicMutationResult(AtomicMutationStatus.TransactionOutcomeUnknown,
                    reconciliation: new ReconciliationReference(request.Scope.PlanId,
                        request.CurrentAuthorization, request.Mutation)));
        }
        catch (Exception exception) when (PersistenceErrorClassifier.TryClassifyDatabaseFailure(
            exception, cancellationToken, out var failure)) { return Failure(MapFailure(failure)); }
    }

    private static CandidateStateMutationResponse Replay(
        CandidateRejectMutationRequest request,
        AtomicMutationReceiptRecord receipt)
    {
        var scope = request.Scope;
        if (receipt.AuthenticatedActorId != scope.TrustedActorId)
            return Failure(AtomicMutationStatus.AuthorizationDenied);
        if (receipt.AuthorizationVersion != scope.AuthorizationVersion.Value)
            return Failure(AtomicMutationStatus.AuthorizationVersionMismatch);
        if (receipt.Operation != AtomicReceiptOperation.CandidateReject ||
            receipt.FingerprintProfileVersion != request.Mutation.FingerprintProfileVersion ||
            !string.Equals(
                receipt.Fingerprint,
                request.Mutation.Fingerprint.Value,
                StringComparison.Ordinal))
        {
            return Failure(AtomicMutationStatus.FingerprintConflict);
        }

        var expectation = new M3ReceiptExpectation(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            AtomicReceiptOperation.CandidateReject,
            scope.TrustedActorId,
            scope.AuthorizationVersion.Value,
            request.Mutation.FingerprintProfileVersion,
            request.Mutation.Fingerprint);
        if (M3ReceiptIdentityGuard.Compare(
                expectation,
                request.Mutation.OperationId,
                AtomicReceiptOperation.CandidateReject,
                receipt) != M3ReceiptIdentityMatch.MetadataMatches)
        {
            return Failure(AtomicMutationStatus.FingerprintConflict);
        }

        var payload = M3CandidateRejectReceiptCodec.Read(receipt, request);
        return CandidateStateMutationResponse.MatchingDuplicate(
            request,
            SuccessResult(request, AtomicMutationStatus.MatchingDuplicate),
            payload);
    }

    private static CandidateStateMutationResponse Replay(
        CandidateExpireMutationRequest request, AtomicMutationReceiptRecord receipt)
    {
        var scope = request.Scope;
        if (receipt.AuthenticatedActorId != scope.TrustedActorId)
            return Failure(AtomicMutationStatus.AuthorizationDenied);
        if (receipt.AuthorizationVersion != scope.AuthorizationVersion.Value)
            return Failure(AtomicMutationStatus.AuthorizationVersionMismatch);
        if (receipt.Operation != AtomicReceiptOperation.CandidateExpire ||
            receipt.FingerprintProfileVersion != request.Mutation.FingerprintProfileVersion ||
            !string.Equals(receipt.Fingerprint, request.Mutation.Fingerprint.Value,
                StringComparison.Ordinal))
            return Failure(AtomicMutationStatus.FingerprintConflict);

        var expected = new M3ReceiptExpectation(scope.ProjectId, scope.PlanId, scope.OperationId,
            AtomicReceiptOperation.CandidateExpire, scope.TrustedActorId,
            scope.AuthorizationVersion.Value, request.Mutation.FingerprintProfileVersion,
            request.Mutation.Fingerprint);
        if (M3ReceiptIdentityGuard.Compare(expected, request.Mutation.OperationId,
                AtomicReceiptOperation.CandidateExpire, receipt) != M3ReceiptIdentityMatch.MetadataMatches)
            return Failure(AtomicMutationStatus.FingerprintConflict);

        var payload = M3CandidateExpireReceiptCodec.Read(receipt, request);
        return CandidateStateMutationResponse.MatchingDuplicate(request,
            SuccessResult(request, AtomicMutationStatus.MatchingDuplicate), payload);
    }

    private Task<AtomicMutationReceiptRecord?> ReadReceiptForUpdateAsync(
        Guid projectId,
        Guid planId,
        Guid operationId,
        CancellationToken cancellationToken) =>
        context.Set<AtomicMutationReceiptRecord>()
            .FromSqlInterpolated($"""
                SELECT *
                FROM atomic_plan_mutation_receipts
                WHERE project_id = {projectId}
                    AND plan_id = {planId}
                    AND operation_id = {operationId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

    private static AtomicMutationResult SuccessResult(
        CandidateRejectMutationRequest request,
        AtomicMutationStatus status) =>
        new(
            status,
            new AtomicMutationEvidence(
                request.CandidateId,
                request.Scope.PlanId,
                request.CurrentAuthorization,
                request.Mutation));

    private static AtomicMutationResult SuccessResult(
        CandidateExpireMutationRequest request, AtomicMutationStatus status) =>
        new(status, new AtomicMutationEvidence(request.CandidateId, request.Scope.PlanId,
            request.CurrentAuthorization, request.Mutation));

    private static AtomicMutationResult Unsupported() =>
        new(AtomicMutationStatus.InvalidDependencyResponse);

    private static CandidateStateMutationResponse Failure(AtomicMutationStatus status) =>
        CandidateStateMutationResponse.Failed(new AtomicMutationResult(status));

    private static bool IsUncertain(Exception exception) =>
        PersistenceErrorClassifier.TryClassifyDatabaseFailure(
            exception, out var failure) &&
        failure.Kind is PersistenceFailureKind.TransactionOutcomeUnknown or
            PersistenceFailureKind.RollbackUnconfirmed;

    private static bool IsReceiptDuplicate(Exception exception)
    {
        if (!PersistenceErrorClassifier.TryClassifyDatabaseFailure(
                exception, out var failure) ||
            failure.Kind != PersistenceFailureKind.DuplicateKey)
        {
            return false;
        }

        return IsReceiptPrimaryKeyDuplicate(failure);
    }

    internal static bool IsReceiptPrimaryKeyDuplicate(PersistenceFailure failure)
    {
        return failure.Kind == PersistenceFailureKind.DuplicateKey &&
               string.Equals(
                   failure.ConstraintTable,
                   "atomic_plan_mutation_receipts",
                   StringComparison.OrdinalIgnoreCase) &&
               string.Equals(
                   failure.ConstraintName,
                   "PRIMARY",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static AtomicMutationStatus MapFailure(PersistenceFailure failure) =>
        failure.Kind is PersistenceFailureKind.ConnectionFailure or
            PersistenceFailureKind.Deadlock or
            PersistenceFailureKind.LockTimeout or
            PersistenceFailureKind.CommandTimeout
            ? AtomicMutationStatus.DependencyUnavailable
            : AtomicMutationStatus.PersistenceFailure;

    private long TrustedSessionVersion(AtomicMutationScope scope)
    {
        try
        {
            return currentUser.GetRequiredUserId() == scope.TrustedActorId
                ? currentUser.GetRequiredSessionVersion()
                : throw new UnauthenticatedAccessException();
        }
        catch (UnauthenticatedAccessException)
        {
            throw new M3MutationAuthorizationDeniedException();
        }
    }
}
