using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;

namespace BuildMind.Workflow.Tests;

public sealed class M5CrossMemberReadinessCandidateTests
{
    private static readonly Guid Project = Guid.NewGuid(), Actor = Guid.NewGuid(), Land = Guid.NewGuid(), Revision = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026,11,25,0,0,0,TimeSpan.Zero);
    private static readonly RegulatoryConstraintKind[] Kinds = [RegulatoryConstraintKind.FrontSetbackMin];
    private static RequirementReadinessContext Context() => new(Project, Actor, Land,
        new RequirementRevision(Revision, Project, 1, "test-schema", GenerationSchemas.RoomCatalogue,
            new RequirementContent(1,[new RoomCount("bedroom",1)], designMethod:"test-method"), Now),
        new RequirementCatalogue(GenerationSchemas.RoomCatalogue,"test-schema",new(1,2),[new("bedroom",new(1,3),true)],[],[],["test-method"],true),true);
    private static CoordinatePointDto P(double x,double y) => new(){X=x,Y=y};
    private static GenerationInputDto Input(Guid? project=null, Guid? land=null, Guid? req=null, string? catalogue=null, int seed=1) => new()
    {
        ProjectId=project??Project, LandRevisionId=land??Land, RequirementsRevisionId=req??Revision,
        SchemaVersion=GenerationSchemas.Input, Seed=seed,
        Land=new(){SchemaVersion=FeasibilitySchemas.MetricLand, CoordinateSystem=new(){Type="localCartesian",Unit="m",Origin=P(0,0),XDirection="right",YDirection="up"},
            Boundary=new(){Exterior=[P(0,0),P(10,0),P(10,10),P(0,10),P(0,0)]}},
        RoomProgram=new(){Level=0,CatalogueVersion=catalogue??GenerationSchemas.RoomCatalogue,Rooms=[new(){SlotId=Guid.NewGuid(),RoomType="bedroom",Dimensions=new(){MinWidthM=3,MinDepthM=3}}]},
        AdjacencyPreferences=[], RegulatoryEvidence=new(){Status="MISSING",RuleSetVersion=null,Constraints=[],Gaps=[new(){Code="TEST_MISSING"}]}
    };
    private static RegulatoryConstraintPack Pack(Guid? land=null, bool complete=true) => new("test-pack","test-table","test-digest","test-registry","test-digest",true,"test-jurisdiction",
        new(Project,1,land??Land,Revision),[new(RegulatoryConstraintKind.FrontSetbackMin,ConstraintKindStatus.Verified,[])],complete,[]);
    private static Task<IReadOnlyList<string>> Check(RequirementReadinessContext? c, GenerationInputDto? input, RegulatoryConstraintPack? pack=null, long version=1, CancellationToken token=default)
        => M5CrossMemberReadinessCandidate.InspectGenerationAsync(Project,Actor,version,c,input,pack,Kinds,TimeProvider.System,token);

    [Theory]
    [InlineData("missing-context","READINESS_CONTEXT_UNAVAILABLE")]
    [InlineData("wrong-owner","READINESS_CONTEXT_UNAVAILABLE")]
    [InlineData("missing-land","CONFIRMED_LAND_REQUIRED")]
    [InlineData("missing-policy","READINESS_POLICY_UNAVAILABLE")]
    [InlineData("missing-input","M6_INPUT_UNAVAILABLE")]
    [InlineData("foreign-project","M6_PROJECT_MISMATCH")]
    [InlineData("stale-land","M2_LAND_REVISION_MISMATCH")]
    [InlineData("stale-requirements","M5_REQUIREMENTS_REVISION_MISMATCH")]
    [InlineData("invalid-m6","M6_INPUT_INVALID")]
    [InlineData("catalogue-mismatch","M6_CATALOGUE_MISMATCH")]
    [InlineData("synthetic-catalogue","M6_SYNTHETIC_CATALOGUE_BLOCKED")]
    [InlineData("missing-m7","M7_EVIDENCE_NOT_REVIEWED")]
    [InlineData("synthetic-m7","M7_EVIDENCE_NOT_REVIEWED")]
    [InlineData("stale-m7","M7_REVISION_BINDING_MISMATCH")]
    [InlineData("incomplete-m7","M7_PACK_INCOMPLETE")]
    [InlineData("evidence-mismatch","M6_M7_EVIDENCE_MISMATCH")]
    [InlineData("invalid-project-version","PROJECT_REVISION_INVALID")]
    [InlineData("no-dispatch","AUTHORITATIVE_GENERATION_DISPATCH_NOT_IMPLEMENTED")]
    public async Task Generation_diagnostics(string scenario,string expected)
    {
        RequirementReadinessContext? c=Context(); GenerationInputDto? i=Input(); RegulatoryConstraintPack? p=null; long v=1;
        switch(scenario)
        {
            case "missing-context": c=null;break;
            case "wrong-owner": c=c with{AuthenticatedUserId=Guid.NewGuid()};break;
            case "missing-land": c=c with{ConfirmedLandRevisionId=null};break;
            case "missing-policy": c=c with{Catalogue=null};break;
            case "missing-input": i=null;break;
            case "foreign-project": i=Input(project:Guid.NewGuid());break;
            case "stale-land": i=Input(land:Guid.NewGuid());break;
            case "stale-requirements": i=Input(req:Guid.NewGuid());break;
            case "invalid-m6": i=Input(seed:-1);break;
            case "catalogue-mismatch": i=Input(catalogue:"other");break;
            case "synthetic-m7": case "evidence-mismatch": p=Pack();break;
            case "stale-m7": p=Pack(Guid.NewGuid());break;
            case "incomplete-m7": p=Pack(complete:false);break;
            case "invalid-project-version": v=0;break;
        }
        Assert.Contains(expected,await Check(c,i,p,v));
    }
    [Fact] public async Task Cancellation_propagates()
    {
        using var cts=new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Check(Context(),Input(),token:cts.Token));
    }
    [Theory]
    [InlineData("missing","M3_CONFIRMATION_UNAVAILABLE")]
    [InlineData("missing-input","M2_M5_CURRENT_INPUTS_UNAVAILABLE")]
    [InlineData("wrong-project","M3_CONFIRMATION_BINDING_MISMATCH")]
    [InlineData("old-plan","M3_CONFIRMATION_BINDING_MISMATCH")]
    [InlineData("old-land","M3_STALE_INPUTS")]
    [InlineData("old-requirements","M3_STALE_INPUTS")]
    [InlineData("hash","M3_M6_VALIDATION_BINDING_MISMATCH")]
    [InlineData("validation-id","M3_M6_VALIDATION_BINDING_MISMATCH")]
    [InlineData("blocking","M6_BLOCKING_VALIDATION")]
    [InlineData("no-release","AUTHORITATIVE_REPORT_ACCEPTANCE_NOT_IMPLEMENTED")]
    public void Report_binding_diagnostics(string scenario,string expected)
    {
        var plan=Guid.NewGuid();var rev=Guid.NewGuid();var validation=Guid.NewGuid();var hash=new string('a',64);
        ApplicableInputRevisions? inputs=new(Land,Revision);
        var evidence=new PlanValidationReferenceDto{ValidationId=validation,ValidatorVersion="test",GeometryHash=hash,GeometryValid=true,RequirementsMatch=true,RegulatoryEvidenceStatus="REVIEWED",HasBlockingIssues=scenario=="blocking",ValidatedAtUtc=Now};
        var current=new PlanRevisionSnapshot(rev,plan,Project,null,1,"test","{}",hash,Land,Revision,evidence,null,Actor,Now,null);
        PlanConfirmationSnapshot? confirmation=new(Guid.NewGuid(),Project,plan,rev,hash,validation,Actor,Now,false);
        switch(scenario)
        {
            case "missing": confirmation=null;break;
            case "missing-input": inputs=null;break;
            case "wrong-project": confirmation=confirmation with{ProjectId=Guid.NewGuid()};break;
            case "old-plan": confirmation=confirmation with{ConfirmedRevisionId=Guid.NewGuid()};break;
            case "old-land": inputs=new(Guid.NewGuid(),Revision);break;
            case "old-requirements": inputs=new(Land,Guid.NewGuid());break;
            case "hash": confirmation=confirmation with{GeometryHash=new string('b',64)};break;
            case "validation-id": confirmation=confirmation with{ValidationId=Guid.NewGuid()};break;
        }
        Assert.Contains(expected,M5CrossMemberReadinessCandidate.InspectReportBinding(Project,inputs,current,confirmation));
    }
}
