# 21 — Uncompiled .NET Register (BL-01)

Every C# change since `a192409` was written without a compiler (NuGet blocked). None is verified.

| Commit | Files | Contract / risk | Verify on WSL |
| --- | --- | --- | --- |
| `1207ad8` | `Application/Features/Generation/Contracts/GenerationV3Contracts.cs`; `Application/Features/Planning/PlanningModels.cs` (interface default method); `Infrastructure/Integration/PlanningComputeClient.cs` (shared `ExtendedInput`, `RunGenerationV3Async`); `tests/…UnitTests/Generation/SiteContextV3MapperTests.cs` | captain-generation-run/3 wire shape must match python `GenerationRunRequestV3` (camelCase, `onDate` yyyy-MM-dd, `realRuleActivationAuthorised=false`) | `dotnet build`; `dotnet test --filter SiteContextV3MapperTests`; one live V3 job |
| `8b6e9ad` | `Application/…/V3GenerationContext.cs`; `PlanningServices.cs` (optional ctor param, routing); `Infrastructure/CaptainIntegration/V3/*`; `Persistence/Records/RegulationV3/*`; `Persistence/Configurations/RegulationV3/*`; `CaptainIntegrationInfrastructure.cs` (DI); `tests/…Infrastructure.Tests/CaptainIntegration/V3/ApprovedRuleVersionStoreTests.cs` | EF model change (migration pending, doc 13); MySQL `DateOnly` mapping with MySql.EntityFrameworkCore 10; DI picks the 10-parameter `GenerationService` ctor (as with `constraintResolver`) | doc 13 procedure; `dotnet test`; set `BuildMind:V3:GenerationEngine=v3` + `JurisdictionId=SYNTH-AUTHORITY-1`, register + publish the synthetic fixture rules, run a job; set back to `v2` |

Dependent gates that cannot be accepted until this register is cleared: A (.NET), D (contract parity), I (integration), J (security, .NET suites).
