namespace BuildMind.Infrastructure.Persistence.Records.PlanEditor;

internal enum AtomicReceiptOperation
{
    CandidateCreate = 1,
    CandidateApply = 2,
    CandidateReject = 3,
    CandidateExpire = 4,
    PlanRevisionAppend = 5,
    FinalPlanConfirmation = 6
}

internal sealed class AtomicMutationReceiptRecord
{
    public Guid ProjectId { get; init; }
    public Guid PlanId { get; init; }
    public Guid OperationId { get; init; }

    public AtomicReceiptOperation Operation { get; init; }
    public int FingerprintProfileVersion { get; init; }
    public required string Fingerprint { get; init; }

    public Guid AuthenticatedActorId { get; init; }
    public long AuthorizationVersion { get; init; }

    public Guid DurableOutcomeId { get; init; }

    public int OutcomePayloadVersion { get; init; }
    public required string OutcomePayloadJson { get; init; }

    public DateTimeOffset RecordedAtUtc { get; init; }
}
