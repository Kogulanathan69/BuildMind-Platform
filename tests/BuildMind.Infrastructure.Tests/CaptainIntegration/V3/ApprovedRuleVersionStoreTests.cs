using System.Text.Json;
using BuildMind.Infrastructure.CaptainIntegration.V3;
using Xunit;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration.V3;

/// <summary>Payload gate of the approved-rule store. SYNTHETIC fixture values only (not real regulations).</summary>
public sealed class ApprovedRuleVersionStoreTests
{
    private static JsonElement Rule(string status = "APPROVED", bool synthetic = true, string category = "SETBACK_FRONT") =>
        JsonDocument.Parse($$"""
        {"schemaVersion":"bm-rule/3.0","ruleId":"SYN-SETBACK_FRONT","version":2,"category":"{{category}}","operator":">=",
         "value":3.0,"unit":"m","applicability":{"jurisdictionIds":["SYNTH-AUTHORITY-1"]},"exceptions":[],
         "source":{"documentId":"SYNTHETIC-FIXTURE","documentVersion":"test","issuingAuthority":"Synthetic","pdfPage":1,"originalText":"Synthetic."},
         "effectiveFrom":"2020-01-01","review":{"status":"{{status}}","reviewerId":"synthetic-reviewer","reviewedOn":"2026-01-01","evidenceNote":"Synthetic."},
         "publication":"UNPUBLISHED","synthetic":{{(synthetic ? "true" : "false")}}}
        """).RootElement.Clone();

    [Fact]
    public void Reads_identity_and_review_fields()
    {
        Assert.True(ApprovedRuleVersionStore.TryRead(Rule(), out var id, out var version, out var category, out var synthetic,
            out var from, out var to, out var reviewer, out var reviewedOn));
        Assert.Equal(("SYN-SETBACK_FRONT", 2, "SETBACK_FRONT", true), (id, version, category, synthetic));
        Assert.Equal(new DateOnly(2020, 1, 1), from);
        Assert.Null(to);
        Assert.Equal("synthetic-reviewer", reviewer);
        Assert.Equal(new DateOnly(2026, 1, 1), reviewedOn);
    }

    [Theory]
    [InlineData("PENDING", "SETBACK_FRONT")]
    [InlineData("APPROVED", "NOT_A_CATEGORY")]
    public void Rejects_unreviewed_or_unknown_rules(string status, string category) =>
        Assert.False(ApprovedRuleVersionStore.TryRead(Rule(status, category: category), out _, out _, out _, out _, out _, out _, out _, out _));

    [Fact]
    public void Defaults_keep_v2_and_the_8b_hold()
    {
        var options = new V3Options();
        Assert.False(options.UseV3);
        Assert.False(options.RealRuleActivationAuthorised);
        Assert.True(new V3Options { GenerationEngine = "V3" }.UseV3);
    }
}
