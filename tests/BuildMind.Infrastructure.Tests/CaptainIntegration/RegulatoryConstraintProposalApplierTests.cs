using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

public sealed class RegulatoryConstraintProposalApplierTests
{
    [Fact]
    public void Validate_accepts_well_formed_setback_document_and_rejects_invalid()
    {
        var applier = new RegulatoryConstraintProposalApplier();
        var validJson = """
            {
              "jurisdiction": "Colombo Municipal Council (Preliminary Reference)",
              "ruleSetVersion": "lk-cmc-2026-draft-1",
              "provenance": "Admin-reviewed preliminary municipal reference; not an official permit.",
              "setbacks": { "frontM": 3.0, "rearM": 3.0, "sideM": 1.5, "defaultM": 1.5 },
              "notes": "Low-rise residential preliminary envelope"
            }
            """;

        Assert.Null(applier.Validate("CREATE", "lk-cmc-res-v1", validJson));
        Assert.Equal("CONSTRAINT_KEY_INVALID", applier.Validate("CREATE", "BAD KEY!", validJson));
        Assert.Equal("CONSTRAINT_DOCUMENT_INVALID", applier.Validate("CREATE", "lk-cmc-res-v1", """{"jurisdiction":"x"}"""));
        Assert.Equal("CONSTRAINT_DOCUMENT_INVALID", applier.Validate("CREATE", "lk-cmc-res-v1", """{"jurisdiction":"x","ruleSetVersion":"1","provenance":"p","setbacks":{"frontM":-1}}"""));
    }
}
