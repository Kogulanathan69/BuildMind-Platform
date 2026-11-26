using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Application.ContractTests.Integration;

internal static class M6GeometryHashContractScenarios
{
    private const string FixturePath =
        "python-services/tests/m6_contract/fixtures/geometry_hash_v1.json";

    internal static void Register(Action<string, Action> run)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            FixtureLocator.ResolveRepositoryFile(FixturePath)));
        foreach (var vector in fixture.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var name = vector.GetProperty("name").GetString()
                ?? throw new InvalidDataException("Hash vector name is missing.");
            var geometryJson = vector.GetProperty("geometryJson").GetString()
                ?? throw new InvalidDataException("Hash vector payload is missing.");
            var expected = vector.GetProperty("geometryHash").GetString()
                ?? throw new InvalidDataException("Hash vector digest is missing.");
            run($"M6 exact UTF-8 geometry hash: {name}", () =>
            {
                var actual = PlanRevisionService.ComputeGeometryHash(geometryJson);
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    throw new InvalidDataException("Cross-language geometry hash mismatch.");
            });
        }
    }
}
