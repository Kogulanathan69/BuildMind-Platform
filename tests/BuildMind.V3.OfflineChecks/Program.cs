using System.Text;
using System.Text.Json;
using BuildMind.Application.Features.V3;

var checks = new List<(string Name, Func<Task> Run)>();
var failures = 0;
var owner = Guid.NewGuid();
var other = Guid.NewGuid();
var project = Guid.NewGuid();
var plan = Guid.NewGuid();
var job = Guid.NewGuid();

const string GEO_BEFORE = """
{"planId":"p","revision":1,"floors":[{"level":0,"spaces":[
  {"id":"a","name":"Living room","type":"livingRoom","category":"ROOM","polygonAreaM2":20.16,
   "polygon":[{"x":0,"y":0},{"x":4.2,"y":0},{"x":4.2,"y":4.8},{"x":0,"y":4.8}]},
  {"id":"b","name":"Kitchen","type":"kitchen","category":"ROOM","polygonAreaM2":14.88,
   "polygon":[{"x":4.2,"y":0},{"x":7.3,"y":0},{"x":7.3,"y":4.8},{"x":4.2,"y":4.8}]},
  {"id":"c","name":"Hallway","type":"hallway","category":"CIRCULATION","polygonAreaM2":8.0,
   "polygon":[{"x":0,"y":4.8},{"x":4.2,"y":4.8},{"x":4.2,"y":6.7},{"x":0,"y":6.7}]}],
 "openings":[{"id":"d1","kind":"door","typeMark":"D1","widthM":0.9,"offsetM":0.2}]}],"stairs":[]}
""";
const string GEO_AFTER = """
{"planId":"p","revision":2,"floors":[{"level":0,"spaces":[
  {"id":"a","name":"Living room","type":"livingRoom","category":"ROOM","polygonAreaM2":20.16,
   "polygon":[{"x":0,"y":0},{"x":4.2,"y":0},{"x":4.2,"y":4.8},{"x":0,"y":4.8}]},
  {"id":"b","name":"Kitchen","type":"kitchen","category":"ROOM","polygonAreaM2":16.38,
   "polygon":[{"x":4.2,"y":0},{"x":7.6,"y":0},{"x":7.6,"y":4.8},{"x":4.2,"y":4.8}]},
  {"id":"c","name":"Hallway","type":"hallway","category":"CIRCULATION","polygonAreaM2":8.0,
   "polygon":[{"x":0,"y":4.8},{"x":4.2,"y":4.8},{"x":4.2,"y":6.7},{"x":0,"y":6.7}]}],
 "openings":[{"id":"d1","kind":"door","typeMark":"D1","widthM":0.9,"offsetM":0.2}]}],"stairs":[]}
""";

// Two generated alternatives plus one malformed entry, as the stored V3 block holds them.
const string ALTERNATIVES = """
{"alternatives":[
 {"alternativeId":"alt-1","planId":"9f1c0a3e-0000-4000-8000-000000000001","strategy":"l-shaped-wings","footprint":"L_SHAPED",
  "quality":{"total":0.72},"slotValidation":{"passed":true},"regulationValidation":{"overall":"REVIEW_REQUIRED"},
  "geometryV3":{"areas":{"grossFloorAreaM2":180.0,"netUsableM2":150.0,"circulationM2":18.0},
   "siteElements":[{"kind":"PARKING_BAY"},{"kind":"DRIVEWAY"}],
   "floors":[{"spaces":[{"category":"ROOM"},{"category":"ROOM"},{"category":"CORRIDOR"}]},{"spaces":[{"category":"ROOM"}]}]}},
 {"alternativeId":"alt-2","planId":"9f1c0a3e-0000-4000-8000-000000000002","strategy":"courtyard-house","footprint":"COURTYARD",
  "quality":{"total":0.64},"slotValidation":{"passed":false},"warnings":["COURTYARD_NARROW"],
  "geometryV3":{"areas":{"grossFloorAreaM2":140.0,"netUsableM2":112.0,"circulationM2":21.0},
   "floors":[{"spaces":[{"category":"ROOM"}]}]}},
 {"alternativeId":"alt-rejected","strategy":"u-shaped-court"}]}
""";

JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
IReadOnlyList<JsonElement> Ops(params string[] ops) => ops.Select(J).ToList();
const string H1 = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
const string H2 = "sha256:2222222222222222222222222222222222222222222222222222222222222222";

(V3PlanEditingService Svc, Revisions Rev, FakeCompute Py, Proposals Prop) Editing()
{
    var rev = new Revisions();
    rev.Items.Add(new V3PlanRevision(Guid.NewGuid(), owner, project, plan, 1, H1, null, "{\"g\":1}", "GENERATED", null, DateTime.UtcNow));
    var py = new FakeCompute();
    var prop = new Proposals();
    return (new V3PlanEditingService(rev, py, prop, TimeProvider.System), rev, py, prop);
}

checks.Add(("accepted edit appends revision 2 with parent hash", async () =>
{
    var (svc, rev, py, _) = Editing();
    py.Edit = (_, b) => new V3EditComputeResult("ACCEPTED", [], [], ["Moved wall"], "{\"g\":2}", H2, b, 2, null);
    var r = await svc.EditAsync(owner, project, plan, 1, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Status == V3Status.Ok && r.Value!.Status == "ACCEPTED");
    Assert(rev.Items.Count == 2 && rev.Items[1].Revision == 2 && rev.Items[1].ParentIntegrityHash == H1);
}));
checks.Add(("rejected edit writes nothing", async () =>
{
    var (svc, rev, py, _) = Editing();
    py.Edit = (_, _) => new V3EditComputeResult("REJECTED", [new("CORRIDOR_TOO_NARROW", null, null)], [], [], null, null, null, null, null);
    var r = await svc.EditAsync(owner, project, plan, 1, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Value!.Status == "REJECTED" && rev.Items.Count == 1);
}));
checks.Add(("stale expected revision is a conflict and the service is not called", async () =>
{
    var (svc, rev, py, _) = Editing();
    var r = await svc.EditAsync(owner, project, plan, 0, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Status == V3Status.Conflict && r.Code == "STALE_REVISION" && py.Calls == 0 && rev.Items.Count == 1);
}));
checks.Add(("another writer between read and write is a conflict", async () =>
{
    var (svc, rev, py, _) = Editing();
    py.Edit = (_, b) =>
    {
        rev.Items.Add(rev.Items[0] with { Id = Guid.NewGuid(), Revision = 2, IntegrityHash = H2 });
        return new V3EditComputeResult("ACCEPTED", [], [], [], "{}", "sha256:" + new string('3', 64), b, 2, null);
    };
    var r = await svc.EditAsync(owner, project, plan, 1, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Status == V3Status.Conflict && rev.Items.Count == 2);
}));
checks.Add(("not-owned plan is NotFound", async () =>
{
    var (svc, _, py, _) = Editing();
    var r = await svc.EditAsync(other, project, plan, 1, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Status == V3Status.NotFound && py.Calls == 0);
}));
checks.Add(("unsupported or excessive operations are invalid", async () =>
{
    var (svc, _, py, _) = Editing();
    Assert((await svc.EditAsync(owner, project, plan, 1, Ops("{\"op\":\"DROP_TABLE\"}"), null, null, default)).Code == "OPERATION_UNSUPPORTED");
    var many = Enumerable.Repeat("{\"op\":\"MOVE_WALL\"}", 21).ToArray();
    Assert((await svc.EditAsync(owner, project, plan, 1, Ops(many), null, null, default)).Code == "OPERATIONS_COUNT_INVALID");
    Assert(py.Calls == 0);
}));
checks.Add(("unavailable service is reported, never faked", async () =>
{
    var (svc, rev, py, _) = Editing();
    py.Edit = (_, _) => throw new V3DependencyException("DEPENDENCY_UNAVAILABLE");
    var r = await svc.EditAsync(owner, project, plan, 1, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Status == V3Status.Unavailable && rev.Items.Count == 1);
}));
checks.Add(("inconsistent service result (wrong parent) is not persisted", async () =>
{
    var (svc, rev, py, _) = Editing();
    py.Edit = (_, _) => new V3EditComputeResult("ACCEPTED", [], [], [], "{}", H2, "sha256:" + new string('9', 64), 2, null);
    var r = await svc.EditAsync(owner, project, plan, 1, Ops("{\"op\":\"MOVE_WALL\"}"), null, null, default);
    Assert(r.Code == "EDIT_RESULT_INCONSISTENT" && rev.Items.Count == 1);
}));
checks.Add(("refinement stores proposals; confirmation persists only the previewed hash", async () =>
{
    var (svc, rev, py, prop) = Editing();
    py.Refine = J("{\"status\":\"PROPOSED\",\"interpreter\":\"bm-refine-rules/1\",\"languageModelUsed\":false,\"proposals\":[" +
                  "{\"proposalId\":\"p1\",\"kind\":\"GEOMETRY_EDIT\",\"title\":\"Enlarge kitchen\",\"operations\":[{\"op\":\"RESIZE_ROOM\"}],\"resultIntegrityHash\":\"" + H2 + "\"}," +
                  "{\"proposalId\":\"p2\",\"kind\":\"REQUIREMENTS_CHANGE\",\"title\":\"Add office\",\"requirementsPatch\":{\"addRoom\":{}}}]}");
    var r = await svc.RefineAsync(owner, project, plan, 1, "make the kitchen larger", null, null, default);
    Assert(r.Status == V3Status.Ok && !r.Value!.LanguageModelUsed && prop.Items.Count == 2);
    py.Edit = (_, b) => new V3EditComputeResult("ACCEPTED", [], [], [], "{}", "sha256:" + new string('4', 64), b, 2, null);
    var bad = await svc.ConfirmAsync(owner, project, plan, "p1", default);
    Assert(bad.Code == "PROPOSAL_RESULT_CHANGED" && rev.Items.Count == 1);
    py.Edit = (_, b) => new V3EditComputeResult("ACCEPTED", [], [], [], "{}", H2, b, 2, null);
    var ok = await svc.ConfirmAsync(owner, project, plan, "p1", default);
    Assert(ok.Status == V3Status.Ok && rev.Items.Count == 2 && rev.Items[1].Source == "REFINED");
    Assert((await svc.ConfirmAsync(owner, project, plan, "p1", default)).Code == "PROPOSAL_ALREADY_DECIDED");
    var regen = await svc.ConfirmAsync(owner, project, plan, "p2", default);
    Assert(regen.Code == "PROPOSAL_REQUIRES_REGENERATION" && rev.Items.Count == 2);
    Assert((await svc.ConfirmAsync(other, project, plan, "p2", default)).Status == V3Status.NotFound);
}));

(ArtifactJobService Svc, Jobs Jobs, Records Recs, Blobs Blobs, FakeCompute Py, Revisions Rev) Artifacts(ArtifactOptions? o = null)
{
    var (_, rev, py, _) = Editing();
    var jobs = new Jobs();
    var recs = new Records();
    var blobs = new Blobs();
    return (new ArtifactJobService(rev, jobs, recs, blobs, py, o ?? new ArtifactOptions { RetryDelaySeconds = 0 }, TimeProvider.System),
        jobs, recs, blobs, py, rev);
}

RenderResult Rendered(string hash, int revision, bool corrupt = false)
{
    var bytes = Encoding.UTF8.GetBytes("%PDF-1.7 test");
    var sha = ArtifactJobService.Sha256Hex(bytes);
    return new RenderResult("bm-drawings/3", hash, revision,
        [new RenderedArtifact("PDF_A1", "../../etc/plan-A1.pdf", "application/pdf", bytes.Length, corrupt ? new string('0', 64) : sha, bytes)]);
}

checks.Add(("artifact job: idempotent create, render, checksum, authorised download", async () =>
{
    var (svc, jobs, recs, _, py, _) = Artifacts();
    var a = await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000001", default);
    var b = await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000001", default);
    Assert(a.Status == V3Status.Ok && b.Value!.Id == a.Value!.Id && jobs.Items.Count == 1);
    Assert((await svc.CreateAsync(owner, project, plan, 1, ["DXF"], "key-000001", default)).Code == "IDEMPOTENCY_KEY_REUSED");
    py.Render = () => Rendered(H1, 1);
    Assert(await svc.ProcessNextAsync("Test", default));
    var job = jobs.Items.Single();
    Assert(job.State == ArtifactJobStates.Succeeded && recs.Items.Count == 1);
    var rec = recs.Items[0];
    Assert(rec.FileName == "plan-A1.pdf" && rec.GeometryHash == H1 && rec.Revision == 1);
    Assert((await svc.DownloadAsync(owner, rec.Id, default)).Status == V3Status.Ok);
    Assert((await svc.DownloadAsync(other, rec.Id, default)).Status == V3Status.NotFound);
}));
checks.Add(("artifact job: checksum mismatch fails and stores nothing", async () =>
{
    var (svc, jobs, recs, blobs, py, _) = Artifacts();
    await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000002", default);
    py.Render = () => Rendered(H1, 1, corrupt: true);
    await svc.ProcessNextAsync("Test", default);
    Assert(jobs.Items[0].State == ArtifactJobStates.Failed && jobs.Items[0].FailureCode == "ARTIFACT_CHECKSUM_MISMATCH" && recs.Items.Count == 0 && blobs.Items.Count == 0);
}));
checks.Add(("artifact job: geometry hash mismatch fails", async () =>
{
    var (svc, jobs, _, _, py, _) = Artifacts();
    await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000003", default);
    py.Render = () => Rendered(H2, 1);
    await svc.ProcessNextAsync("Test", default);
    Assert(jobs.Items[0].FailureCode == "GEOMETRY_HASH_MISMATCH");
}));
checks.Add(("artifact job: bounded retries then failure", async () =>
{
    var (svc, jobs, _, _, py, _) = Artifacts(new ArtifactOptions { MaxAttempts = 2, RetryDelaySeconds = 0 });
    await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000004", default);
    py.Render = () => throw new V3DependencyException("DEPENDENCY_UNAVAILABLE");
    await svc.ProcessNextAsync("Test", default);
    Assert(jobs.Items[0].State == ArtifactJobStates.RetryWait && jobs.Items[0].Attempts == 1);
    await svc.ProcessNextAsync("Test", default);
    Assert(jobs.Items[0].State == ArtifactJobStates.Failed && jobs.Items[0].Attempts == 2);
    Assert(!await svc.ProcessNextAsync("Test", default));
}));
checks.Add(("artifact job: cancellation before and during rendering", async () =>
{
    var (svc, jobs, recs, _, py, _) = Artifacts();
    var j = (await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000005", default)).Value!;
    Assert((await svc.CancelAsync(other, j.Id, default)).Status == V3Status.NotFound);
    Assert((await svc.CancelAsync(owner, j.Id, default)).Value!.State == ArtifactJobStates.Cancelled);
    Assert(!await svc.ProcessNextAsync("Test", default));
    var k = (await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000006", default)).Value!;
    py.Render = () =>
    {
        var running = jobs.Items.Single(x => x.Id == k.Id);
        jobs.Items[jobs.Items.IndexOf(running)] = running with { CancelRequested = true, Version = running.Version + 1 };
        return Rendered(H1, 1);
    };
    await svc.ProcessNextAsync("Test", default);
    Assert(jobs.Items.Single(x => x.Id == k.Id).State == ArtifactJobStates.Cancelled && recs.Items.Count == 0);
}));
checks.Add(("artifact job: storage limit and invalid input", async () =>
{
    var (svc, _, recs, _, _, _) = Artifacts(new ArtifactOptions { MaxBytesPerOwner = 10 });
    recs.Items.Add(new ArtifactRecord(Guid.NewGuid(), owner, project, plan, 1, H1, Guid.NewGuid(), "DXF", "a.dxf", "application/dxf", 10,
        new string('a', 64), "bm-drawings/3", DateTime.UtcNow, DateTime.UtcNow.AddDays(1)));
    Assert((await svc.CreateAsync(owner, project, plan, 1, ["DXF"], "key-000007", default)).Code == "STORAGE_LIMIT_REACHED");
    Assert((await svc.CreateAsync(owner, project, plan, 1, ["EXE"], "key-000008", default)).Code == "ARTIFACT_KINDS_INVALID");
    Assert((await svc.CreateAsync(owner, project, plan, 1, ["DXF"], "bad key!", default)).Code == "IDEMPOTENCY_KEY_INVALID");
    Assert((await svc.CreateAsync(owner, project, plan, 9, ["DXF"], "key-000009", default)).Status != V3Status.Ok);
}));
checks.Add(("artifact download detects tampered storage; retention purges", async () =>
{
    var (svc, _, recs, blobs, py, _) = Artifacts(new ArtifactOptions { RetryDelaySeconds = 0, RetentionDays = 0 });
    await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000010", default);
    py.Render = () => Rendered(H1, 1);
    await svc.ProcessNextAsync("Test", default);
    var rec = recs.Items[0];
    Assert((await svc.DownloadAsync(owner, rec.Id, default)).Status == V3Status.NotFound); // expired immediately
    Assert(await svc.PurgeExpiredAsync(default) == 1 && recs.Items.Count == 0 && blobs.Items.Count == 0);
}));
checks.Add(("artifact download refuses bytes altered in storage", async () =>
{
    var (svc, _, recs, blobs, py, _) = Artifacts();
    await svc.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-000011", default);
    py.Render = () => Rendered(H1, 1);
    await svc.ProcessNextAsync("Test", default);
    var rec = recs.Items[0];
    var stored = blobs.Items[rec.Id];
    stored[0] ^= 0xFF;
    var r = await svc.DownloadAsync(owner, rec.Id, default);
    Assert(r.Status == V3Status.Unavailable && r.Code == "ARTIFACT_INTEGRITY_FAILED");
}));
checks.Add(("requirements revisions: ownership, schema, conflicts recorded, concurrency", async () =>
{
    var store = new ReqStore();
    var py = new FakeCompute { Check = J("{\"valid\":false,\"conflicts\":[{\"code\":\"ADJACENCY_CONTRADICTION\"}]}") };
    var svc = new RequirementsV3Service(store, new Owns(owner, project), py, TimeProvider.System);
    var req = J("{\"schemaVersion\":\"bm-requirements/3.0\",\"storeys\":1}");
    var rooms = J("[]");
    Assert((await svc.SaveAsync(other, project, 0, req, rooms, 1, default)).Status == V3Status.NotFound);
    Assert((await svc.SaveAsync(owner, project, 0, J("{\"schemaVersion\":\"x\"}"), rooms, 1, default)).Code == "REQUIREMENTS_SCHEMA_INVALID");
    var r1 = await svc.SaveAsync(owner, project, 0, req, rooms, 1, default);
    Assert(r1.Status == V3Status.Ok && !r1.Value!.Valid && r1.Value.ConflictsJson.Contains("ADJACENCY_CONTRADICTION"));
    Assert((await svc.SaveAsync(owner, project, 0, req, rooms, 1, default)).Code == "STALE_REVISION");
    Assert((await svc.SaveAsync(owner, project, 1, req, rooms, 1, default)).Value!.Revision == 2);
}));


const string GEO = "{\"floors\":[{\"level\":0,\"spaces\":[{\"id\":\"k1\",\"name\":\"Kitchen\",\"type\":\"kitchen\",\"category\":\"ROOM\",\"polygon\":[{\"x\":0,\"y\":0},{\"x\":3,\"y\":0},{\"x\":3,\"y\":4},{\"x\":0,\"y\":4}]}],\"openings\":[{\"id\":\"d1\",\"kind\":\"door\",\"typeMark\":\"D1\",\"widthM\":0.9,\"offsetM\":0.2}]}],\"stairs\":[]}";

(V3AiRefinementService Svc, Revisions Rev, FakeCompute Py, Proposals Prop, V3PlanEditingService Edit) Ai(IV3AiProposalProvider? provider)
{
    var rev = new Revisions();
    rev.Items.Add(new V3PlanRevision(Guid.NewGuid(), owner, project, plan, 1, H1, null, GEO, "GENERATED", null, DateTime.UtcNow));
    var py = new FakeCompute
    {
        Refine = J("{\"status\":\"PROPOSED\",\"interpreter\":\"bm-refine-rules/1\",\"languageModelUsed\":false,\"proposals\":[]}"),
    };
    var prop = new Proposals();
    var edit = new V3PlanEditingService(rev, py, prop, TimeProvider.System);
    return (new V3AiRefinementService(rev, py, prop, edit, TimeProvider.System, provider), rev, py, prop, edit);
}

checks.Add(("AI: valid bounded proposal is validated, stored and confirmable by hash", async () =>
{
    var provider = new FakeAi(new V3AiProviderResult(V3AiStatus.Proposed, [new V3AiOperation("RESIZE_ROOM", "R1", "E", 0.3, null, null)], "Kitchen larger", null));
    var (svc, rev, py, prop, edit) = Ai(provider);
    string? sentOps = null;
    py.Edit = (_, b) => new V3EditComputeResult("ACCEPTED", [], [], ["Resized Kitchen"], "{}", H2, b, 2, null);
    py.OnEdit = ops => sentOps = string.Join(",", ops.Select(o => o.GetRawText()));
    var r = await svc.RefineAsync(owner, project, plan, 1, "make the kitchen bigger", null, null, default);
    Assert(r.Status == V3Status.Ok && r.Value!["languageModelUsed"]!.GetValue<bool>() && !r.Value["fallback"]!.GetValue<bool>());
    Assert(sentOps!.Contains("\"spaceId\":\"k1\"") && sentOps.Contains("\"deltaM\":0.3"));
    Assert(prop.Items.Single().Interpreter == "ai:fake" && rev.Items.Count == 1);
    var ok = await edit.ConfirmAsync(owner, project, plan, prop.Items.Single().ProposalId, default);
    Assert(ok.Status == V3Status.Ok && rev.Items.Count == 2);
}));
checks.Add(("AI: not configured uses the labelled rule fallback", async () =>
{
    var (svc, _, _, _, _) = Ai(null);
    var r = await svc.RefineAsync(owner, project, plan, 1, "make the kitchen bigger", null, null, default);
    Assert(r.Value!["fallback"]!.GetValue<bool>() && r.Value["fallbackReason"]!.GetValue<string>() == "AI_PROVIDER_NOT_CONFIGURED");
    Assert(!r.Value["languageModelUsed"]!.GetValue<bool>());
}));
checks.Add(("AI: provider failure, out-of-bounds and invalid proposals fall back without storing", async () =>
{
    var (svc1, _, _, p1, _) = Ai(new FakeAi(null));
    Assert((await svc1.RefineAsync(owner, project, plan, 1, "x larger", null, null, default)).Value!["fallbackReason"]!.GetValue<string>() == "AI_PROVIDER_UNAVAILABLE");
    var (svc2, _, py2, p2, _) = Ai(new FakeAi(new V3AiProviderResult(V3AiStatus.Proposed, [new V3AiOperation("RESIZE_ROOM", "R1", "E", 9.0, null, null)], null, null)));
    Assert((await svc2.RefineAsync(owner, project, plan, 1, "x larger", null, null, default)).Value!["fallbackReason"]!.GetValue<string>() == "AI_OPERATION_OUT_OF_BOUNDS");
    var (svc3, _, _, _, _) = Ai(new FakeAi(new V3AiProviderResult(V3AiStatus.Proposed, [new V3AiOperation("RESIZE_ROOM", "R99", "E", 0.3, null, null)], null, null)));
    Assert((await svc3.RefineAsync(owner, project, plan, 1, "x larger", null, null, default)).Value!["fallbackReason"]!.GetValue<string>() == "AI_UNKNOWN_REFERENCE");
    var (svc4, _, py4, p4, _) = Ai(new FakeAi(new V3AiProviderResult(V3AiStatus.Proposed, [new V3AiOperation("RESIZE_ROOM", "R1", "N", 0.5, null, null)], null, null)));
    py4.Edit = (_, _) => new V3EditComputeResult("REJECTED", [new("CORRIDOR_TOO_NARROW", null, null)], [], [], null, null, null, null, null);
    var r4 = await svc4.RefineAsync(owner, project, plan, 1, "x larger", null, null, default);
    Assert(r4.Value!["fallbackReason"]!.GetValue<string>() == "AI_PROPOSAL_FAILED_VALIDATION:CORRIDOR_TOO_NARROW" && p4.Items.Count == 0);
    Assert(p1.Items.Count == 0 && p2.Items.Count == 0 && py2.Calls == 1); // only the fallback interpreter ran; no edit call
}));

checks.Add(("architect review: consent, exact package binding, role-limited entries, no approval state", async () =>
{
    var (art, jobs, recs, blobs, py, rev) = Artifacts();
    var architect = Guid.NewGuid();
    var store = new Reviews();
    var recipient = Guid.NewGuid();
    var svc = new V3ArchitectReviewService(store, rev, jobs, recs, blobs, new Architects(architect, recipient), TimeProvider.System);
    var job = (await art.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-review-1", default)).Value!;
    Assert((await svc.SubmitAsync(owner, project, plan, 1, job.Id, architect, true, "p1", null, default)).Code == "PACKAGE_NOT_FOR_THIS_REVISION");
    py.Render = () => Rendered(H1, 1);
    await art.ProcessNextAsync("Test", default);
    // A customer only sees directory recipient ids: an eligible one resolves to the architect account, anything else is refused.
    Assert((await svc.SubmitAsync(owner, project, plan, 1, job.Id, Guid.NewGuid(), true, "p1", null, default)).Code == "ARCHITECT_NOT_AVAILABLE");
    Assert((await svc.SubmitAsync(owner, project, plan, 1, job.Id, recipient, true, "p1", null, default)).Value?.ArchitectId == architect);
    store.Items.Clear();
    Assert((await svc.SubmitAsync(owner, project, plan, 1, job.Id, architect, false, "p1", null, default)).Status == V3Status.Invalid);
    Assert((await svc.SubmitAsync(owner, project, plan, 1, job.Id, other, true, "p1", null, default)).Code == "ARCHITECT_NOT_AVAILABLE");
    var r = (await svc.SubmitAsync(owner, project, plan, 1, job.Id, architect, true, "p1", "Please check the kitchen", default)).Value!;
    Assert(r.IntegrityHash == H1 && r.State == ReviewStates.Submitted);
    Assert((await svc.GetAsync(other, r.Id, default)).Status == V3Status.NotFound);
    Assert((await svc.AddEntryAsync(owner, r.Id, "COMMENT", "x", default)).Code == "ENTRY_NOT_ALLOWED");
    Assert((await svc.AddEntryAsync(architect, r.Id, "REQUESTED_CHANGE", "Widen the corridor", default)).Value!.State == ReviewStates.InReview);
    Assert((await svc.AddEntryAsync(owner, r.Id, "RESPONSE", "Will do", default)).Status == V3Status.Ok);
    var file = recs.Items.Single(x => x.JobId == job.Id);
    Assert((await svc.DownloadAsArchitectAsync(architect, r.Id, file.Id, default)).Status == V3Status.Ok);
    Assert((await svc.GetAsync(architect, r.Id, default)).Value!.Files.Single().Id == file.Id);
    Assert((await svc.DownloadAsArchitectAsync(other, r.Id, file.Id, default)).Status == V3Status.NotFound);
    Assert((await svc.CloseAsync(architect, r.Id, "APPROVED", default)).Code == "OUTCOME_NOT_ALLOWED");
    Assert((await svc.CloseAsync(owner, r.Id, ReviewStates.NoFurtherComments, default)).Status == V3Status.NotFound);
    Assert((await svc.CloseAsync(architect, r.Id, ReviewStates.ChangesRequested, default)).Value!.State == ReviewStates.ChangesRequested);
    Assert((await svc.AddEntryAsync(architect, r.Id, "COMMENT", "late", default)).Code == "REVIEW_CLOSED");
    rev.Items.Add(rev.Items[0] with { Id = Guid.NewGuid(), Revision = 2, IntegrityHash = H2 });
    Assert((await svc.GetAsync(owner, r.Id, default)).Value!.Superseded);
}));

checks.Add(("regulation context travels with revisions and reaches the renderer for per-revision evidence", async () =>
{
    var (art, jobs, recs, blobs, py, rev) = Artifacts();
    const string ctx = "{\"land\":{},\"regulation\":{\"jurisdictionId\":\"SYN\"},\"parkingSpaces\":null}";
    rev.Items[0] = rev.Items[0] with { RegulationContextJson = ctx };
    var job = (await art.CreateAsync(owner, project, plan, 1, ["PDF_A1"], "key-ctx-1", default)).Value!;
    py.Render = () => Rendered(H1, 1);
    await art.ProcessNextAsync("Test", default);
    Assert(py.LastRegulation?.GetProperty("regulation").GetProperty("jurisdictionId").GetString() == "SYN");
    py.Edit = (_, b) => new V3EditComputeResult("ACCEPTED", [], [], ["moved"], "{\"g\":2}", H2, b, 2, null);
    var edits = new V3PlanEditingService(rev, py, new Proposals(), TimeProvider.System);
    var e = await edits.EditAsync(owner, project, plan, 1, [JsonDocument.Parse("{\"op\":\"RENAME_ROOM\"}").RootElement], null, null, default);
    Assert(e.Status == V3Status.Ok && e.Value!.Revision!.RegulationContextJson == ctx, e.Code ?? "edit");
    py.Validate = () => JsonDocument.Parse($"{{\"overall\":\"PASS\",\"geometryIntegrityHash\":\"{H2}\"}}").RootElement;
    Assert((await edits.EvidenceAsync(owner, project, plan, 2, default)).Status == V3Status.Ok);
    Assert((await edits.EvidenceAsync(other, project, plan, 2, default)).Status == V3Status.NotFound);
    py.Validate = () => JsonDocument.Parse($"{{\"overall\":\"PASS\",\"geometryIntegrityHash\":\"{H1}\"}}").RootElement;
    Assert((await edits.EvidenceAsync(owner, project, plan, 2, default)).Code == "EVIDENCE_NOT_FOR_THIS_REVISION");
    rev.Items[0] = rev.Items[0] with { RegulationContextJson = null };
    Assert((await edits.EvidenceAsync(owner, project, plan, 1, default)).Code == "REGULATION_CONTEXT_NOT_CAPTURED");
}));

checks.Add(("customer envelope view: owner-scoped, revision-bound, refuses an incomplete dependency answer", async () =>
{
    var ctx = new ProjectContext(owner);
    var env = new EnvelopePort();
    var svc = new V3CustomerViewService(ctx, env, new GenerationRead(), TimeProvider.System);
    Assert((await svc.EnvelopeAsync(other, project, default)).Code == "PROJECT_CONTEXT_NOT_READY");
    env.Document = () => JsonDocument.Parse("{\"status\":\"FEASIBLE\"}").RootElement;   // no layers
    Assert((await svc.EnvelopeAsync(owner, project, default)).Code == "ENVELOPE_RESPONSE_INCOMPLETE");
    env.Document = () => JsonDocument.Parse("{\"status\":\"REVIEW_REQUIRED\",\"layers\":{\"parcel\":[]}}").RootElement;
    var view = (await svc.EnvelopeAsync(owner, project, default)).Value!;
    Assert(view.LandRevisionId == ctx.Land && view.RuleSetVersion == "synthetic-fixture-v1");
    env.Document = () => throw new V3DependencyException("ENVELOPE_UNAVAILABLE");
    var failed = await svc.EnvelopeAsync(owner, project, default);
    Assert(failed.Status == V3Status.Unavailable && failed.Code == "ENVELOPE_UNAVAILABLE");
}));

checks.Add(("alternative comparison summarises only what was generated and keeps quality apart from compliance", async () =>
{
    var read = new GenerationRead();
    var svc = new V3CustomerViewService(new ProjectContext(owner), new EnvelopePort(), read, TimeProvider.System);
    Assert((await svc.AlternativesAsync(owner, project, job, default)).Code == "GENERATION_JOB_NOT_FOUND");
    read.Block = () => JsonDocument.Parse("{\"alternatives\":[]}").RootElement;
    Assert((await svc.AlternativesAsync(owner, project, job, default)).Value!.Count == 0);
    read.Block = () => JsonDocument.Parse(ALTERNATIVES).RootElement;
    var list = (await svc.AlternativesAsync(owner, project, job, default)).Value!;
    Assert(list.Count == 2, "an alternative without geometry is dropped, never replaced");
    var l = list[0];
    Assert(l.Strategy == "l-shaped-wings" && l.Footprint == "L_SHAPED" && l.Floors == 2 && l.RoomCount == 3
        && l.ParkingBays == 1 && l.RequirementsStatus == "MET" && l.EvidenceStatus == "REVIEW_REQUIRED"
        && Math.Abs(l.CirculationShare - 0.1) < 1e-9, "summary fields come from the geometry itself");
    Assert(list[1].RequirementsStatus == "NOT_MET" && list[1].EvidenceStatus == "NOT_EVALUATED"
        && list[1].Warnings.Single() == "COURTYARD_NARROW");
    var table = V3CustomerViewService.Compare(list);
    Assert(table["qualityIsNotCompliance"]!.GetValue<bool>());
    var rows = table["rows"]!.AsArray();
    var quality = rows.Single(r => r!["label"]!.GetValue<string>() == "Architectural quality");
    Assert(quality["cells"]!.AsArray().Count == 2 && rows.Count == 6);
    Assert(table["alternatives"]!.AsArray()[0]!["evidenceStatus"]!.GetValue<string>() == "REVIEW_REQUIRED",
        "compliance is reported per alternative, separately from the score");

    // WP08: a run that produced nothing is explained, never reported as an empty success.
    Assert((await svc.GenerationOutcomeAsync(owner, project, job, default)).Code == "V3_OUTCOME_NOT_RECORDED");
    read.Outcome = () => JsonDocument.Parse(
        "{\"status\":\"REFUSED\",\"reasonCode\":\"INSUFFICIENT_BUILDABLE_LAND\",\"customerMessage\":\"m\"}").RootElement;
    Assert((await svc.GenerationOutcomeAsync(owner, project, job, default)).Value!
        .GetProperty("reasonCode").GetString() == "INSUFFICIENT_BUILDABLE_LAND");
}));


checks.Add(("WP17: deterministic provider, timeout bound and a before/after preview the customer confirms", async () =>
{
    var deterministic = new DeterministicV3ProposalProvider();
    var (svc, rev, py, prop, edits) = Ai(deterministic);
    rev.Items[0] = rev.Items[0] with { GeometryJson = GEO_BEFORE };
    py.Edit = (_, b) => new V3EditComputeResult("ACCEPTED", [], [], ["Resized Kitchen by +300 mm"], GEO_AFTER, H2, b, 2, null);
    var body = (await svc.RefineAsync(owner, project, plan, 1, "make the Kitchen larger", null, null, default)).Value!;
    Assert(body["interpreter"]!.GetValue<string>() == "ai:deterministic-test" && body["fallback"]!.GetValue<bool>() == false);
    var preview = body["proposals"]!.AsArray()[0]!["preview"]!["rooms"]!.AsArray();
    Assert(preview.Count == 1, "only the room that actually changed is listed");
    Assert(preview[0]!["room"]!.GetValue<string>() == "Kitchen"
        && Math.Abs(preview[0]!["deltaM2"]!.GetValue<double>() - 1.5) < 0.01, "the preview is computed from the geometries");
    Assert(prop.Items.Count == 1 && prop.Items[0].State == "PROPOSED", "nothing is persisted as accepted before confirmation");

    // A request the deterministic provider does not support falls back, labelled, rather than inventing an edit.
    var unsupported = (await svc.RefineAsync(owner, project, plan, 1, "add a swimming pool", null, null, default)).Value!;
    Assert(unsupported["fallback"]!.GetValue<bool>() && unsupported["fallbackReason"]!.GetValue<string>() == "DETERMINISTIC_REQUEST_NOT_SUPPORTED");

    // A provider that never answers is unavailable within its budget, not a hang.
    var slow = new TimeBoundedV3ProposalProvider(new SlowProvider(), TimeSpan.FromMilliseconds(40));
    var bounded = new V3AiRefinementService(rev, py, prop, edits, TimeProvider.System, slow);
    var timedOut = (await bounded.RefineAsync(owner, project, plan, 1, "make the Kitchen larger", null, null, default)).Value!;
    Assert(timedOut["fallbackReason"]!.GetValue<string>() == "AI_PROVIDER_TIMEOUT");
}));


foreach (var (name, run) in checks)
{
    try
    {
        await run();
        Console.WriteLine($"PASS  {name}");
    }
    catch (Exception e)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}: {e.Message}");
    }
}
Console.WriteLine($"{checks.Count - failures} passed, {failures} failed");
return failures == 0 ? 0 : 1;

static void Assert(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? text = null)
{
    if (!condition) throw new InvalidOperationException("assertion failed: " + text);
}

sealed class Revisions : IV3PlanRevisionStore
{
    public List<V3PlanRevision> Items { get; } = [];
    public Task<V3PlanRevision?> GetLatestAsync(Guid o, Guid p, Guid pl, CancellationToken c) =>
        Task.FromResult(Items.Where(r => r.OwnerId == o && r.ProjectId == p && r.PlanId == pl).MaxBy(r => r.Revision));
    public Task<V3PlanRevision?> GetAsync(Guid o, Guid p, Guid pl, int rev, CancellationToken c) =>
        Task.FromResult(Items.FirstOrDefault(r => r.OwnerId == o && r.ProjectId == p && r.PlanId == pl && r.Revision == rev));
    public Task<IReadOnlyList<V3PlanRevision>> ListAsync(Guid o, Guid p, Guid pl, CancellationToken c) =>
        Task.FromResult<IReadOnlyList<V3PlanRevision>>(Items.Where(r => r.OwnerId == o).ToList());
    public Task<bool> TryAppendAsync(V3PlanRevision next, int expected, CancellationToken c)
    {
        var latest = Items.Where(r => r.PlanId == next.PlanId).Max(r => (int?)r.Revision) ?? 0;
        if (latest != expected) return Task.FromResult(false);
        Items.Add(next);
        return Task.FromResult(true);
    }
}

sealed class FakeCompute : IV3ComputePort
{
    public int Calls;
    public Func<string, string, V3EditComputeResult>? Edit;
    public JsonElement Refine;
    public Func<RenderResult>? Render;
    public JsonElement Check;
    public Action<IReadOnlyList<JsonElement>>? OnEdit;
    public Task<V3EditComputeResult> EditAsync(string g, string h, IReadOnlyList<JsonElement> ops, JsonElement? r, IReadOnlyDictionary<string, string>? s, CancellationToken c)
    { Calls++; OnEdit?.Invoke(ops); return Task.FromResult(Edit!(g, h)); }
    public Task<JsonElement> RefineAsync(string g, string h, string t, JsonElement? r, IReadOnlyDictionary<string, string>? s, CancellationToken c)
    { Calls++; return Task.FromResult(Refine); }
    public JsonElement? LastRegulation;
    public Func<JsonElement>? Validate;
    public Task<JsonElement> ValidateRegulationAsync(string g, JsonElement r, CancellationToken c) { Calls++; return Task.FromResult(Validate!()); }
    public Task<RenderResult> RenderAsync(string g, string n, DateOnly d, IReadOnlyList<string> k, JsonElement? e, JsonElement? r, CancellationToken c)
    { Calls++; LastRegulation = r; return Task.FromResult(Render!()); }
    public Task<JsonElement> CheckRequirementsAsync(JsonElement r, JsonElement rooms, int f, CancellationToken c)
    { Calls++; return Task.FromResult(Check); }
}

sealed class Proposals : IV3RefinementProposalStore
{
    public List<V3RefinementProposal> Items { get; } = [];
    public Task AddAsync(IReadOnlyList<V3RefinementProposal> p, CancellationToken c) { Items.AddRange(p); return Task.CompletedTask; }
    public Task<V3RefinementProposal?> GetAsync(Guid o, Guid p, Guid pl, string id, CancellationToken c) =>
        Task.FromResult(Items.FirstOrDefault(x => x.OwnerId == o && x.ProjectId == p && x.PlanId == pl && x.ProposalId == id));
    public Task<bool> TrySetStateAsync(V3RefinementProposal p, string from, string to, CancellationToken c)
    {
        var i = Items.FindIndex(x => x.ProposalId == p.ProposalId && x.OwnerId == p.OwnerId);
        if (i < 0 || Items[i].State != from) return Task.FromResult(false);
        Items[i] = Items[i] with { State = to };
        return Task.FromResult(true);
    }
}

sealed class Jobs : IArtifactJobStore
{
    public List<ArtifactJob> Items { get; } = [];
    public Task<IReadOnlyList<ArtifactJob>> ListCompletedAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ArtifactJob>>(Items
            .Where(j => j.OwnerId == ownerId && j.ProjectId == projectId && j.State == ArtifactJobStates.Succeeded)
            .OrderByDescending(j => j.CompletedAtUtc).ThenByDescending(j => j.Id).Take(20).ToArray());
    public Task<ArtifactJob?> FindByIdempotencyKeyAsync(Guid o, string k, CancellationToken c) =>
        Task.FromResult(Items.FirstOrDefault(j => j.OwnerId == o && j.IdempotencyKey == k));
    public Task<ArtifactJob?> GetAsync(Guid o, Guid id, CancellationToken c) => Task.FromResult(Items.FirstOrDefault(j => j.OwnerId == o && j.Id == id));
    public Task<bool> TryAddAsync(ArtifactJob j, CancellationToken c)
    {
        if (Items.Any(x => x.OwnerId == j.OwnerId && x.IdempotencyKey == j.IdempotencyKey)) return Task.FromResult(false);
        Items.Add(j);
        return Task.FromResult(true);
    }
    public Task<ArtifactJob?> ClaimNextAsync(DateTime now, CancellationToken c)
    {
        var j = Items.Where(x => x.State == ArtifactJobStates.Queued || x.State == ArtifactJobStates.RetryWait && x.NextAttemptAtUtc <= now)
            .OrderBy(x => x.CreatedAtUtc).FirstOrDefault();
        if (j is null) return Task.FromResult<ArtifactJob?>(null);
        var running = j with { State = ArtifactJobStates.Running, Attempts = j.Attempts + 1, Version = j.Version + 1 };
        Items[Items.IndexOf(j)] = running;
        return Task.FromResult<ArtifactJob?>(running);
    }
    public Task<bool> TryUpdateAsync(ArtifactJob u, long expected, CancellationToken c)
    {
        var i = Items.FindIndex(x => x.Id == u.Id);
        if (i < 0 || Items[i].Version != expected) return Task.FromResult(false);
        Items[i] = u;
        return Task.FromResult(true);
    }
}

sealed class Records : IArtifactRecordStore
{
    public List<ArtifactRecord> Items { get; } = [];
    public Task AddAsync(ArtifactRecord r, CancellationToken c) { Items.Add(r); return Task.CompletedTask; }
    public Task<ArtifactRecord?> GetOwnedAsync(Guid o, Guid id, CancellationToken c) => Task.FromResult(Items.FirstOrDefault(r => r.OwnerId == o && r.Id == id));
    public Task<IReadOnlyList<ArtifactRecord>> ListForJobAsync(Guid o, Guid j, CancellationToken c) =>
        Task.FromResult<IReadOnlyList<ArtifactRecord>>(Items.Where(r => r.OwnerId == o && r.JobId == j).ToList());
    public Task<long> TotalBytesAsync(Guid o, CancellationToken c) => Task.FromResult(Items.Where(r => r.OwnerId == o).Sum(r => r.SizeBytes));
    public Task<IReadOnlyList<ArtifactRecord>> ListExpiredAsync(DateTime now, int max, CancellationToken c) =>
        Task.FromResult<IReadOnlyList<ArtifactRecord>>(Items.Where(r => r.ExpiresAtUtc <= now).Take(max).ToList());
    public Task RemoveAsync(Guid id, CancellationToken c) { Items.RemoveAll(r => r.Id == id); return Task.CompletedTask; }
}

sealed class Blobs : IArtifactBlobStore
{
    public Dictionary<Guid, byte[]> Items { get; } = [];
    public Task PutAsync(Guid id, byte[] b, CancellationToken c) { Items[id] = b; return Task.CompletedTask; }
    public Task<byte[]?> GetAsync(Guid id, CancellationToken c) => Task.FromResult(Items.TryGetValue(id, out var b) ? b : null);
    public Task DeleteAsync(Guid id, CancellationToken c) { Items.Remove(id); return Task.CompletedTask; }
}

sealed class ReqStore : IRequirementsV3Store
{
    public List<RequirementsV3Revision> Items { get; } = [];
    public Task<RequirementsV3Revision?> GetLatestAsync(Guid o, Guid p, CancellationToken c) =>
        Task.FromResult(Items.Where(r => r.OwnerId == o && r.ProjectId == p).MaxBy(r => r.Revision));
    public Task<IReadOnlyList<RequirementsV3Revision>> ListAsync(Guid o, Guid p, CancellationToken c) => Task.FromResult<IReadOnlyList<RequirementsV3Revision>>(Items);
    public Task<bool> TryAppendAsync(RequirementsV3Revision n, int expected, CancellationToken c)
    {
        var latest = Items.Where(r => r.ProjectId == n.ProjectId).Max(r => (int?)r.Revision) ?? 0;
        if (latest != expected) return Task.FromResult(false);
        Items.Add(n);
        return Task.FromResult(true);
    }
}

sealed class Owns(Guid owner, Guid project) : IV3ProjectOwnership
{
    public Task<bool> OwnsAsync(Guid o, Guid p, CancellationToken c) => Task.FromResult(o == owner && p == project);
}

sealed class FakeAi(V3AiProviderResult? result) : IV3AiProposalProvider
{
    public string Name => "fake";
    public bool IsConfigured => true;
    public Task<V3AiProviderResult> ProposeAsync(V3AiPlanSummary plan, string instruction, CancellationToken c) =>
        result is null ? throw new HttpRequestException("down") : Task.FromResult(result);
}

sealed class Reviews : IV3ArchitectReviewStore
{
    public List<V3ArchitectReview> Items { get; } = [];
    public Task<bool> TryAddAsync(V3ArchitectReview r, CancellationToken c) { Items.Add(r); return Task.FromResult(true); }
    public Task<V3ArchitectReview?> GetAsync(Guid id, CancellationToken c) => Task.FromResult(Items.FirstOrDefault(r => r.Id == id));
    public Task<IReadOnlyList<V3ArchitectReview>> ListForArchitectAsync(Guid a, CancellationToken c) =>
        Task.FromResult<IReadOnlyList<V3ArchitectReview>>(Items.Where(r => r.ArchitectId == a).ToList());
    public Task<IReadOnlyList<V3ArchitectReview>> ListForOwnerAsync(Guid o, Guid p, CancellationToken c) =>
        Task.FromResult<IReadOnlyList<V3ArchitectReview>>(Items.Where(r => r.OwnerId == o && r.ProjectId == p).ToList());
    public Task<bool> TryUpdateAsync(V3ArchitectReview u, long expected, CancellationToken c)
    {
        var i = Items.FindIndex(r => r.Id == u.Id);
        if (i < 0 || Items[i].Version != expected) return Task.FromResult(false);
        Items[i] = u;
        return Task.FromResult(true);
    }
}

sealed class Architects(Guid architect, Guid recipient = default) : IV3ArchitectDirectory
{
    public Task<Guid?> FindEligibleUserByRecipientAsync(Guid id, CancellationToken c) =>
        Task.FromResult(recipient != default && id == recipient ? architect : (Guid?)null);
    public Task<bool> IsActiveArchitectAsync(Guid id, CancellationToken c) => Task.FromResult(id == architect);
}


sealed class ProjectContext(Guid owner) : IV3ProjectContextPort
{
    public Guid Land { get; } = Guid.NewGuid();
    public Task<JsonElement?> GetEnvelopeRequestAsync(Guid o, Guid p, CancellationToken c) =>
        Task.FromResult<JsonElement?>(o == owner ? JsonDocument.Parse("{\"schemaVersion\":\"captain-envelope-evaluate/3\"}").RootElement : null);
    public Task<(Guid LandRevisionId, string RuleSetVersion)?> GetRevisionBindingAsync(Guid o, Guid p, CancellationToken c) =>
        Task.FromResult<(Guid, string)?>(o == owner ? (Land, "synthetic-fixture-v1") : null);
}

sealed class EnvelopePort : IV3EnvelopePort
{
    public Func<JsonElement>? Document;
    public Task<JsonElement> EvaluateEnvelopeAsync(JsonElement request, CancellationToken c) => Task.FromResult(Document!());
}

sealed class GenerationRead : IV3GenerationReadPort
{
    public Func<JsonElement>? Block;
    public Func<JsonElement>? Outcome;
    public Task<JsonElement?> GetV3BlockAsync(Guid o, Guid p, Guid j, CancellationToken c) =>
        Task.FromResult<JsonElement?>(Block is null ? null : Block());
    public Task<JsonElement?> GetOutcomeAsync(Guid o, Guid p, Guid j, CancellationToken c) =>
        Task.FromResult<JsonElement?>(Outcome is null ? null : Outcome());
}


sealed class SlowProvider : IV3AiProposalProvider
{
    public string Name => "slow-test";
    public bool IsConfigured => true;
    public async Task<V3AiProviderResult> ProposeAsync(V3AiPlanSummary p, string r, CancellationToken c)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), c);
        return new V3AiProviderResult(V3AiStatus.Proposed, [], null, null);
    }
}
