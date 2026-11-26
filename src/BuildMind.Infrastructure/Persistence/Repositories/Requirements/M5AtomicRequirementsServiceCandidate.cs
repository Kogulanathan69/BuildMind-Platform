using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Application.Features.Requirements.Services;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

// Reusable isolated candidate: no canonical EF receipt schema or product DI registration.
// The catalogue provider must be approved separately. Server-generated operation identity is NOT client retry idempotency.
// Reads lock project authority before feature data; writes recheck the same scope inside the existing C01 transaction.
internal sealed class M5AtomicRequirementsServiceCandidate(BuildMindDbContext c, ICurrentUser user, TransactionRunner transactions, IRequirementCatalogueProvider catalogues, TimeProvider clock) : IRequirementsApplicationService, IRequirementsSectionApplicationService
{
    private async Task<(ProjectAuthorizationSnapshot? Scope,RequirementRevisionDto? Current)> Read(Guid project,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!user.IsAuthenticated || user.UserId is not {} actor || actor==Guid.Empty || user.GetRequiredUserId()!=actor)return (null,null);
        var auth=await new ProjectAuthorizationReader(c).AuthorizeOwnerAsync(project,actor,ct);
        if(auth.Snapshot is not {} scope || scope.ProjectId!=project || scope.ActorId!=actor || !scope.Version.IsValid)return (null,null);
        return await transactions.ExecuteAsync<(ProjectAuthorizationSnapshot?,RequirementRevisionDto?)>(async token=>{
            if(!await new ProjectMutationAuthorization(c).LockAndCheckAsync(project,scope.ActorId,scope.Version.Value,token))return (null,null);
            var head=await c.Set<RequirementHeadRecord>().AsNoTracking().SingleOrDefaultAsync(x=>x.ProjectId==project,token);
            if(head is null)return (scope,null);
            var row=await c.Set<RequirementRevisionRecord>().AsNoTracking().SingleAsync(x=>x.ProjectId==project&&x.Id==head.CurrentRevisionId,token);
            return (scope,new RequirementRevisionDto(RequirementRevisionMapper.ToDomain(row)));
        },ct);
    }
    public async Task<RequirementsOperationResult> GetAsync(Guid projectId,CancellationToken ct)
    { var (scope,current)=await Read(projectId,ct);return scope is null?new(RequirementsOperationStatus.NotFound):current is null?new(RequirementsOperationStatus.NoSavedRevision):new(RequirementsOperationStatus.Success,current); }
    public Task<RequirementsOperationResult> SaveAsync(Guid projectId,SaveRequirementsRequest? request,CancellationToken ct)=>Save(projectId,_=>request,ct);
    public Task<RequirementsOperationResult> SaveDesignMethodAsync(Guid p,SaveDesignMethodRequest r,CancellationToken ct)=>Save(p,x=>x is null?null:M5C01IsolatedSectionComposer.DesignMethod(x,r),ct);
    public Task<RequirementsOperationResult> SaveSpacesAsync(Guid p,SaveAdditionalSpacesRequest r,CancellationToken ct)=>Save(p,x=>x is null?null:M5C01IsolatedSectionComposer.Spaces(x,r),ct);
    public Task<RequirementsOperationResult> SaveRelationshipsAsync(Guid p,SaveRoomRelationshipsRequest r,CancellationToken ct)=>Save(p,x=>x is null?null:M5C01IsolatedSectionComposer.Relationships(x,r),ct);
    private async Task<RequirementsOperationResult> Save(Guid project,Func<RequirementRevisionDto?,SaveRequirementsRequest?> compose,CancellationToken ct)
    {
        var (scope,current)=await Read(project,ct); if(scope is null)return new(RequirementsOperationStatus.NotFound);
        SaveRequirementsRequest? req;try{req=compose(current);}catch(M5C01StaleSectionException){return new(RequirementsOperationStatus.RevisionConflict);}
        if(req is null||req.ExpectedRevisionId!=current?.RevisionId)return new(RequirementsOperationStatus.RevisionConflict);
        var catalogue=await catalogues.GetForProjectAsync(project,ct);
        ct.ThrowIfCancellationRequested();
        var validation=RequirementContractValidator.Validate(req,catalogue);
        if(validation.Status==RequirementValidationStatus.PolicyUnavailable)return new(RequirementsOperationStatus.DependencyUnavailable);
        var conflicts=validation.Issues.Where(item=>item.Code=="CATALOGUE_VERSION_MISMATCH").ToArray();
        if(conflicts.Length>0)return new(RequirementsOperationStatus.CatalogueConflict,issues:conflicts);
        if(validation.Status!=RequirementValidationStatus.Valid)return new(RequirementsOperationStatus.ValidationFailed,issues:validation.Issues);
        var proposed=validation.CreateRevision(Guid.NewGuid(),project,checked((current?.RevisionNumber??0)+1),clock.GetUtcNow());
        // New server operation per HTTP request. No claim of client-retry idempotency.
        var command=new M5C01PreparedCommand(scope,Guid.NewGuid(),req.ExpectedRevisionId,proposed);
        var outcome=await new M5C01IsolatedM4Adapter(new M5C01IsolatedMySqlAtomicPort(c,transactions,user)).ExecuteOnceAsync(command,ct);
        return outcome.Kind switch{
            M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay when outcome.SavedRevisionId==proposed.Id=>new(RequirementsOperationStatus.Success,new RequirementRevisionDto(proposed)),
            M5C01OutcomeKind.AccessDenied or M5C01OutcomeKind.AuthorizationChanged or M5C01OutcomeKind.ProjectNotFound=>new(RequirementsOperationStatus.NotFound),
            M5C01OutcomeKind.RequirementRevisionConflict=>new(RequirementsOperationStatus.RevisionConflict),
            M5C01OutcomeKind.DependencyTimeout=>new(RequirementsOperationStatus.DependencyTimeout),
            M5C01OutcomeKind.DependencyUnavailable=>new(RequirementsOperationStatus.DependencyUnavailable),
            _=>new(RequirementsOperationStatus.InvalidDependencyResponse)};
    }
}
