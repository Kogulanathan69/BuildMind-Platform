using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.ArchitectRequests;

namespace BuildMind.Reports.Tests.Contracts;

public sealed class IsolatedArchitectRequestPersistenceSnapshotMapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private static ArchitectRequest Pending(Guid? report = null, Guid[]? documents = null,
        string policy = "provisional-test-v1")
    {
        var consent = new ShareConsent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), report, documents ?? [Guid.NewGuid()],
            policy, Now, true);
        return ArchitectRequest.CreatePending(consent, Now);
    }

    private static IsolatedArchitectRequestPersistenceSnapshot Snapshot() =>
        IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(Pending(report: Guid.NewGuid()));

    [Fact]
    public void PendingRequestRoundTripPreservesExactFields()
    {
        var request = Pending(report: Guid.NewGuid(), documents: [Guid.NewGuid(), Guid.NewGuid()]);
        var row = IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(request);
        var restored = IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row);
        Assert.Equal(request.Id, restored.Id);
        Assert.Equal(request.Consent.Id, restored.Consent.Id);
        Assert.Equal(request.ProjectId, restored.ProjectId);
        Assert.Equal(request.RequestedBy, restored.RequestedBy);
        Assert.Equal(request.RecipientId, restored.RecipientId);
        Assert.Equal(request.Consent.ReportId, restored.Consent.ReportId);
        Assert.Equal(request.Consent.DocumentIds, restored.Consent.DocumentIds);
        Assert.Equal(request.Consent.PolicyVersion, restored.Consent.PolicyVersion);
        Assert.Equal(request.RequestedAtUtc, restored.RequestedAtUtc);
        Assert.Equal(request.Consent.GrantedAtUtc, restored.Consent.GrantedAtUtc);
        Assert.Equal(ArchitectRequestStatus.Pending, restored.Status);
        Assert.Equal(1L, restored.StateVersion);
        Assert.Null(restored.WithdrawnAtUtc);
    }

    [Fact]
    public void WithdrawnRequestRoundTripPreservesTerminalState()
    {
        var pending = Pending();
        var original = pending.ProposeWithdrawal(1, Now.AddMinutes(1));
        var restored = IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(
            IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(original));
        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(ArchitectRequestStatus.Withdrawn, restored.Status);
        Assert.Equal(2L, restored.StateVersion);
        Assert.Equal(Now.AddMinutes(1), restored.WithdrawnAtUtc);
        Assert.Equal(original.Consent.DocumentIds, restored.Consent.DocumentIds);
    }

    [Fact]
    public void ReportOnlySelectionRoundTrips()
    {
        var original = Pending(Guid.NewGuid(), []);
        var restored = IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(
            IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(original));
        Assert.Empty(restored.Consent.DocumentIds);
        Assert.Equal(original.Consent.ReportId, restored.Consent.ReportId);
    }

    [Fact]
    public void DocumentOnlySelectionRoundTrips()
    {
        var original = Pending(report: null, documents: [Guid.NewGuid()]);
        var restored = IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(
            IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(original));
        Assert.Null(restored.Consent.ReportId);
        Assert.Single(restored.Consent.DocumentIds);
    }

    [Fact]
    public void ExcessiveDocumentsAreRejectedBeforePersistence()
    {
        var docs = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray();
        var original = Pending(documents: docs);
        Assert.Throws<ArgumentException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(original));
    }

    [Fact]
    public void CorruptedJsonFailsClosed()
    {
        var row = Snapshot() with { DocumentIdsJson = "[not-json]" };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }

    [Fact]
    public void DuplicateDocumentIdsFailClosed()
    {
        var id = Guid.NewGuid();
        var row = Snapshot() with { DocumentIdsJson = $"[\"{id}\",\"{id}\"]" };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }

    [Fact]
    public void MissingExplicitSelectionFailsClosed()
    {
        var row = Snapshot() with { ReportId = null, DocumentIdsJson = "[]" };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }

    [Fact]
    public void UnknownStatusFailsClosed()
    {
        var row = Snapshot() with { Status = (ArchitectRequestStatus)99 };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }

    [Fact]
    public void InvalidLifecycleVersionFailsClosed()
    {
        var row = Snapshot() with { StateVersion = 9 };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }

    [Fact]
    public void NonUtcPersistedTimestampFailsClosed()
    {
        var row = Snapshot() with { ConsentedAtUtc = Now.ToOffset(TimeSpan.FromHours(2)) };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }

    [Fact]
    public void OversizedPolicyFailsClosedInBothDirections()
    {
        var policy = new string('x', 129);
        var original = Pending(policy: policy);
        Assert.Throws<ArgumentException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(original));
        var row = Snapshot() with { PolicyVersion = policy };
        Assert.Throws<InvalidDataException>(() =>
            IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(row));
    }
}
