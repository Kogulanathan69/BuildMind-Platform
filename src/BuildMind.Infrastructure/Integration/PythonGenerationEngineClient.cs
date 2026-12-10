using System.Text.Json;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// M6 D05's private, typed Python generation transport. Reuses the shared internal-service
/// boundary (fixed destination, strict JSON, bounded responses, timeout, bulkhead, no retries).
/// This is a draft-generation engine, NOT a trusted M7 regulatory evidence provider.
/// No public generation route or job orchestrator is activated by registering this client.
/// </summary>
public sealed class PythonGenerationEngineClient : InternalServiceClient, IGenerationEngineClient
{
    private const int MaxGenerationRequestBytes = 1_048_576; // Python /plans/generate limit.
    private readonly InternalServiceOptions _python;

    public PythonGenerationEngineClient(
        HttpClient http,
        IOptions<ServicesOptions> options,
        InternalServiceBulkhead bulkhead)
        : base(http,
            (options ?? throw new ArgumentNullException(nameof(options))).Value.Python,
            PythonServiceClient.DependencyName,
            DefaultMaxResponseBytes,
            bulkhead)
    {
        _python = options.Value.Python;
    }

    public async Task<GenerationResultDto> GenerateAsync(
        GenerationInputDto input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);

        // The generic internal client supports optional authentication for /health.
        // This generation endpoint does not: no secret or unsafe transport => no network I/O.
        if (!IsEnabled || !HasSafeGenerationConfiguration())
            throw new DependencyFailureException(PythonServiceClient.DependencyName, DependencyFailureKind.Disabled);

        GenerationContractValidation.Validate(input);

        // Reject inputs that the Python endpoint cannot accept before sending any bytes.
        // The actual HTTP serialization is performed by the shared hardened JSON client.
        byte[] serialized;
        try
        {
            serialized = JsonSerializer.SerializeToUtf8Bytes(input, GenerationContractJson.StrictOptions);
        }
        catch (JsonException)
        {
            throw new GenerationContractException();
        }
        if (serialized.Length > MaxGenerationRequestBytes)
            throw new GenerationContractException();

        return await PostJsonAsync<GenerationInputDto, GenerationResultDto>(
            "plans/generate",
            input,
            result => IsBoundValidResult(result, input),
            cancellationToken).ConfigureAwait(false);
    }

    private bool HasSafeGenerationConfiguration()
    {
        var token = _python.AuthToken;
        if (!_python.Enabled ||
            _python.TimeoutSeconds is < InternalServiceOptions.MinTimeoutSeconds or > InternalServiceOptions.MaxTimeoutSeconds ||
            token is null ||
            token.Length is < InternalServiceOptions.MinAuthTokenLength or > InternalServiceOptions.MaxAuthTokenLength ||
            token.Contains(',') || // Python token rotation uses comma as a separator.
            token.Any(c => c is <= ' ' or >= (char)127))
            return false;

        // Internal tokens must not be transmitted over plaintext network connections.
        return Uri.TryCreate(_python.BaseUrl, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps ||
                (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
    }

    private static bool IsBoundValidResult(GenerationResultDto result, GenerationInputDto input)
    {
        try
        {
            GenerationContractValidation.Validate(result);
        }
        catch (Exception error) when (error is GenerationContractException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return false;
        }

        if (result.ProjectId != input.ProjectId ||
            result.LandRevisionId != input.LandRevisionId ||
            result.RequirementsRevisionId != input.RequirementsRevisionId ||
            result.Seed != input.Seed)
            return false;

        // These are consistency checks on *reported* draft generation metadata.
        // M1/M2/M4/M5/M7 authority must be independently resolved before any protected mutation.
        return result.Outcome != GenerationOutcomes.Success ||
               (input.RegulatoryEvidence.Status == RegulatoryEvidenceStatuses.Reviewed &&
                result.Alternatives.All(alt =>
                    alt.Validation.RuleSetVersion == input.RegulatoryEvidence.RuleSetVersion));
    }
}
