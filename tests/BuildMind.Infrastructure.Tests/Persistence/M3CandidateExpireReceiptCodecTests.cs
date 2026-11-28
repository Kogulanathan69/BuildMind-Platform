using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3CandidateExpireReceiptCodecTests
{
    private static readonly Guid Project = Guid.Parse("20000000-0000-4000-8000-000000000001");
    private static readonly Guid Plan = Guid.Parse("20000000-0000-4000-8000-000000000002");
    private static readonly Guid Candidate = Guid.Parse("20000000-0000-4000-8000-000000000003");
    private static readonly Guid Actor = Guid.Parse("20000000-0000-4000-8000-000000000004");
    private static readonly Guid Validation = Guid.Parse("20000000-0000-4000-8000-000000000005");
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly DateTimeOffset Expiry = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Exact_receipt_round_trips_bound_expired_outcome()
    {
        var request = Request();
        var receipt = M3CandidateExpireReceiptCodec.Create(request, Payload(), Expiry.AddSeconds(1));
        var result = M3CandidateExpireReceiptCodec.Read(receipt, request);
        Assert.Equal((Candidate, Project, Plan, CandidatePreviewStatus.Expired),
            (result.CandidateId, result.ProjectId, result.PlanId, result.State));
        Assert.Equal(Hash, result.GeometryHash);
        Assert.Equal(Validation, result.ValidationEvidenceId);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("version")]
    [InlineData("operation")]
    public void Malformed_or_inconsistent_payload_fails_closed(string change)
    {
        var request = Request();
        var source = M3CandidateExpireReceiptCodec.Create(request, Payload(), Expiry.AddSeconds(1));
        var json = change switch
        {
            "duplicate" => source.OutcomePayloadJson[..^1] + ",\"version\":1}",
            "unknown" => source.OutcomePayloadJson[..^1] + ",\"unexpected\":true}",
            "operation" => source.OutcomePayloadJson.Replace("CandidateExpire", "CandidateReject"),
            _ => source.OutcomePayloadJson,
        };
        var receipt = Clone(source, change == "version" ? 2 : null, json);
        Assert.Throws<InvalidDataException>(() => M3CandidateExpireReceiptCodec.Read(receipt, request));
    }

    private static CandidateExpireMutationRequest Request()
    {
        var version = new AuthorizationVersion(1);
        var scope = AtomicMutationScope.Create(Project, Plan, Candidate,
            ProvisionalMutationOperation.CandidateExpire, Actor, version);
        var input = new CandidateExpireFingerprintInput(
            new MutationFingerprintScope(Project, Plan, Candidate, Actor, version), Candidate, Expiry);
        return CandidateExpireMutationRequest.Create(scope,
            new AuthorizationBinding(Project, Actor, version),
            new MutationIdentity(Candidate, scope.Operation, MutationFingerprintProfileV1.ProfileNumber,
                MutationFingerprintProfileV1.Compute(input)), Candidate, Expiry);
    }

    private static AtomicCandidatePayload Payload() => AtomicCandidatePayload.Create(
        Candidate, Project, Plan, CandidatePreviewStatus.Expired, Hash, Validation);

    private static AtomicMutationReceiptRecord Clone(AtomicMutationReceiptRecord source,
        int? payloadVersion, string json) => new()
        {
            ProjectId = source.ProjectId, PlanId = source.PlanId, OperationId = source.OperationId,
            Operation = source.Operation, FingerprintProfileVersion = source.FingerprintProfileVersion,
            Fingerprint = source.Fingerprint, AuthenticatedActorId = source.AuthenticatedActorId,
            AuthorizationVersion = source.AuthorizationVersion, DurableOutcomeId = source.DurableOutcomeId,
            OutcomePayloadVersion = payloadVersion ?? source.OutcomePayloadVersion,
            OutcomePayloadJson = json, RecordedAtUtc = source.RecordedAtUtc,
        };
}
