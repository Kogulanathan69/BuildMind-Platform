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
