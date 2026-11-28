using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;

namespace BuildMind.Application.Features.Generation.Services;

/// <summary>Deterministic 64-hex SHA-256 fingerprint over the validated generation input snapshot.</summary>
public static class GenerationInputFingerprint
{
    public static string Compute(GenerationInputDto input)
    {
        ArgumentNullException.ThrowIfNull(input);
        GenerationContractValidation.Validate(input);
        var json = JsonSerializer.Serialize(input, GenerationContractJson.StrictOptions);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexStringLower(hash);
    }
}
