using BuildMind.Application.Features.ArchitectRequests.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.ArchitectRequests;

namespace BuildMind.Infrastructure.Persistence.M5Isolated;

// No real recipient delivery. Synthetic authority rows bind the exact proposal, current requirements and explicit expiry.
internal sealed class M5D07ArchitectRepository(M5WorkflowStore store,TimeProvider clock) : IArchitectRequestRepository
{
    private const string Feature="architect";
    internal sealed record GrantState(string RequirementKey,long ExpiryTicks);
    internal static string Encode(ArchitectRequest r)=>M5Payload.Encode(IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(r));
    private static string Immutable(ArchitectRequest r)=>Encode(ArchitectRequest.CreatePending(r.Consent,r.RequestedAtUtc));
    private static ArchitectRequest Decode(M5WorkflowRow row)
    {
        var r=IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(M5Payload.Decode<IsolatedArchitectRequestPersistenceSnapshot>(row.Payload));
        M5WorkflowStore.Verify(row,r.Id,r.ProjectId,r.RequestedBy,r.StateVersion,Immutable(r),Encode(r)); return r;
    }
    public Task<ArchitectRequest?> GetAsync(Guid projectId,Guid requestId,CancellationToken token)=>store.RunAsync<ArchitectRequest?>(projectId,null,async ct=>
    { var row=await store.ReadAsync(Feature,requestId,ct); return row is null?null:Decode(row); },token);
    public Task<IReadOnlyList<ArchitectRequest>> ListAsync(Guid projectId,CancellationToken token)=>store.RunAsync<IReadOnlyList<ArchitectRequest>>(projectId,Array.Empty<ArchitectRequest>(),async ct=>
    {
        var rows=await store.ListAsync(Feature,ct); if(rows.Count>100) throw new InvalidDataException("Candidate list limit.");
        return rows.Select(Decode).ToArray();
    },token);
    public Task<ArchitectRequestWriteResult> TryCreatePendingAtomicallyAsync(ArchitectRequest pendingRequest,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(pendingRequest); var r=pendingRequest;
        if(r.Status!=ArchitectRequestStatus.Pending||r.RequestedBy!=store.Scope.ActorId) return Task.FromResult(new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.NotFound));
        var payload=Encode(r); var hash=M5Payload.Hash(payload);
        return store.RunAsync(r.ProjectId,new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.NotFound),async ct=>
        {
            if(await store.ReadAsync(Feature,r.Id,ct) is not null) return new(ArchitectRequestWriteStatus.AlreadyExists);
            var grant=await store.GrantAsync(Feature,r.Id,hash,ct);
            if(grant is null) return new(ArchitectRequestWriteStatus.PolicyUnavailable);
            if(grant.ExpiryTicks<=clock.GetUtcNow().UtcTicks||r.RecipientId==r.RequestedBy) return new(ArchitectRequestWriteStatus.NotEligible);
            if(!await store.CurrentRequirementAsync(grant.SourceKey,ct)) return new(ArchitectRequestWriteStatus.SourceConflict);
            // No approved cross-feature private artifact eligibility authority in this slice.
            // Fail closed for report selections instead of equating Ready metadata with shareability.
            if(r.Consent.ReportId is not null) return new(ArchitectRequestWriteStatus.PolicyUnavailable);
            // Consent changes authority in the SAME transaction as the durable snapshot and receipt.
            var version=await store.IncrementAuthorityAsync(ct);
            M5WorkflowStore.One(await store.InsertAsync(Feature,r.Id,payload,hash,M5Payload.Encode(new GrantState(grant.SourceKey,grant.ExpiryTicks)),version,ct));
            return new(ArchitectRequestWriteStatus.Created,r);
        },token);
    }
    public Task<ArchitectRequestWriteResult> TryWithdrawAtomicallyAsync(long expectedStateVersion,ArchitectRequest proposedState,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(proposedState); var r=proposedState;
        if(expectedStateVersion!=1||r.Status!=ArchitectRequestStatus.Withdrawn||r.RequestedBy!=store.Scope.ActorId) return Task.FromResult(new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.StateConflict));
        return store.RunAsync(r.ProjectId,new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.NotFound),async ct=>
        {
            var row=await store.ReadAsync(Feature,r.Id,ct);
            if(row is null) return new(ArchitectRequestWriteStatus.NotFound);
            var old=Decode(row);
            if(old.Status!=ArchitectRequestStatus.Pending||Immutable(old)!=Immutable(r)||r.WithdrawnAtUtc>clock.GetUtcNow()) return new(ArchitectRequestWriteStatus.StateConflict);
            // Isolated conservative revoke; no delivery existed. Final G12 cutoff still not chosen.
            var version=await store.IncrementAuthorityAsync(ct); var payload=Encode(r);
            M5WorkflowStore.One(await store.UpdateAsync(Feature,r.Id,payload,M5Payload.Hash(payload),version,ct));
            return new(ArchitectRequestWriteStatus.Withdrawn,r);
        },token);
    }
    internal async Task<bool> ReconcileAsync(ArchitectRequest expected,CancellationToken token)
    {
        var saved=await GetAsync(expected.ProjectId,expected.Id,token);
        return saved is not null&&Encode(saved)==Encode(expected);
    }
    // Owner-side diagnostic only. This does NOT authorize a recipient or disclose project data to them.
    // G12 remains blocked; actual recipient read/delivery is deliberately absent.
    internal Task<bool> IsSelectionCurrentAsync(Guid project,Guid request,Guid recipient,Guid item,bool report,CancellationToken token)=>
        store.RunAsync(project,false,async ct=>
        {
            if(!store.SyntheticAuthorityEnabled) return false;
            var row=await store.ReadAsync(Feature,request,ct);
            if(row is null||row.StateVersion!=1||row.AuthVersion!=store.Scope.Version.Value||row.Auxiliary is null) return false;
            var r=Decode(row); var grant=M5Payload.Decode<GrantState>(row.Auxiliary);
            return grant.ExpiryTicks>clock.GetUtcNow().UtcTicks && await store.CurrentRequirementAsync(grant.RequirementKey,ct) &&
                BuildMind.Application.Features.ArchitectRequests.Services.ArchitectConsentSelection.Includes(r,project,recipient,item,report);
        },token);
}
