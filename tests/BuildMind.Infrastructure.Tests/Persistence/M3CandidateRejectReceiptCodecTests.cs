using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3CandidateRejectReceiptCodecTests
{
    private static readonly Guid Project = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Plan = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid Candidate = Guid.Parse("10000000-0000-4000-8000-000000000003");
    private static readonly Guid Actor = Guid.Parse("10000000-0000-4000-8000-000000000004");
    private static readonly Guid Validation = Guid.Parse("10000000-0000-4000-8000-000000000005");
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public void Exact_receipt_round_trips_bound_rejected_outcome()
    {
        var request = Request();
        var receipt = M3CandidateRejectReceiptCodec.Create(
            request, Payload(), Timestamp());

        var result = M3CandidateRejectReceiptCodec.Read(receipt, request);

        Assert.Equal(Candidate, result.CandidateId);
        Assert.Equal(Project, result.ProjectId);
        Assert.Equal(Plan, result.PlanId);
        Assert.Equal(CandidatePreviewStatus.Rejected, result.State);
        Assert.Equal(Hash, result.GeometryHash);
        Assert.Equal(Validation, result.ValidationEvidenceId);
    }

    [Fact]
    public void Duplicate_payload_property_is_rejected()
    {
        var request = Request();
        var receipt = M3CandidateRejectReceiptCodec.Create(
            request, Payload(), Timestamp());
        var malformed = Copy(
            receipt,
            receipt.OutcomePayloadJson[..^1] + ",\"version\":1}");

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRejectReceiptCodec.Read(malformed, request));
    }

    [Fact]
    public void Unknown_payload_property_is_rejected()
    {
        var request = Request();
        var receipt = M3CandidateRejectReceiptCodec.Create(
            request, Payload(), Timestamp());
        var malformed = Copy(
            receipt,
            receipt.OutcomePayloadJson[..^1] + ",\"unexpected\":true}");

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRejectReceiptCodec.Read(malformed, request));
    }

    [Fact]
    public void Unsupported_payload_version_is_rejected()
    {
        var request = Request();
        var receipt = M3CandidateRejectReceiptCodec.Create(
            request, Payload(), Timestamp());
        var malformed = Clone(receipt, payloadVersion: 2);

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRejectReceiptCodec.Read(malformed, request));
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("authorization")]
    [InlineData("fingerprint")]
    [InlineData("candidate")]
    public void Exact_identity_and_outcome_bindings_are_required(string field)
    {
        var request = Request();
        var receipt = M3CandidateRejectReceiptCodec.Create(
            request, Payload(), Timestamp());
        var changed = field switch
        {
            "actor" => Clone(receipt, actor: Guid.NewGuid()),
            "authorization" => Clone(receipt, authorizationVersion: 2),
            "fingerprint" => Clone(receipt, fingerprint: Hash),
            _ => Clone(receipt, durableOutcomeId: Guid.NewGuid()),
        };

        Assert.Throws<InvalidDataException>(() =>
            M3CandidateRejectReceiptCodec.Read(changed, request));
    }

    private static CandidateRejectMutationRequest Request()
    {
        var version = new AuthorizationVersion(1);
        var scope = AtomicMutationScope.Create(
            Project, Plan, Candidate,
            ProvisionalMutationOperation.CandidateReject,
            Actor, version);
        var input = new CandidateRejectFingerprintInput(
            new MutationFingerprintScope(Project, Plan, Candidate, Actor, version),
            Candidate);
        var fingerprint = MutationFingerprintProfileV1.Compute(input);
        return CandidateRejectMutationRequest.Create(
            scope,
            new AuthorizationBinding(Project, Actor, version),
            new MutationIdentity(
                Candidate,
                ProvisionalMutationOperation.CandidateReject,
                MutationFingerprintProfileV1.ProfileNumber,
                fingerprint),
            Candidate);
    }

    private static AtomicCandidatePayload Payload() =>
        AtomicCandidatePayload.Create(
            Candidate, Project, Plan, CandidatePreviewStatus.Rejected, Hash, Validation);

    private static DateTimeOffset Timestamp() =>
        new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);

    private static AtomicMutationReceiptRecord Copy(
        AtomicMutationReceiptRecord source,
        string payload) => Clone(source, outcomePayloadJson: payload);

    private static AtomicMutationReceiptRecord Clone(
        AtomicMutationReceiptRecord source,
        Guid? actor = null,
        long? authorizationVersion = null,
        string? fingerprint = null,
        Guid? durableOutcomeId = null,
        int? payloadVersion = null,
        string? outcomePayloadJson = null) => new()
        {
            ProjectId = source.ProjectId,
            PlanId = source.PlanId,
            OperationId = source.OperationId,
            Operation = source.Operation,
            FingerprintProfileVersion = source.FingerprintProfileVersion,
            Fingerprint = fingerprint ?? source.Fingerprint,
            AuthenticatedActorId = actor ?? source.AuthenticatedActorId,
            AuthorizationVersion = authorizationVersion ?? source.AuthorizationVersion,
            DurableOutcomeId = durableOutcomeId ?? source.DurableOutcomeId,
            OutcomePayloadVersion = payloadVersion ?? source.OutcomePayloadVersion,
            OutcomePayloadJson = outcomePayloadJson ?? source.OutcomePayloadJson,
            RecordedAtUtc = source.RecordedAtUtc,
        };
}
