using BuildMind.Application.Features.Reports.Abstractions;
using BuildMind.Application.Features.Reports.Services;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.M5Isolated;

// Isolated repository, not registered. The source grant is a disposable fixture, not M3 authority.
internal sealed class M5D06ReportRepository(M5WorkflowStore store, string privateDirectory, TimeProvider clock) : IReportRepository
{
    private const string Feature="report";
    private readonly IsolatedPrivateReportArtifactStore files = new(privateDirectory);
    internal sealed record Stage(Guid ArtifactId,long Length,string Hash,DateTimeOffset CreatedAtUtc)
    {
        internal ReportArtifact Metadata => new(ArtifactId,"application/pdf",Length,Hash,CreatedAtUtc);
    }
    private static Report Decode(M5WorkflowRow row)
    {
        var r=M5ReportCodec.Decode(row.Payload);
        M5WorkflowStore.Verify(row,r.Id,r.ProjectId,r.RequestedBy,r.StateVersion,M5ReportCodec.Immutable(r),M5ReportCodec.Encode(r));
        return r;
    }
    private async Task<bool> SourcesAsync(Report report,CancellationToken ct)
    {
        var s=report.InputSnapshot; var p=s.Plan; var c=store.Context;
        var grant=await store.GrantAsync(Feature,report.Id,M5Payload.Hash(M5ReportCodec.Immutable(report)),ct);
        if(grant is null||grant.ExpiryTicks<=clock.GetUtcNow().UtcTicks||grant.SourceKey!=M5WorkflowStore.Key(s.Requirements.Id)) return false;
        if (!await store.CurrentRequirementAsync(M5WorkflowStore.Key(s.Requirements.Id),ct)) return false;
        var requirement=await c.Set<RequirementRevisionRecord>().AsNoTracking().SingleOrDefaultAsync(r=>r.ProjectId==s.ProjectId && r.Id==s.Requirements.Id,ct);
        if(requirement is null) return false;
        var actual=RequirementRevisionMapper.ToDomain(requirement);
        if(actual.RevisionNumber!=s.Requirements.RevisionNumber||actual.SchemaVersion!=s.Requirements.SchemaVersion||actual.CatalogueVersion!=s.Requirements.CatalogueVersion||
           actual.CreatedAtUtc!=s.Requirements.CreatedAtUtc||RequirementRevisionMapper.SerializeContent(actual.Content)!=RequirementRevisionMapper.SerializeContent(s.Requirements.Content)) return false;
        if(!await c.Set<PlanRecord>().AsNoTracking().AnyAsync(x=>x.ProjectId==s.ProjectId && x.PlanId==p.PlanId && x.HeadRevisionId==p.RevisionId,ct)) return false;
        var row=await c.Set<PlanRevisionRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==s.ProjectId && x.PlanId==p.PlanId && x.RevisionId==p.RevisionId,ct);
        if(row is null||!row.GeometryValid||row.HasBlockingIssues) return false;
        var expected=new ReportPlanSnapshot(row.ProjectId,row.PlanId,row.RevisionId,row.VersionNumber,row.GeometrySchemaVersion,row.GeometryJson,row.GeometryHash,
            row.LandRevisionId,row.RequirementsRevisionId,row.CreatedBy,row.CreatedAtUtc,new ReportValidationSnapshot(row.ValidationId,row.ValidatorVersion,row.ValidationGeometryHash,
            row.GeometryValid,row.RequirementsMatch,row.RegulatoryEvidenceStatus,row.HasBlockingIssues,row.ValidatedAtUtc));
        return M5Payload.Encode(expected)==M5Payload.Encode(p) &&
            BuildMind.Application.Features.PlanEditor.Versioning.PlanRevisionService.ComputeGeometryHash(p.GeometryJson)==p.GeometryHash;
    }
    public Task<Report?> GetAsync(Guid projectId,Guid reportId,CancellationToken token) => store.RunAsync<Report?>(projectId,null,async ct=>
    {
        var row=await store.ReadAsync(Feature,reportId,ct); return row is null?null:Decode(row);
    },token);
    public Task<ReportWriteResult> TryCreatePendingAtomicallyAsync(Report pendingReport,ReportSourceExpectation expectedSources,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(pendingReport); ArgumentNullException.ThrowIfNull(expectedSources);
        var r=pendingReport;
        if(r.Status!=ReportStatus.Pending||r.RequestedBy!=store.Scope.ActorId||M5Payload.Encode(expectedSources)!=M5Payload.Encode(new ReportSourceExpectation(r.InputSnapshot)))
            return Task.FromResult(new ReportWriteResult(ReportWriteStatus.SourceConflict));
        var payload=M5ReportCodec.Encode(r); var hash=M5Payload.Hash(payload);
        return store.RunAsync(r.ProjectId,new ReportWriteResult(ReportWriteStatus.ReportNotFound),async ct=>
        {
            if(await store.ReadAsync(Feature,r.Id,ct) is not null) return new(ReportWriteStatus.ReportAlreadyExists);
            var grant=await store.GrantAsync(Feature,r.Id,hash,ct);
            if(grant is null||grant.ExpiryTicks<=clock.GetUtcNow().UtcTicks) return new(ReportWriteStatus.SourceUnavailable);
            if(grant.SourceKey!=M5WorkflowStore.Key(r.InputSnapshot.Requirements.Id)||!await SourcesAsync(r,ct)) return new(ReportWriteStatus.SourceConflict);
            M5WorkflowStore.One(await store.InsertAsync(Feature,r.Id,payload,hash,null,store.Scope.Version.Value,ct));
            return new(ReportWriteStatus.Created,r);
        },token);
    }
    // Reserve a stable opaque artifact identity BEFORE any filesystem operation. No automatic retry.
    internal Task<Stage?> ReserveAsync(Guid project,Guid report,ReadOnlyMemory<byte> bytes,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(bytes.Length<5||bytes.Length>ReportPrivatePdfReadVerifier.AbsoluteMaximumBytes||!bytes.Span.StartsWith("%PDF-"u8)) return Task.FromResult<Stage?>(null);
        var stage=new Stage(Guid.NewGuid(),bytes.Length,ReportArtifactIntegrity.Hash(bytes.Span),clock.GetUtcNow());
        return store.RunAsync<Stage?>(project,null,async ct=>
        {
            var row=await store.ReadAsync(Feature,report,ct);
            if(row is null||row.AuthVersion!=store.Scope.Version.Value||row.StateVersion!=1||row.Auxiliary is not null||!await SourcesAsync(Decode(row),ct)) return null;
            var auxiliary=M5Payload.Encode(stage);
            M5WorkflowStore.One(await store.Context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE m5_isolated_workflow SET auxiliary={auxiliary} WHERE feature_key={Feature} AND item_key={M5WorkflowStore.Key(report)}
                AND project_key={M5WorkflowStore.Key(project)} AND actor_key={M5WorkflowStore.Key(store.Scope.ActorId)} AND state_version=1 AND auxiliary IS NULL
                """,ct));
            return stage;
        },token);
    }
    // File I/O deliberately outside DB transaction; only the exclusive provisioned directory is allowed.
    internal async Task WriteReservedAsync(Guid project,Guid report,Stage stage,ReadOnlyMemory<byte> bytes,CancellationToken token)
    {
        var authorized=await store.RunAsync(project,false,async ct=>
        {
            var row=await store.ReadAsync(Feature,report,ct);
            return row is not null&&row.StateVersion==1&&row.AuthVersion==store.Scope.Version.Value&&row.Auxiliary==M5Payload.Encode(stage)&&await SourcesAsync(Decode(row),ct);
        },token);
        if(!authorized) throw new InvalidOperationException("Reservation not authorized.");
        if(bytes.Length!=stage.Length||bytes.Length>ReportPrivatePdfReadVerifier.AbsoluteMaximumBytes) throw new InvalidDataException("Reserved content mismatch.");
        bytes=bytes.ToArray();
        if(!ReportArtifactIntegrity.Matches(stage.Metadata,bytes.Span,ReportPrivatePdfReadVerifier.AbsoluteMaximumBytes)) throw new InvalidDataException("Reserved content mismatch.");
        var root=new DirectoryInfo(privateDirectory);
        if(!root.Exists||(root.Attributes&FileAttributes.ReparsePoint)!=0) throw new IOException("Private directory unavailable.");
        var partial=Path.Combine(root.FullName,$"{stage.ArtifactId:N}.partial"); var final=Path.Combine(root.FullName,$"{stage.ArtifactId:N}.pdf");
        await using(var stream=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,FileOptions.Asynchronous))
        { await stream.WriteAsync(bytes,token); await stream.FlushAsync(token); stream.Flush(true); }
        token.ThrowIfCancellationRequested(); File.Move(partial,final);
        if(await files.ReadVerifiedAsync(stage.Metadata,token) is null) throw new IOException("Reserved artifact integrity failed.");
        // Incomplete or ambiguous files remain for operator reconciliation; never delete an unknown artifact.
    }
    public async Task<ReportWriteResult> TryTransitionAtomicallyAsync(long expectedStateVersion,Report proposedState,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(proposedState); var r=proposedState;
        if(expectedStateVersion!=1||r.StateVersion!=2||r.RequestedBy!=store.Scope.ActorId||r.ProjectId!=store.Scope.ProjectId)
            return new(ReportWriteStatus.StateConflict);
        // No protected storage reads before authorization. First obtain authorized, exact reservation.
        var observed=await store.RunAsync<M5WorkflowRow?>(r.ProjectId,null,ct=>store.ReadAsync(Feature,r.Id,ct),token);
        if(observed is null) return new(ReportWriteStatus.ReportNotFound);
        if(observed.StateVersion!=1||observed.AuthVersion!=store.Scope.Version.Value||M5ReportCodec.Immutable(Decode(observed))!=M5ReportCodec.Immutable(r)) return new(ReportWriteStatus.StateConflict);
        if(r.Status==ReportStatus.Ready)
        {
            if(observed.Auxiliary is null||r.Artifact is null||M5Payload.Encode(M5Payload.Decode<Stage>(observed.Auxiliary).Metadata)!=M5Payload.Encode(r.Artifact)||
                await files.ReadVerifiedAsync(r.Artifact,token) is null) return new(ReportWriteStatus.StateConflict);
        }
        else if(r.Status!=ReportStatus.Failed||observed.Auxiliary is not null) return new(ReportWriteStatus.StateConflict);
        return await store.RunAsync(r.ProjectId,new ReportWriteResult(ReportWriteStatus.ReportNotFound),async ct=>
        {
            var row=await store.ReadAsync(Feature,r.Id,ct);
            if(row is null) return new(ReportWriteStatus.ReportNotFound);
            if(row.StateVersion!=1||row.AuthVersion!=store.Scope.Version.Value||row.Auxiliary!=observed.Auxiliary||M5ReportCodec.Immutable(Decode(row))!=M5ReportCodec.Immutable(r)) return new(ReportWriteStatus.StateConflict);
            if(!await SourcesAsync(r,ct)) return new(ReportWriteStatus.SourceConflict);
            var payload=M5ReportCodec.Encode(r);
            M5WorkflowStore.One(await store.UpdateAsync(Feature,r.Id,payload,M5Payload.Hash(payload),row.AuthVersion,ct));
            return new(ReportWriteStatus.Transitioned,r);
        },token);
    }
    // Explicit recovery of an existing reservation, never re-render or re-write bytes.
    internal async Task<ReportWriteResult> RecoverAsync(Guid project,Guid report,CancellationToken token)
    {
        var row=await store.RunAsync<M5WorkflowRow?>(project,null,ct=>store.ReadAsync(Feature,report,ct),token);
        if(row is null) return new(ReportWriteStatus.ReportNotFound);
        var state=Decode(row);
        if(row.StateVersion!=1||row.Auxiliary is null||row.AuthVersion!=store.Scope.Version.Value) return new(ReportWriteStatus.StateConflict);
        var stage=M5Payload.Decode<Stage>(row.Auxiliary);
        return await TryTransitionAtomicallyAsync(1,state.Complete(1,stage.Metadata,clock.GetUtcNow()),token);
    }
    // Owner-only bounded read, with fresh authorization and exact durable artifact recheck after I/O.
    internal async Task<byte[]?> ReadVerifiedAsync(Guid project,Guid report,CancellationToken token)
    {
        var before=await GetAsync(project,report,token);
        if(before?.Status!=ReportStatus.Ready||before.Artifact is null) return null;
        var bytes=await files.ReadVerifiedAsync(before.Artifact,token);
        if(bytes is null) return null;
        var after=await GetAsync(project,report,token);
        if(after is null||M5ReportCodec.Encode(after)!=M5ReportCodec.Encode(before))
        { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); return null; }
        return bytes;
    }
    // Durable read-only reconciliation of exact immutable proposal; no execution grant on replay.
    internal async Task<bool> ReconcileAsync(Report expected,CancellationToken token)
    {
        var saved=await GetAsync(expected.ProjectId,expected.Id,token);
        return saved is not null&&M5ReportCodec.Encode(saved)==M5ReportCodec.Encode(expected);
    }
}
