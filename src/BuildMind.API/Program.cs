using BuildMind.API;
using BuildMind.API.Health;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using BuildMind.Application;
using BuildMind.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Composition root: the API project is the only place that wires layers together.
builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration)
    .AddBuildMindApiInfrastructure(builder.Configuration);
var m1AuthEnabled = builder.AddM1AuthenticationApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o => { o.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.OpenApiSecurityScheme { Type = Microsoft.OpenApi.SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", Description = "Enter JWT access token" }); o.OperationFilter<BuildMind.API.Security.M1SwaggerBearerOperationFilter>(); });
var app = builder.Build();

// D04: safe response headers first, so they are also applied to error responses.
app.UseMiddleware<SecurityHeadersMiddleware>();

// C3: safe RFC 9457 responses for unhandled exceptions and for empty 4xx/5xx responses (e.g. unknown routes).
app.UseExceptionHandler();
app.UseStatusCodePages();
if (m1AuthEnabled)
{
    app.UseRouting();
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseAuthorization();
}
// Liveness only: reports that the API process is running. It does not check MySQL, Python or RAG.
app.MapGet("/health", () => Results.Ok(new { service = "buildmind-api", status = "ok" }));

// D04 readiness (C11b): MySQL mandatory (503 when not configured/unreachable); Python/RAG Degraded until D05.
app.MapHealthChecks(Readiness.Path, new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains(Readiness.Tag),
    ResponseWriter = Readiness.WriteResponseAsync,
    ResultStatusCodes = new Dictionary<Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus, int>(Readiness.StatusCodes),
    AllowCachingResponses = false,
});

// C1: public product API under /api/v1; feature modules register IApiEndpointModule implementations.
app.MapBuildMindApiV1();
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }

app.Run();

/// <summary>Exposed so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program
{
}
