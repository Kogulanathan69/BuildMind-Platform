using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Reports.Abstractions;
using BuildMind.Application.Features.ArchitectRequests.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence.ArchitectRequests;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.M5Isolated;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

// These ports require real, independently trusted policy and artifact authorities.
// No default allow implementation; no external I/O inside the database transaction.
public interface IM5CanonicalReportPolicy
{
    Task<bool> AllowSourcesAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, Report report, CancellationToken ct);
    Task<bool> HasVerifiedArtifactReservationAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, Report report, CancellationToken ct);
}
public interface IM5CanonicalArchitectPolicy
{
    Task<bool> AllowCreateAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, ArchitectRequest request, CancellationToken ct);
    Task<bool> AllowWithdrawalAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, ArchitectRequest request, CancellationToken ct);
}

internal sealed class M5CanonicalWorkflowBoundary(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser user)
{
    internal async Task<T> RunAsync<T>(Guid project, T denied, Func<ProjectAuthorizationSnapshot,CancellationToken,Task<T>> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!user.IsAuthenticated || user.UserId is not { } actor || actor == Guid.Empty || user.SessionVersion is not > 0 || project == Guid.Empty) return denied;
        if (context.ChangeTracker.HasChanges() || context.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Independent clean context required.");
        context.ChangeTracker.Clear();
        var fresh = await new ProjectAuthorizationReader(context).AuthorizeOwnerAsync(project,actor,ct);
        if (fresh.Status != ProjectAuthorizationStatus.Authorized || fresh.Snapshot is not { } scope) return denied;
        return await transactions.ExecuteAsync(async token =>
        {
            if (!await M5CanonicalSecurity.LockAsync(context,user,scope,token)) return denied;
            var result = await action(scope,token);
            if (context.ChangeTracker.HasChanges()) throw new InvalidOperationException("Unexpected unpersisted workflow changes.");
            context.ChangeTracker.Clear();
            return result;
        },ct);
    }
    internal static DateTimeOffset Microseconds(DateTimeOffset value) => new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);
    internal static void VerifyPayload(string? payload,string? hash)
    {
        if (payload is null || hash is null || M5Payload.Hash(payload) != hash) throw new InvalidDataException("Missing or inconsistent canonical workflow snapshot.");
    }
}

internal sealed class M5CanonicalReportRepository(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser user,
    TimeProvider clock, IM5CanonicalReportPolicy? policy = null) : IReportRepository
{
    private readonly M5CanonicalWorkflowBoundary boundary = new(context,transactions,user);
    private static string StorageStatus(ReportStatus status) => status == ReportStatus.Ready ? "Published" : status.ToString();
    private static string? ArtifactHash(Report report)
    {
        if (report.Artifact is not { } a) return null;
        if (a.MediaType != "application/pdf" || a.ContentHash.Length != 71 || !a.ContentHash.StartsWith("sha256:",StringComparison.Ordinal) || a.ContentHash.AsSpan(7).ContainsAnyExcept("0123456789abcdef"))
            throw new InvalidDataException("Invalid report artifact metadata.");
        return a.ContentHash[7..];
    }
    private static Report Decode(M5ReportRecord row)
    {
        M5CanonicalWorkflowBoundary.VerifyPayload(row.StatePayload,row.StateSha256);
        var r=M5ReportCodec.Decode(row.StatePayload!);
        if (r.ProjectId!=row.ProjectId || r.Id!=row.ReportId || r.RequestedBy!=row.CreatedBy || r.InputSnapshot.Plan.PlanId!=row.PlanId || r.InputSnapshot.Confirmation.ConfirmationId!=row.ConfirmationId || r.StateVersion!=row.StateVersion || StorageStatus(r.Status)!=row.Status || ArtifactHash(r)!=row.ContentSha256 || r.Artifact?.ByteLength!=row.ContentLength || M5CanonicalWorkflowBoundary.Microseconds(r.RequestedAtUtc)!=row.CreatedAtUtc || (r.CompletedAtUtc is { } completed ? M5CanonicalWorkflowBoundary.Microseconds(completed) : (DateTimeOffset?)null)!=row.PublishedAtUtc)
            throw new InvalidDataException("Report snapshot/row mismatch.");
        return r;
    }
    private Task<M5ReportRecord?> FindAsync(Guid project,Guid id,Guid actor,CancellationToken ct) => context.Set<M5ReportRecord>().AsNoTracking().SingleOrDefaultAsync(r=>r.ProjectId==project&&r.ReportId==id&&r.CreatedBy==actor,ct);
    private async Task<bool> SourcesAsync(ProjectAuthorizationSnapshot scope,Report r,CancellationToken ct)
    {
        var s=r.InputSnapshot; var p=s.Plan;
        var current=await new M5ApplicableRequirementsCandidate(context).VerifyAsync(scope,s.Requirements.Id,ct);
        if(current.Status!=M5ApplicableRequirementsStatus.Current || current.Snapshot is not { } actual) return false;
        if(actual.RevisionNumber!=s.Requirements.RevisionNumber || actual.SchemaVersion!=s.Requirements.SchemaVersion || actual.CatalogueVersion!=s.Requirements.CatalogueVersion || actual.CreatedAtUtc!=s.Requirements.CreatedAtUtc || RequirementRevisionMapper.SerializeContent(actual.Content)!=RequirementRevisionMapper.SerializeContent(s.Requirements.Content)) return false;
        if(!await context.Set<LandRevisionRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==s.ProjectId&&x.Id==p.LandRevisionId,ct)) return false;
        if(!await context.Set<PlanRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==s.ProjectId&&x.PlanId==p.PlanId&&x.HeadRevisionId==p.RevisionId,ct)) return false;
        var row=await context.Set<PlanRevisionRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==s.ProjectId&&x.PlanId==p.PlanId&&x.RevisionId==p.RevisionId,ct);
        if(row is null || !row.GeometryValid || row.HasBlockingIssues) return false;
        var expected=new ReportPlanSnapshot(row.ProjectId,row.PlanId,row.RevisionId,row.VersionNumber,row.GeometrySchemaVersion,row.GeometryJson,row.GeometryHash,row.LandRevisionId,row.RequirementsRevisionId,row.CreatedBy,row.CreatedAtUtc,new ReportValidationSnapshot(row.ValidationId,row.ValidatorVersion,row.ValidationGeometryHash,row.GeometryValid,row.RequirementsMatch,row.RegulatoryEvidenceStatus,row.HasBlockingIssues,row.ValidatedAtUtc));
        if(M5Payload.Encode(expected)!=M5Payload.Encode(p)||PlanRevisionService.ComputeGeometryHash(p.GeometryJson)!=p.GeometryHash) return false;
        var f=s.Confirmation;
        var confirmation=await context.Set<FinalPlanConfirmationRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==s.ProjectId&&x.PlanId==p.PlanId&&x.ConfirmationId==f.ConfirmationId,ct);
        return confirmation is not null && confirmation.ExactRevisionId==p.RevisionId && confirmation.LandRevisionId==p.LandRevisionId && confirmation.RequirementsRevisionId==s.Requirements.Id && confirmation.GeometryHash==f.GeometryHash && confirmation.ValidationEvidenceId==f.ValidationId && confirmation.ConfirmedBy==f.ConfirmedBy && confirmation.ConfirmedAtUtc==f.ConfirmedAtUtc && confirmation.WarningAcknowledged==f.WarningAcknowledgement;
    }
    public Task<Report?> GetAsync(Guid projectId,Guid reportId,CancellationToken ct) => boundary.RunAsync<Report?>(projectId,null,async(scope,token)=>
    { var row=await FindAsync(projectId,reportId,scope.ActorId,token); return row is null?null:Decode(row); },ct);
    public Task<ReportWriteResult> TryCreatePendingAtomicallyAsync(Report pendingReport,ReportSourceExpectation expectedSources,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pendingReport); ArgumentNullException.ThrowIfNull(expectedSources); var r=pendingReport;
        if(r.Status!=ReportStatus.Pending || M5Payload.Encode(expectedSources)!=M5Payload.Encode(new ReportSourceExpectation(r.InputSnapshot))) return Task.FromResult(new ReportWriteResult(ReportWriteStatus.SourceConflict));
        return boundary.RunAsync(r.ProjectId,new ReportWriteResult(ReportWriteStatus.ReportNotFound),async(scope,token)=>
        {
            if(r.RequestedBy!=scope.ActorId) return new(ReportWriteStatus.ReportNotFound);
            if(await context.Set<M5ReportRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==r.ProjectId&&x.ReportId==r.Id,token)) return new(ReportWriteStatus.ReportAlreadyExists);
            if(policy is null) return new(ReportWriteStatus.SourceUnavailable);
            if(!await SourcesAsync(scope,r,token)) return new(ReportWriteStatus.SourceConflict);
            if(!await policy.AllowSourcesAsync(context,scope,r,token)) return new(ReportWriteStatus.SourceUnavailable);
            var payload=M5ReportCodec.Encode(r);
            context.Add(new M5ReportRecord{ProjectId=r.ProjectId,ReportId=r.Id,PlanId=r.InputSnapshot.Plan.PlanId,ConfirmationId=r.InputSnapshot.Confirmation.ConfirmationId,CreatedBy=r.RequestedBy,CreatedAtUtc=r.RequestedAtUtc,Status=StorageStatus(r.Status),StateVersion=1,StatePayload=payload,StateSha256=M5Payload.Hash(payload)});
            await context.SaveChangesAsync(token); return new(ReportWriteStatus.Created,r);
        },ct);
    }
    public Task<ReportWriteResult> TryTransitionAtomicallyAsync(long expectedStateVersion,Report proposedState,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proposedState); var r=proposedState;
        if(expectedStateVersion!=1 || r.StateVersion!=2 || r.Status==ReportStatus.Pending) return Task.FromResult(new ReportWriteResult(ReportWriteStatus.StateConflict));
        return boundary.RunAsync(r.ProjectId,new ReportWriteResult(ReportWriteStatus.ReportNotFound),async(scope,token)=>
        {
            if(r.RequestedBy!=scope.ActorId) return new(ReportWriteStatus.ReportNotFound);
            var row=await FindAsync(r.ProjectId,r.Id,scope.ActorId,token);
            if(row is null) return new(ReportWriteStatus.ReportNotFound);
            var old=Decode(row);
            if(old.Status!=ReportStatus.Pending || M5ReportCodec.Immutable(old)!=M5ReportCodec.Immutable(r) || (r.CompletedAtUtc??r.FailedAtUtc)>clock.GetUtcNow()) return new(ReportWriteStatus.StateConflict);
            if(policy is null || !await SourcesAsync(scope,r,token) || !await policy.AllowSourcesAsync(context,scope,r,token)) return new(ReportWriteStatus.SourceUnavailable);
            if(r.Status==ReportStatus.Ready && !await policy.HasVerifiedArtifactReservationAsync(context,scope,r,token)) return new(ReportWriteStatus.StateConflict);
            var payload=M5ReportCodec.Encode(r); var digest=M5Payload.Hash(payload); var hash=ArtifactHash(r); var len=r.Artifact?.ByteLength; var status=StorageStatus(r.Status);
            var n=await context.Set<M5ReportRecord>().Where(x=>x.ProjectId==r.ProjectId&&x.ReportId==r.Id&&x.CreatedBy==scope.ActorId&&x.StateVersion==1&&x.StateSha256==row.StateSha256).ExecuteUpdateAsync(set=>set.SetProperty(x=>x.StateVersion,2L).SetProperty(x=>x.Status,status).SetProperty(x=>x.StatePayload,payload).SetProperty(x=>x.StateSha256,digest).SetProperty(x=>x.ContentSha256,hash).SetProperty(x=>x.ContentLength,len).SetProperty(x=>x.PublishedAtUtc,r.CompletedAtUtc),token);
            return n==1?new(ReportWriteStatus.Transitioned,r):new(ReportWriteStatus.StateConflict);
        },ct);
    }
}

internal sealed class M5CanonicalArchitectRequestRepository(BuildMindDbContext context,TransactionRunner transactions,ICurrentUser user,TimeProvider clock,IM5CanonicalArchitectPolicy? policy=null) : IArchitectRequestRepository
{
    private readonly M5CanonicalWorkflowBoundary boundary=new(context,transactions,user);
    private static string Encode(ArchitectRequest r)=>M5Payload.Encode(IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(r));
    private static string Immutable(ArchitectRequest r)=>Encode(ArchitectRequest.CreatePending(r.Consent,r.RequestedAtUtc));
    private async Task<ArchitectRequest> DecodeAsync(M5ArchitectRequestRecord row,CancellationToken ct)
    {
        M5CanonicalWorkflowBoundary.VerifyPayload(row.StatePayload,row.StateSha256);
        var r=IsolatedArchitectRequestPersistenceSnapshotMapper.FromSnapshot(M5Payload.Decode<IsolatedArchitectRequestPersistenceSnapshot>(row.StatePayload!));
        var c=await context.Set<M5ShareConsentRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==row.ProjectId&&x.RequestId==row.RequestId,ct);
        if(c is null || r.Id!=row.RequestId || r.ProjectId!=row.ProjectId || r.RequestedBy!=row.RequestedBy || r.RecipientId!=row.RecipientId || r.StateVersion!=row.StateVersion || r.Consent.ReportId!=row.ReportId || M5CanonicalWorkflowBoundary.Microseconds(r.RequestedAtUtc)!=row.CreatedAtUtc || c.ConsentId!=r.Consent.Id || c.GrantedBy!=r.RequestedBy || c.PolicyVersion!=r.Consent.PolicyVersion || c.GrantedAtUtc!=M5CanonicalWorkflowBoundary.Microseconds(r.Consent.GrantedAtUtc) || !(JsonSerializer.Deserialize<Guid[]>(c.DocumentsJson)??Array.Empty<Guid>()).SequenceEqual(r.Consent.DocumentIds) || c.WithdrawnAtUtc!=(r.WithdrawnAtUtc is { } withdrawn?M5CanonicalWorkflowBoundary.Microseconds(withdrawn):(DateTimeOffset?)null) || c.WithdrawnBy!=(r.Status==ArchitectRequestStatus.Withdrawn?r.RequestedBy:(Guid?)null)) throw new InvalidDataException("Architect request/consent mismatch.");
        return r;
    }
    private Task<M5ArchitectRequestRecord?> FindAsync(Guid project,Guid id,Guid actor,CancellationToken ct)=>context.Set<M5ArchitectRequestRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==project&&x.RequestId==id&&x.RequestedBy==actor,ct);
    public Task<ArchitectRequest?> GetAsync(Guid projectId,Guid requestId,CancellationToken ct)=>boundary.RunAsync<ArchitectRequest?>(projectId,null,async(scope,token)=>{var row=await FindAsync(projectId,requestId,scope.ActorId,token);return row is null?null:await DecodeAsync(row,token);},ct);
    public Task<IReadOnlyList<ArchitectRequest>> ListAsync(Guid projectId,CancellationToken ct)=>boundary.RunAsync<IReadOnlyList<ArchitectRequest>>(projectId,Array.Empty<ArchitectRequest>(),async(scope,token)=>
    {
        var rows=await context.Set<M5ArchitectRequestRecord>().AsNoTracking().Where(x=>x.ProjectId==projectId&&x.RequestedBy==scope.ActorId).OrderBy(x=>x.RequestId).Take(101).ToListAsync(token);
        if(rows.Count>100) throw new InvalidDataException("Architect request list limit.");
        var results=new List<ArchitectRequest>(); foreach(var row in rows) results.Add(await DecodeAsync(row,token)); return results;
    },ct);
    public Task<ArchitectRequestWriteResult> TryCreatePendingAtomicallyAsync(ArchitectRequest pendingRequest,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pendingRequest); var r=pendingRequest;
        if(r.Status!=ArchitectRequestStatus.Pending) return Task.FromResult(new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.StateConflict));
        return boundary.RunAsync(r.ProjectId,new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.NotFound),async(scope,token)=>
        {
            if(r.RequestedBy!=scope.ActorId) return new(ArchitectRequestWriteStatus.NotFound);
            if(await context.Set<M5ArchitectRequestRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==r.ProjectId&&x.RequestId==r.Id,token)) return new(ArchitectRequestWriteStatus.AlreadyExists);
            if(policy is null) return new(ArchitectRequestWriteStatus.PolicyUnavailable);
            if(r.RecipientId==r.RequestedBy || r.Consent.PolicyVersion.Length>64 || r.RequestedAtUtc>clock.GetUtcNow()) return new(ArchitectRequestWriteStatus.NotEligible);
            if(await context.Set<M5ShareConsentRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==r.ProjectId&&x.ConsentId==r.Consent.Id,token)) return new(ArchitectRequestWriteStatus.StateConflict);
            if(r.Consent.ReportId is { } reportId && !await context.Set<M5ReportRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==r.ProjectId&&x.ReportId==reportId&&x.CreatedBy==scope.ActorId&&x.Status=="Published"&&x.StatePayload!=null,token)) return new(ArchitectRequestWriteStatus.SourceConflict);
            if(!await policy.AllowCreateAsync(context,scope,r,token)) return new(ArchitectRequestWriteStatus.NotEligible);
            var snapshot=IsolatedArchitectRequestPersistenceSnapshotMapper.ToSnapshot(r);var payload=M5Payload.Encode(snapshot);
            context.Add(new M5ArchitectRequestRecord{ProjectId=r.ProjectId,RequestId=r.Id,ReportId=r.Consent.ReportId,RequestedBy=r.RequestedBy,RecipientId=r.RecipientId,CreatedAtUtc=r.RequestedAtUtc,StateVersion=1,StatePayload=payload,StateSha256=M5Payload.Hash(payload)});
            context.Add(new M5ShareConsentRecord{ProjectId=r.ProjectId,RequestId=r.Id,ConsentId=r.Consent.Id,GrantedBy=r.RequestedBy,PolicyVersion=r.Consent.PolicyVersion,DocumentsJson=snapshot.DocumentIdsJson,GrantedAtUtc=r.Consent.GrantedAtUtc});
            await context.SaveChangesAsync(token);
            if(await new ProjectAuthorizationVersionStore(context).TryIncrementAsync(r.ProjectId,scope.Version.Value,token) is null) throw new InvalidOperationException("Consent authorization CAS failed.");
            return new(ArchitectRequestWriteStatus.Created,r);
        },ct);
    }
    public Task<ArchitectRequestWriteResult> TryWithdrawAtomicallyAsync(long expectedStateVersion,ArchitectRequest proposedState,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proposedState); var r=proposedState;
        if(expectedStateVersion!=1||r.Status!=ArchitectRequestStatus.Withdrawn||r.StateVersion!=2) return Task.FromResult(new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.StateConflict));
        return boundary.RunAsync(r.ProjectId,new ArchitectRequestWriteResult(ArchitectRequestWriteStatus.NotFound),async(scope,token)=>
        {
            if(r.RequestedBy!=scope.ActorId) return new(ArchitectRequestWriteStatus.NotFound);
            var row=await FindAsync(r.ProjectId,r.Id,scope.ActorId,token); if(row is null) return new(ArchitectRequestWriteStatus.NotFound);
            var old=await DecodeAsync(row,token);
            if(old.Status!=ArchitectRequestStatus.Pending||Immutable(old)!=Immutable(r)||r.WithdrawnAtUtc>clock.GetUtcNow()) return new(ArchitectRequestWriteStatus.StateConflict);
            if(policy is null||!await policy.AllowWithdrawalAsync(context,scope,r,token)) return new(ArchitectRequestWriteStatus.PolicyUnavailable);
            var payload=Encode(r);var digest=M5Payload.Hash(payload);
            var n=await context.Set<M5ArchitectRequestRecord>().Where(x=>x.ProjectId==r.ProjectId&&x.RequestId==r.Id&&x.RequestedBy==scope.ActorId&&x.StateVersion==1&&x.StateSha256==row.StateSha256).ExecuteUpdateAsync(set=>set.SetProperty(x=>x.StateVersion,2L).SetProperty(x=>x.StatePayload,payload).SetProperty(x=>x.StateSha256,digest),token);
            if(n!=1) return new(ArchitectRequestWriteStatus.StateConflict);
            var c=await context.Set<M5ShareConsentRecord>().Where(x=>x.ProjectId==r.ProjectId&&x.RequestId==r.Id&&x.ConsentId==r.Consent.Id&&x.WithdrawnAtUtc==null).ExecuteUpdateAsync(set=>set.SetProperty(x=>x.WithdrawnAtUtc,r.WithdrawnAtUtc).SetProperty(x=>x.WithdrawnBy,(Guid?)scope.ActorId),token);
            if(c!=1||await new ProjectAuthorizationVersionStore(context).TryIncrementAsync(r.ProjectId,scope.Version.Value,token) is null) throw new InvalidOperationException("Consent withdrawal CAS failed.");
            return new(ArchitectRequestWriteStatus.Withdrawn,r);
        },ct);
    }
}
