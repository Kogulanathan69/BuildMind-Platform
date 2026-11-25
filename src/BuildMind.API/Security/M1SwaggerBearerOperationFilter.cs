using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BuildMind.API.Security;

public sealed class M1SwaggerBearerOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        if (metadata is null) return;
        if (metadata.OfType<IAllowAnonymous>().Any()) return;
        if (!metadata.OfType<IAuthorizeData>().Any()) return;
        operation.Security = new List<OpenApiSecurityRequirement>
        {
            new() { [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = new List<string>() }
        };
    }
}
