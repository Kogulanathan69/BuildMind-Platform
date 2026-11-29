using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Integration;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

public sealed class RegulationExtractionWorkflowTests
{
    [Fact]
    public void RagServiceClient_rejects_any_extraction_payload_claiming_verified_or_active()
    {
        var validPkg = JsonSerializer.Deserialize<RagServiceClient.WireExtractionPackage>("""
        {
          "jobId": "ext-1234567890abcdef",
          "documentId": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "documentName": "synthetic.pdf",
          "synthetic": true,
          "legalStatusVerified": false,
          "active": false,
          "reviewSummary": { "pendingReviewCount": 1, "quarantinedCount": 0, "conflictCount": 0, "duplicateCount": 0 },
          "candidates": [
            {
              "ruleId": "CAND-1",
              "category": "REG-02",
              "ruleType": "REAR_SETBACK",
              "description": "Synthetic rear setback",
              "constraint": { "operator": ">=", "value": 3.0, "unit": "m" },
              "originalMeasurement": { "value": 3.0, "unit": "metres" },
              "applicability": { "jurisdictionId": "Synthetic North", "jurisdictionStatus": "DOCUMENT_SUPPORTED", "conditions": [] },
              "source": { "documentId": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "documentName": "synthetic.pdf", "pdfPage": 1, "originalText": "3 metres" },
              "reviewStatus": "PENDING",
              "legalStatusVerified": false,
              "active": false
            }
          ]
        }
        """);
        Assert.True(RagServiceClient.IsValidExtractionPackage(validPkg));

        var spoofedVerified = JsonSerializer.Deserialize<RagServiceClient.WireExtractionPackage>("""
        {
          "jobId": "ext-1234567890abcdef",
          "documentId": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "legalStatusVerified": true,
          "active": false,
          "reviewSummary": { "pendingReviewCount": 0, "quarantinedCount": 0, "conflictCount": 0, "duplicateCount": 0 },
          "candidates": []
        }
        """);
        Assert.False(RagServiceClient.IsValidExtractionPackage(spoofedVerified));
    }

    [Fact]
    public void RegulatoryConstraintProposalApplier_accepts_extended_rule_set_without_setbacks()
    {
        var applier = new RegulatoryConstraintProposalApplier();
        var payload = JsonSerializer.Serialize(new
        {
            jurisdiction = "Synthetic North Council",
            ruleSetVersion = "syn-rules-v2",
            provenance = "Synthetic Gazette p.1 (ref:SYN-2026-001)",
            maxPlotCoveragePercent = 65.0,
            maxFloorAreaRatio = 2.0,
            maxBuildingHeightM = 15.0,
            maxFloors = 3,
            synthetic = true,
        });

        Assert.Null(applier.Validate("CREATE", "syn-north-v2", payload));

        var invalidCoverage = JsonSerializer.Serialize(new
        {
            jurisdiction = "Synthetic North Council",
            ruleSetVersion = "syn-bad",
            provenance = "Synthetic Gazette",
            maxPlotCoveragePercent = 150.0,
        });
        Assert.Equal("CONSTRAINT_DOCUMENT_INVALID", applier.Validate("CREATE", "syn-bad", invalidCoverage));
    }

    [Fact]
    public void RegulatoryConstraintProposalApplier_accepts_retire_and_extended_constraints()
    {
        var applier = new RegulatoryConstraintProposalApplier();
        var payload = JsonSerializer.Serialize(new
        {
            jurisdiction = "Synthetic South Council",
            ruleSetVersion = "syn-ext-v1",
            provenance = "Synthetic Gazette p.4",
            minPlotAreaM2 = 150.0,
            minStaircaseWidthM = 0.9,
            minParkingSpaces = 1,
            minRoomAreasM2 = new Dictionary<string, double> { ["bedroom"] = 9.0 },
            requireNaturalLightingWindow = true,
            synthetic = true,
        });

        Assert.Null(applier.Validate("CREATE", "syn-south-ext", payload));
        Assert.Null(applier.Validate("DELETE", "syn-south-ext", "null"));
    }
}
