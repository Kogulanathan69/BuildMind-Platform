using System.Text.RegularExpressions;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.Generation.Contracts;

namespace BuildMind.Application.Features.Generation.Services;

public sealed record StartGenerationJobRequest(
    Guid ProjectId,
    string IdempotencyKey,
    int Seed,
    Guid? ExpectedLandRevisionId = null,
    Guid? ExpectedRequirementsRevisionId = null);

public enum GenerationOperationStatus
{
    Accepted,
    Replayed,
    Success,
    InvalidRequest,
    Unauthenticated,
    NotFound,
    RevisionConflict,
    IdempotencyConflict,
    InputIncomplete,
    DependencyUnavailable
}

public sealed record GenerationJobOperationResult(
    GenerationOperationStatus Status,
    GenerationJobDto? Job = null,
    IReadOnlyList<string>? DiagnosticCodes = null);

public interface IGenerationJobOrchestrator
{
    Task<GenerationJobOperationResult> StartOrReplayAsync(
        StartGenerationJobRequest request,
        CancellationToken cancellationToken);

    Task<GenerationJobOperationResult> GetJobAsync(
        Guid projectId,
        Guid jobId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Orchestrates M6 D05 generation jobs: M1 authorization, M5/M2 input snapshot binding,
/// idempotent creation, QUEUED -> RUNNING -> SUCCEEDED/INFEASIBLE/FAILED lifecycle,
/// Python generation execution, and validation of one to three alternatives.
/// </summary>
public sealed partial class GenerationJobOrchestrator(
    ICurrentUser currentUser,
    IGenerationAuthorizationPort authorization,
    IGenerationInputContextPort inputContext,
    IGenerationEngineClient engine,
    IGenerationJobRepository repository,
    IGenerationAlternativeEvidenceVerifier evidenceVerifier,
    TimeProvider clock,
    Func<Guid>? idFactory = null) : IGenerationJobOrchestrator
{
    private readonly ICurrentUser _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
    private readonly IGenerationAuthorizationPort _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
    private readonly IGenerationInputContextPort _inputContext = inputContext ?? throw new ArgumentNullException(nameof(inputContext));
    private readonly IGenerationEngineClient _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    private readonly IGenerationJobRepository _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    private readonly IGenerationAlternativeEvidenceVerifier _evidenceVerifier = evidenceVerifier ?? throw new ArgumentNullException(nameof(evidenceVerifier));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly Func<Guid> _idFactory = idFactory ?? Guid.NewGuid;

    [GeneratedRegex(@"\A[A-Za-z0-9._~-]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyKeyPattern();

    public async Task<GenerationJobOperationResult> StartOrReplayAsync(
        StartGenerationJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidStartRequest(request))
            return new(GenerationOperationStatus.InvalidRequest);

        Guid actorId;
        try
        {
            actorId = _currentUser.GetRequiredUserId();
        }
        catch (UnauthenticatedAccessException)
        {
            return new(GenerationOperationStatus.Unauthenticated);
        }

        var auth = await _authorization.AuthorizeOwnerAsync(request.ProjectId, actorId, cancellationToken)
            .ConfigureAwait(false);
        if (!IsAuthorized(auth, request.ProjectId, actorId, out var authSnapshot))
            return new(GenerationOperationStatus.NotFound);

        var resolution = await _inputContext.ResolveAsync(
                authSnapshot,
                request.ExpectedLandRevisionId,
                request.ExpectedRequirementsRevisionId,
                request.Seed,
                cancellationToken)
            .ConfigureAwait(false);

        switch (resolution.Status)
        {
            case GenerationInputResolutionStatus.Unauthorized:
                return new(GenerationOperationStatus.NotFound);
            case GenerationInputResolutionStatus.StaleRevision:
                return new(GenerationOperationStatus.RevisionConflict, DiagnosticCodes: resolution.DiagnosticCodes);
            case GenerationInputResolutionStatus.Incomplete:
                return new(GenerationOperationStatus.InputIncomplete, DiagnosticCodes: resolution.DiagnosticCodes);
            case GenerationInputResolutionStatus.Unavailable:
                return new(GenerationOperationStatus.DependencyUnavailable, DiagnosticCodes: resolution.DiagnosticCodes);
            case GenerationInputResolutionStatus.Ready when resolution.Input is not null:
                break;
            default:
                return new(GenerationOperationStatus.DependencyUnavailable);
        }

        var input = resolution.Input!;
        GenerationContractValidation.Validate(input);
        if (input.ProjectId != request.ProjectId ||
            input.Seed != request.Seed ||
            (request.ExpectedLandRevisionId is { } expectedLand && input.LandRevisionId != expectedLand) ||
            (request.ExpectedRequirementsRevisionId is { } expectedReq && input.RequirementsRevisionId != expectedReq))
        {
            return new(GenerationOperationStatus.RevisionConflict);
        }

        var fingerprint = GenerationInputFingerprint.Compute(input);
        var createdAt = AlignToMicroseconds(_clock.GetUtcNow());
        var jobId = _idFactory();
        var correlationId = _idFactory();

        var queued = new GenerationJobDto
        {
            SchemaVersion = GenerationJobWire.SchemaVersion,
            ProjectId = input.ProjectId,
            LandRevisionId = input.LandRevisionId,
            RequirementsRevisionId = input.RequirementsRevisionId,
            JobId = jobId,
            CorrelationId = correlationId,
            Seed = input.Seed,
            State = GenerationJobStates.Queued,
            Idempotency = new JobIdempotencyDto
            {
                Key = request.IdempotencyKey,
                ProjectId = input.ProjectId,
                Operation = GenerationJobWire.Operation,
                InputFingerprint = fingerprint,
                Seed = input.Seed,
            },
            InputFingerprint = fingerprint,
            CreatedAtUtc = createdAt,
            StartedAtUtc = null,
            CompletedAtUtc = null,
            Result = null,
            Failure = null,
        };
        GenerationContractValidation.Validate(queued);

        var createResult = await _repository.TryCreateQueuedAsync(
                queued, authSnapshot, cancellationToken)
            .ConfigureAwait(false);

        switch (createResult.Status)
        {
            case GenerationJobCreateStatus.AuthorizationDenied:
                return new(GenerationOperationStatus.NotFound);
            case GenerationJobCreateStatus.AuthorizationVersionMismatch:
                return new(GenerationOperationStatus.RevisionConflict);
            case GenerationJobCreateStatus.IdempotencyConflict:
                return new(GenerationOperationStatus.IdempotencyConflict);
            case GenerationJobCreateStatus.Replayed when createResult.Job is not null:
                if (!GenerationJobRepositoryResponseGuard.MatchesReplay(queued, createResult.Job))
                    return new(GenerationOperationStatus.DependencyUnavailable);
                return new(GenerationOperationStatus.Replayed, createResult.Job);
            case GenerationJobCreateStatus.Created when createResult.Job is not null:
                if (!GenerationJobRepositoryResponseGuard.MatchesCreated(queued, createResult.Job))
                    return new(GenerationOperationStatus.DependencyUnavailable);
                queued = createResult.Job;
                break;
            default:
                return new(GenerationOperationStatus.DependencyUnavailable);
        }

        var startedAt = MaxTimestamp(createdAt, AlignToMicroseconds(_clock.GetUtcNow()));
        var running = new GenerationJobDto
        {
            SchemaVersion = queued.SchemaVersion,
            ProjectId = queued.ProjectId,
            LandRevisionId = queued.LandRevisionId,
            RequirementsRevisionId = queued.RequirementsRevisionId,
            JobId = queued.JobId,
            CorrelationId = queued.CorrelationId,
            Seed = queued.Seed,
            State = GenerationJobStates.Running,
            Idempotency = queued.Idempotency,
            InputFingerprint = queued.InputFingerprint,
            CreatedAtUtc = queued.CreatedAtUtc,
            StartedAtUtc = startedAt,
            CompletedAtUtc = null,
            Result = null,
            Failure = null,
        };

        var startTransition = await _repository.TryTransitionAsync(
                queued, running, authSnapshot, cancellationToken)
            .ConfigureAwait(false);
        if (startTransition.Status != GenerationJobTransitionStatus.Transitioned || startTransition.Job is null)
            return new(GenerationOperationStatus.RevisionConflict);

        if (!GenerationJobRepositoryResponseGuard.MatchesExactSnapshot(running, startTransition.Job))
            return new(GenerationOperationStatus.DependencyUnavailable);

        running = startTransition.Job;
        GenerationJobDto terminal;
        try
        {
            var result = await _engine.GenerateAsync(input, cancellationToken).ConfigureAwait(false);
            terminal = await BuildTerminalJobAsync(authSnapshot, input, running, result, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var failed = BuildFailureJob(running, RegisteredJobDiagnosticCodes.GenerationFailed, isInfeasible: false);
            try
            {
                await _repository.TryTransitionAsync(
                        running, failed, authSnapshot, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Preserve caller cancellation precedence.
            }

            throw;
        }
        catch (DependencyFailureException failure)
        {
            var code = failure.Kind switch
            {
                DependencyFailureKind.Timeout => RegisteredJobDiagnosticCodes.GenerationTimeout,
                DependencyFailureKind.Disabled or DependencyFailureKind.Unavailable => RegisteredJobDiagnosticCodes.GenerationUnavailable,
                _ => RegisteredJobDiagnosticCodes.GenerationFailed,
            };
            terminal = BuildFailureJob(running, code, isInfeasible: false);
        }
        catch (GenerationContractException)
        {
            terminal = BuildFailureJob(running, RegisteredJobDiagnosticCodes.GenerationFailed, isInfeasible: false);
        }
        catch (Exception)
        {
            // Never leave an actively claimed job RUNNING merely because an unexpected
            // dependency/validation exception escaped. Do not disclose exception details
            // to the job's public failure payload. Repository transition failures remain
            // visible to the caller and require M4's durable recovery protocol.
            terminal = BuildFailureJob(running, RegisteredJobDiagnosticCodes.GenerationFailed, isInfeasible: false);
        }

        var finishTransition = await _repository.TryTransitionAsync(
                running, terminal, authSnapshot, CancellationToken.None)
            .ConfigureAwait(false);
        if (finishTransition.Status == GenerationJobTransitionStatus.Transitioned && finishTransition.Job is not null)
            return GenerationJobRepositoryResponseGuard.MatchesExactSnapshot(terminal, finishTransition.Job)
                ? new(GenerationOperationStatus.Accepted, finishTransition.Job)
                : new(GenerationOperationStatus.DependencyUnavailable);

        if (finishTransition.Status == GenerationJobTransitionStatus.AuthorizationVersionMismatch)
            return new(GenerationOperationStatus.RevisionConflict);

        // A conflicting terminal CAS does not mean this operation completed. An owner-scoped
        // lookup can legitimately return a still-RUNNING job or another worker's terminal
        // snapshot for the same project/job. Never report Accepted for a different state,
        // fingerprint, result, or failure. Only an exact persisted terminal read-back can
        // reconcile this attempt; all other observations remain a conflict for M4 recovery.
        var latest = await _repository.GetByIdAsync(authSnapshot, running.JobId, CancellationToken.None)
            .ConfigureAwait(false);
        return GenerationJobRepositoryResponseGuard.MatchesExactSnapshot(terminal, latest)
            ? new(GenerationOperationStatus.Accepted, latest)
            : new(GenerationOperationStatus.RevisionConflict);
    }

    public async Task<GenerationJobOperationResult> GetJobAsync(
        Guid projectId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || jobId == Guid.Empty)
            return new(GenerationOperationStatus.InvalidRequest);

        Guid actorId;
        try
        {
            actorId = _currentUser.GetRequiredUserId();
        }
        catch (UnauthenticatedAccessException)
        {
            return new(GenerationOperationStatus.Unauthenticated);
        }

        var auth = await _authorization.AuthorizeOwnerAsync(projectId, actorId, cancellationToken)
            .ConfigureAwait(false);
        if (!IsAuthorized(auth, projectId, actorId, out var authSnapshot))
            return new(GenerationOperationStatus.NotFound);

        var job = await _repository.GetByIdAsync(authSnapshot, jobId, cancellationToken).ConfigureAwait(false);
        if (!GenerationJobRepositoryResponseGuard.MatchesLookup(projectId, jobId, job))
            return new(GenerationOperationStatus.NotFound);

        return new(GenerationOperationStatus.Success, job);
    }

    private async Task<GenerationJobDto> BuildTerminalJobAsync(
        GenerationAuthorizationSnapshot auth,
        GenerationInputDto input,
        GenerationJobDto running,
        GenerationResultDto? result,
        CancellationToken cancellationToken)
    {
        if (result is null)
            return BuildFailureJob(running, RegisteredJobDiagnosticCodes.GenerationFailed, isInfeasible: false);

        try
        {
            GenerationContractValidation.Validate(result);
        }
        catch (GenerationContractException)
        {
            return BuildFailureJob(running, RegisteredJobDiagnosticCodes.GenerationFailed, isInfeasible: false);
        }

        if (result.ProjectId != input.ProjectId ||
            result.LandRevisionId != input.LandRevisionId ||
            result.RequirementsRevisionId != input.RequirementsRevisionId ||
            result.Seed != input.Seed)
        {
            return BuildFailureJob(running, RegisteredJobDiagnosticCodes.InputRevisionMismatch, isInfeasible: false);
        }

        if (result.Outcome == GenerationOutcomes.Success)
        {
            if (result.Alternatives.Count is < 1 or > 3 ||
                result.Alternatives.Any(alt =>
                    alt.Validation.HasBlockingIssues ||
                    alt.Validation.GeometryValid != true ||
                    alt.Validation.RequirementsMatch != true ||
                    alt.Validation.RegulatoryEvidenceStatus != RegulatoryEvidenceStatuses.Reviewed ||
                    alt.Validation.RuleSetVersion != input.RegulatoryEvidence.RuleSetVersion))
            {
                return BuildFailureJob(running, RegisteredJobDiagnosticCodes.ValidationUnavailable, isInfeasible: false);
            }

            var stillCurrent = await _inputContext.AreRevisionsCurrentAsync(
                    auth, input.LandRevisionId, input.RequirementsRevisionId, cancellationToken)
                .ConfigureAwait(false);
            if (!stillCurrent)
                return BuildFailureJob(running, RegisteredJobDiagnosticCodes.InputRevisionMismatch, isInfeasible: false);

            // The engine's self-reported geometryValid/REVIEWED fields are draft metadata,
            // NOT independently trusted M3/M7 evidence. Each exact alternative must pass
            // a canonical verifier before any SUCCEEDED transition is proposed to M4.
            // M4 still MUST repeat head/owner/evidence checks atomically when committing.
            foreach (var alternative in result.Alternatives)
            {
                if (!await _evidenceVerifier.VerifyAsync(auth, input, alternative, cancellationToken)
                        .ConfigureAwait(false))
                    return BuildFailureJob(running, RegisteredJobDiagnosticCodes.ValidationUnavailable, isInfeasible: false);
            }

            var completedAt = MaxTimestamp(running.StartedAtUtc!.Value, AlignToMicroseconds(_clock.GetUtcNow()));
            return new GenerationJobDto
            {
                SchemaVersion = running.SchemaVersion,
                ProjectId = running.ProjectId,
                LandRevisionId = running.LandRevisionId,
                RequirementsRevisionId = running.RequirementsRevisionId,
                JobId = running.JobId,
                CorrelationId = running.CorrelationId,
                Seed = running.Seed,
                State = GenerationJobStates.Succeeded,
                Idempotency = running.Idempotency,
                InputFingerprint = running.InputFingerprint,
                CreatedAtUtc = running.CreatedAtUtc,
                StartedAtUtc = running.StartedAtUtc,
                CompletedAtUtc = completedAt,
                Result = result,
                Failure = null,
            };
        }

        var isInfeasible = result.Outcome == GenerationOutcomes.Infeasible &&
                           result.ReasonCode == RegisteredJobDiagnosticCodes.BuildableAreaInsufficient;
        var reasonCode = isInfeasible
            ? RegisteredJobDiagnosticCodes.BuildableAreaInsufficient
            : MapFailureCode(result);
        return BuildFailureJob(running, reasonCode, isInfeasible);
    }

    private GenerationJobDto BuildFailureJob(GenerationJobDto running, string reasonCode, bool isInfeasible)
    {
        var completedAt = MaxTimestamp(running.StartedAtUtc!.Value, AlignToMicroseconds(_clock.GetUtcNow()));
        return new GenerationJobDto
        {
            SchemaVersion = running.SchemaVersion,
            ProjectId = running.ProjectId,
            LandRevisionId = running.LandRevisionId,
            RequirementsRevisionId = running.RequirementsRevisionId,
            JobId = running.JobId,
            CorrelationId = running.CorrelationId,
            Seed = running.Seed,
            State = isInfeasible ? GenerationJobStates.Infeasible : GenerationJobStates.Failed,
            Idempotency = running.Idempotency,
            InputFingerprint = running.InputFingerprint,
            CreatedAtUtc = running.CreatedAtUtc,
            StartedAtUtc = running.StartedAtUtc,
            CompletedAtUtc = completedAt,
            Result = null,
            Failure = new JobFailureDto
            {
                ReasonCode = reasonCode,
                Diagnostics =
                [
                    new RegisteredDiagnosticDto
                    {
                        Code = reasonCode,
                        Severity = DiagnosticSeverities.Critical,
                        Message = GetSafeMessage(reasonCode),
                    }
                ],
            },
        };
    }

    private static string MapFailureCode(GenerationResultDto result)
    {
        if (result.ReasonCode is not null && IsSupportedFailureCode(result.ReasonCode))
            return result.ReasonCode;

        foreach (var diagnostic in result.Diagnostics)
        {
            if (IsSupportedFailureCode(diagnostic.Code))
                return diagnostic.Code;
        }

        return result.Outcome == GenerationOutcomes.Unavailable
            ? RegisteredJobDiagnosticCodes.GenerationUnavailable
            : RegisteredJobDiagnosticCodes.GenerationFailed;
    }

    private static bool IsSupportedFailureCode(string code) =>
        code != RegisteredJobDiagnosticCodes.BuildableAreaInsufficient &&
        code is RegisteredJobDiagnosticCodes.InvalidIdentifier
            or RegisteredJobDiagnosticCodes.SchemaVersionUnsupported
            or RegisteredJobDiagnosticCodes.MetricUnitsRequired
            or RegisteredJobDiagnosticCodes.CoordinateSystemUnsupported
            or RegisteredJobDiagnosticCodes.InputRevisionMismatch
            or RegisteredJobDiagnosticCodes.PolygonInvalid
            or RegisteredJobDiagnosticCodes.RoomOverlap
            or RegisteredJobDiagnosticCodes.OutsideBuildableFootprint
            or RegisteredJobDiagnosticCodes.WallTopologyInvalid
            or RegisteredJobDiagnosticCodes.OpeningWallReferenceInvalid
            or RegisteredJobDiagnosticCodes.OpeningOutsideWall
            or RegisteredJobDiagnosticCodes.OpeningCollision
            or RegisteredJobDiagnosticCodes.RoomInaccessible
            or RegisteredJobDiagnosticCodes.RoomRequirementUnmet
            or RegisteredJobDiagnosticCodes.SetbackEvidenceMissing
            or RegisteredJobDiagnosticCodes.RegulatoryEvidenceConflict
            or RegisteredJobDiagnosticCodes.RequiredAreaPolicyUnavailable
            or RegisteredJobDiagnosticCodes.ValidationEvidenceStale
            or RegisteredJobDiagnosticCodes.ValidationUnavailable
            or RegisteredJobDiagnosticCodes.GenerationUnavailable
            or RegisteredJobDiagnosticCodes.SearchExhausted
            or RegisteredJobDiagnosticCodes.InsufficientDistinctAlternatives
            or RegisteredJobDiagnosticCodes.GenerationTimeout
            or RegisteredJobDiagnosticCodes.GenerationFailed;

    private static string GetSafeMessage(string code) => code switch
    {
        RegisteredJobDiagnosticCodes.BuildableAreaInsufficient => "The available buildable area is insufficient.",
        RegisteredJobDiagnosticCodes.InsufficientDistinctAlternatives => "The search produced too few distinct alternatives.",
        RegisteredJobDiagnosticCodes.SearchExhausted => "The generation search ended without a result.",
        RegisteredJobDiagnosticCodes.GenerationUnavailable => "Plan generation is unavailable.",
        RegisteredJobDiagnosticCodes.GenerationTimeout => "Plan generation timed out.",
        RegisteredJobDiagnosticCodes.PolygonInvalid => "A polygon failed structural validation.",
        RegisteredJobDiagnosticCodes.SetbackEvidenceMissing => "Setback evidence is missing.",
        RegisteredJobDiagnosticCodes.RegulatoryEvidenceConflict => "Regulatory evidence conflicts.",
        RegisteredJobDiagnosticCodes.InputRevisionMismatch => "The input revisions do not match.",
        RegisteredJobDiagnosticCodes.ValidationEvidenceStale => "Validation evidence is stale.",
        RegisteredJobDiagnosticCodes.ValidationUnavailable => "Validation is unavailable.",
        RegisteredJobDiagnosticCodes.RoomRequirementUnmet => "A room requirement is unmet.",
        _ => "Plan generation failed.",
    };

    private static bool IsValidStartRequest(StartGenerationJobRequest request) =>
        request.ProjectId != Guid.Empty &&
        request.Seed >= 0 &&
        IdempotencyKeyPattern().IsMatch(request.IdempotencyKey ?? string.Empty) &&
        request.ExpectedLandRevisionId != Guid.Empty &&
        request.ExpectedRequirementsRevisionId != Guid.Empty;

    private static bool IsAuthorized(
        GenerationAuthorizationResult result,
        Guid projectId,
        Guid actorId,
        out GenerationAuthorizationSnapshot snapshot)
    {
        if (result is { Status: GenerationAuthorizationStatus.Authorized, Snapshot: { } value } &&
            value.ProjectId == projectId &&
            value.ActorId == actorId &&
            value.AuthorizationVersion > 0)
        {
            snapshot = value;
            return true;
        }

        snapshot = default!;
        return false;
    }

    private static DateTimeOffset AlignToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var alignedTicks = utc.Ticks - (utc.Ticks % 10);
        return new DateTimeOffset(alignedTicks, TimeSpan.Zero);
    }

    private static DateTimeOffset MaxTimestamp(DateTimeOffset first, DateTimeOffset second) =>
        second >= first ? second : first;
}
