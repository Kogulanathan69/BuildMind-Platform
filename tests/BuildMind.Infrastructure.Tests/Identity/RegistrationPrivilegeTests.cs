using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BuildMind.Infrastructure.Tests.Support;
using Xunit;

namespace BuildMind.Infrastructure.Tests.Identity;

/// <summary>Public registration can only ever create a customer: privilege-shaped fields in the body are inert.</summary>
public sealed class RegistrationPrivilegeTests
{
    private static JsonElement Payload(string jwt)
    {
        var part = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        part = part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=');
        return JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(part))).RootElement.Clone();
    }

    [Fact]
    public async Task Registration_bodies_carrying_privileged_fields_still_create_a_plain_customer()
    {
        var store = new InMemoryM1Store();
        await using var factory = M1ApiIntegrationTests.CreateFactory(store);
        using var client = factory.CreateClient();

        using var register = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "mallory@example.invalid", password = M1ApiIntegrationTests.Password,
            role = "ADMIN", roles = new[] { "ADMIN", "STAFF", "ARCHITECT" }, isAdmin = true, permissions = new[] { "*" },
            claims = new { role = "ADMIN" }, modules = new[] { "ALL" },
        });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var body = await register.Content.ReadAsStringAsync();
        Assert.DoesNotContain("ADMIN", body, StringComparison.OrdinalIgnoreCase);

        using var login = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { email = "mallory@example.invalid", password = M1ApiIntegrationTests.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        var claims = Payload(token).EnumerateObject().Select(p => p.Name.ToLowerInvariant()).ToArray();
        Assert.DoesNotContain(claims, c => c.Contains("role") || c.Contains("admin") || c.Contains("permission") || c.Contains("module"));
        Assert.DoesNotContain("ADMIN", Payload(token).GetRawText(), StringComparison.OrdinalIgnoreCase);
    }
}
