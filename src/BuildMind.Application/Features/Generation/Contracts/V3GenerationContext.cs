namespace BuildMind.Application.Features.Generation.Contracts;

/// <summary>
/// Everything the V3 engine needs beyond the generation input: confirmed site, approved rules, design inputs and the
/// latest stored <c>bm-requirements/3.0</c> revision (null = programme only). The requirements steer generation
/// (en-suites, style, target area, budget, accessibility) and are evaluated per concept by the Python engine.
/// </summary>
public sealed record V3GenerationContext(SiteContextV3Dto Site, RegulationContextV3Dto Regulation, DesignInputsV3Dto Design,
    System.Text.Json.JsonElement? Requirements = null);

/// <summary>
/// Decides whether a generation job runs on the V3 regulation-driven engine and, if so, supplies its context.
/// Returns <c>null</c> to keep the existing V2 path (the default and the rollback position:
/// configuration <c>BuildMind:V3:GenerationEngine = v2</c>).
/// </summary>
public interface IV3GenerationContextProvider
{
    Task<V3GenerationContext?> GetAsync(GenerationInputDto input, CancellationToken cancellationToken);
}
