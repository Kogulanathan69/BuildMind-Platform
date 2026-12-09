using System.Text.Json;
using BuildMind.Infrastructure.Integration;
using Xunit;

namespace BuildMind.Infrastructure.Tests.Integration;

public sealed class EnvelopeLimitsTests
{
    private static JsonElement Envelope(string evidence) =>
        JsonDocument.Parse($$"""{"maxFootprintM2": 112.74, "evidence": [{{evidence}}]}""").RootElement;

    private const string Front = """{"category":"SETBACK_FRONT","status":"APPLIED","value":3.0,"edges":[0,1,3]}""";
    private const string Side = """{"category":"SETBACK_SIDE","status":"APPLIED","value":1.0,"edges":[2]}""";

    [Fact]
    public void Each_side_takes_the_setback_the_envelope_applied_to_it()
    {
        var limits = PlanningComputeClient.ReadEnvelopeLimits(Envelope($"{Front},{Side}"), 4);
        Assert.Equal([3, 3, 1, 3], limits!.EdgeSetbacksM);
        Assert.Equal(112.74, limits.MaxFootprintM2);
    }

    [Fact]
    public void A_side_without_an_applied_setback_gives_no_limits_at_all()
    {
        Assert.Null(PlanningComputeClient.ReadEnvelopeLimits(Envelope(Front), 4));
        Assert.Null(PlanningComputeClient.ReadEnvelopeLimits(
            Envelope($$"""{{Front}},{"category":"SETBACK_SIDE","status":"UNRESOLVED","value":null,"edges":[2]}"""), 4));
    }
}
