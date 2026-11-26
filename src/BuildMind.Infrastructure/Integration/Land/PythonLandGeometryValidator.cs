using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.Land.Contracts;

namespace BuildMind.Infrastructure.Integration.Land;

public sealed class PythonLandGeometryValidator(
    PythonServiceClient pythonClient) : ILandGeometryValidator
{
    public async Task<LandGeometryValidationResult> ValidateAsync(
        LandGeometryValidationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var wireRequest = new ValidationRequest(
            request.SourceCrs,
            request.CalculationCrs,
            request.Exterior,
            request.Holes);

        var response = await pythonClient.PostJsonAsync<
            ValidationRequest,
            ValidationResponse>(
                "geometry/land/validate",
                wireRequest,
                IsRecognizedResponse,
                cancellationToken);

        bool isValid = response.ValidationStatus == "VALID";

        return new LandGeometryValidationResult(
            isValid,
            response.SourceCrs,
            response.CalculationCrs,
            response.GeometryCrs,
            response.Measurements is null
                ? null
                : new LandGeometryMeasurements(
                    response.Measurements.AreaM2,
                    response.Measurements.PerimeterM),
            response.NormalizedMetricExterior,
            response.NormalizedMetricHoles,
            response.DiagnosticCode,
            response.GeoJson?.GetRawText());
    }

    private static bool IsRecognizedResponse(ValidationResponse response)
    {
        if (response.LegalBoundaryVerified ||
            response.GeometryCrs != "EPSG:4326")
        {
            return false;
        }

        if (response.ValidationStatus == "INVALID")
            return !string.IsNullOrWhiteSpace(response.DiagnosticCode);

        return response.ValidationStatus == "VALID" &&
            response.Measurements is not null &&
            double.IsFinite(response.Measurements.AreaM2) &&
            response.Measurements.AreaM2 > 0 &&
            double.IsFinite(response.Measurements.PerimeterM) &&
            response.Measurements.PerimeterM > 0;
    }

    private sealed record ValidationRequest(
        [property: JsonPropertyName("source_crs")] string SourceCrs,
        [property: JsonPropertyName("calculation_crs")] string CalculationCrs,
        [property: JsonPropertyName("exterior")] IReadOnlyList<IReadOnlyList<double>> Exterior,
        [property: JsonPropertyName("holes")] IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>> Holes);

    private sealed record Measurements(
        [property: JsonPropertyName("area_m2")] double AreaM2,
        [property: JsonPropertyName("perimeter_m")] double PerimeterM);

    private sealed record ValidationResponse(
        [property: JsonPropertyName("validation_status")] string ValidationStatus,
        [property: JsonPropertyName("source_crs")] string SourceCrs,
        [property: JsonPropertyName("calculation_crs")] string CalculationCrs,
        [property: JsonPropertyName("geometry_crs")] string GeometryCrs,
        [property: JsonPropertyName("measurements")] Measurements? Measurements,
        [property: JsonPropertyName("normalized_metric_exterior")] IReadOnlyList<IReadOnlyList<double>>? NormalizedMetricExterior,
        [property: JsonPropertyName("normalized_metric_holes")] IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>>? NormalizedMetricHoles,
        [property: JsonPropertyName("geojson")] JsonElement? GeoJson,
        [property: JsonPropertyName("diagnostic_code")] string? DiagnosticCode,
        [property: JsonPropertyName("legal_boundary_verified")] bool LegalBoundaryVerified);
}
