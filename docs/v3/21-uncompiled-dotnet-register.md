# 21 — Uncompiled .NET Register (BL-01)

Every C# change since `a192409` was written without a compiler (NuGet blocked). None is verified.

| Commit | Files | Contract / risk | Verify on WSL |
| --- | --- | --- | --- |
| `1207ad8` | `Application/Features/Generation/Contracts/GenerationV3Contracts.cs`; `Application/Features/Planning/PlanningModels.cs` (interface default method); `Infrastructure/Integration/PlanningComputeClient.cs` (shared `ExtendedInput`, `RunGenerationV3Async`); `tests/…UnitTests/Generation/SiteContextV3MapperTests.cs` | captain-generation-run/3 wire shape must match python `GenerationRunRequestV3` (camelCase, `onDate` yyyy-MM-dd, `realRuleActivationAuthorised=false`) | `dotnet build`; `dotnet test --filter SiteContextV3MapperTests`; one live V3 job |
| `8b6e9ad` | `Application/…/V3GenerationContext.cs`; `PlanningServices.cs` (optional ctor param, routing); `Infrastructure/CaptainIntegration/V3/*`; `Persistence/Records/RegulationV3/*`; `Persistence/Configurations/RegulationV3/*`; `CaptainIntegrationInfrastructure.cs` (DI); `tests/…Infrastructure.Tests/CaptainIntegration/V3/ApprovedRuleVersionStoreTests.cs` | EF model change (migration pending, doc 13); MySQL `DateOnly` mapping with MySql.EntityFrameworkCore 10; DI picks the 10-parameter `GenerationService` ctor (as with `constraintResolver`) | doc 13 procedure; `dotnet test`; set `BuildMind:V3:GenerationEngine=v3` + `JurisdictionId=SYNTH-AUTHORITY-1`, register + publish the synthetic fixture rules, run a job; set back to `v2` |

Dependent gates that cannot be accepted until this register is cleared: A (.NET), D (contract parity), I (integration), J (security, .NET suites).


## Session 3 (backend `f881b8b` and later)

| File | Status | Evidence |
| --- | --- | --- |
| `src/BuildMind.Application/Features/V3/V3Contracts.cs`, `V3Ports.cs`, `V3PlanServices.cs` | **COMPILED** (offline harness, 0 errors/0 warnings) and **EXECUTED** (OfflineChecks 18/18) | `logs/dotnet-domain-application-compile.txt`, `logs/dotnet-v3-offline-checks.txt` |
| `Features/Generation/Contracts/V3GenerationContext.cs`, `Features/Planning/PlanningModels.cs`, `PlanningServices.cs` (requirements + result sink) | **COMPILED** | same |
| Earlier `1207ad8` / `8b6e9ad` Application files (`GenerationV3Contracts.cs`, `V3GenerationContext.cs`, `PlanningServices.cs`) | **COMPILED** (they are part of Domain + Application) | same |
| `src/BuildMind.Infrastructure/Persistence/Records/PlanV3/PlanV3Records.cs`, `Configurations/PlanV3/PlanV3Configurations.cs` | IMPLEMENTED_UNVERIFIED (syntax OK) | `logs/dotnet-roslyn-syntax-check.txt` |
| `src/BuildMind.Infrastructure/CaptainIntegration/V3/PlanV3Infrastructure.cs` (EF stores, blob store, V3ComputeClient, run capture, result sink) | IMPLEMENTED_UNVERIFIED (syntax OK) | same |
| `CaptainIntegrationInfrastructure.cs` (DI), `V3GenerationContextProvider.cs` (requirements), `Integration/PlanningComputeClient.cs` (requirements overload, capture) | IMPLEMENTED_UNVERIFIED (syntax OK) | same |
| `src/BuildMind.API/Endpoints/V3/PlanV3EndpointModule.cs`, `Composition/ArtifactJobHostedService.cs`, `Composition/CaptainLocalIntegration.cs` | IMPLEMENTED_UNVERIFIED (syntax OK) | same |
| `tests/BuildMind.V3.OfflineChecks` | Package-free executable checks (not a replacement for xUnit) | 18/18 |


## Session 4 (backend `78ba179` … `e747e2b`)

Semantic review done by reading the referenced real types (not a compilation). Roslyn syntax check is **not** compilation.

| File | Status | Semantic review notes |
| --- | --- | --- |
| `Application/Features/V3/V3AiRefinement.cs`, `V3ArchitectReview.cs`; `V3PlanServices.cs` (evidence, regulation context carry-over); `V3Contracts.cs` (`RegulationContextJson`); `V3Ports.cs` (`ValidateRegulationAsync`, render `regulationContext`) | **COMPILED + EXECUTED** (OfflineChecks 23/23) | — |
| `Infrastructure/CaptainIntegration/V3/OpenAiCompatibleV3ProposalProvider.cs` | IMPLEMENTED_UNVERIFIED | takes `HttpClient` (Infrastructure has no `IHttpClientFactory` reference); registered from API composition with the `captain-llm` named client |
| `Infrastructure/CaptainIntegration/V3/PlanV3Infrastructure.cs` (`EfArchitectReviewStore`, `PrincipalArchitectDirectory`, `V3RuleChecker`, render/validate calls, revision mapping) | IMPLEMENTED_UNVERIFIED | `ExecuteUpdateAsync` chain matches existing EF 10 usage; `IPrincipalDirectory.GetAsync(...).IsArchitect` exists; `PostJsonVerifiedAsync<object, JsonElement>` as elsewhere in the file |
| `Infrastructure/CaptainIntegration/V3/ApprovedRuleVersionStore.cs` (`ListAsync`, two-person publish) | IMPLEMENTED_UNVERIFIED | `Contains` over a `List<Guid>` translates in EF Core 10 |
| `Infrastructure/Integration/PlanningComputeClient.cs` (regulation context capture) | IMPLEMENTED_UNVERIFIED | serialised with `JsonSerializerDefaults.Web` exactly as `InternalServiceClient` sends |
| `Infrastructure/Persistence/Records/PlanV3/PlanV3Records.cs`, `Configurations/PlanV3/PlanV3Configurations.cs` (`architect_reviews_v3`, `regulation_context_json`) | IMPLEMENTED_UNVERIFIED | **model change → migration required** |
| `CaptainIntegrationInfrastructure.cs` (DI for review service, stores, rule checker) | IMPLEMENTED_UNVERIFIED | `PythonServiceClient` is registered via `AddHttpClient<PythonServiceClient>()` |
| `API/Endpoints/V3/PlanV3EndpointModule.cs` (refine via AI service, evidence, reviews), `API/Endpoints/V3/RuleReviewV3EndpointModule.cs`, `Composition/CaptainLocalIntegration.cs`, `Composition/ArtifactJobHostedService.cs` | IMPLEMENTED_UNVERIFIED | `AdministrationEndpointModule.AsAdmin/Problem` are `internal` in the same assembly |


## Session 5 (backend `53bca94` … `9cdf8f4`)

| File | Status | Semantic review notes |
| --- | --- | --- |
| `Application/Features/V3/V3CustomerViews.cs` (envelope + alternatives + outcome), `V3AiRefinement.cs` (deterministic provider, time bound, preview) | **COMPILED + EXECUTED** (OfflineChecks 26/26) | — |
| `Infrastructure/CaptainIntegration/V3/PlanV3Infrastructure.cs` (`EfV3ProjectContextPort`, `PythonV3EnvelopePort`, `EfV3GenerationReadPort`, alternative/outcome persistence in the sink) | IMPLEMENTED_UNVERIFIED | `LandEdgeRoleRecord` and `LandRevisionRecord` fields verified against their configurations; `SiteContextV3Mapper.GridNorthBearing` is public in Application.Generation.Contracts; `PostJsonVerifiedAsync<JsonElement, JsonElement>` matches existing use |
| `Infrastructure/CaptainIntegration/V3/ApprovedRuleVersionStore.cs` (`PublishedSetVersionAsync`) | IMPLEMENTED_UNVERIFIED | same query shape as `PublishedPayloadsAsync`; hashing reuses `V3Hashing` |
| `Infrastructure/Persistence/Records/PlanV3/PlanV3Records.cs`, `Configurations/PlanV3/PlanV3Configurations.cs` (`generation_alternatives_v3`, `generation_outcomes_v3`) | IMPLEMENTED_UNVERIFIED | **model change → migration required**; both are CREATE-only with FKs to users/projects |
| `Application/Features/Planning/PlanningServices.cs` (sink called for every V3 run, not only successes) | IMPLEMENTED_UNVERIFIED | the sink is the only writer of the two new tables; a failed run writes the outcome row only |
| `API/Endpoints/V3/CustomerV3EndpointModule.cs`, `PlanV3EndpointModule.cs` (helpers made internal), `Composition/CaptainLocalIntegration.cs` (module + AI provider selection) | IMPLEMENTED_UNVERIFIED | `internal` helpers are in the same assembly as the new module |
