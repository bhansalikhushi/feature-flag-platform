using FeatureFlags.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace FeatureFlags.Api;

/// <summary>
/// The OpenAPI document and an interactive page for it. On in development; elsewhere only with ApiDocs:Enabled.
/// </summary>
public static class ApiDocs
{
    private const string Bearer = "Bearer";
    private const string ApiKey = "ApiKey";

    public static void AddApiDocs(this WebApplicationBuilder builder) => builder.Services.AddOpenApi(o =>
    {
        o.AddDocumentTransformer((document, _, _) =>
        {
            // Runs after the operation transformers: drop the default heading, which nothing uses now.
            var used = document.Paths.Values.SelectMany(p => p.Operations?.Values.AsEnumerable() ?? [])
                .SelectMany(op => op.Tags?.AsEnumerable() ?? []).Select(t => t.Name).ToHashSet();
            document.Tags = document.Tags?.Where(t => used.Contains(t.Name)).ToHashSet();

            document.Info.Title = "Feature Flag Platform";
            document.Info.Description = "Start with POST /v1/auth/register, copy the token from the response, "
                + "then press Authorize and paste it under Bearer. To evaluate a flag, create an API key "
                + "and paste it under ApiKey.";
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
            {
                [Bearer] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" },
                [ApiKey] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = ApiKeyHandler.Header,
                },
            };
            return Task.CompletedTask;
        });

        // Each operation says which credential it takes, so the page sends the right one.
        o.AddOperationTransformer((operation, context, _) =>
        {
            var group = Group(context.Description.RelativePath ?? "");
            context.Document!.Tags ??= new HashSet<OpenApiTag>();
            context.Document.Tags.Add(new OpenApiTag { Name = group });
            operation.Tags = new HashSet<OpenApiTagReference> { new(group, context.Document) };

            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            if (metadata.OfType<IAllowAnonymous>().Any()) return Task.CompletedTask;

            var scheme = metadata.OfType<IAuthorizeData>().Any(a => a.Policy == Policies.Evaluate) ? ApiKey : Bearer;
            operation.Security = [new() { [new OpenApiSecuritySchemeReference(scheme, context.Document)] = [] }];
            return Task.CompletedTask;
        });
    });

    // The page's headings. Most specific first: paths nest inside one another.
    private static string Group(string path) =>
        path.StartsWith("v1/auth") ? "Auth"
        : path.StartsWith("v1/flags/evaluate") ? "Evaluation"
        : path.EndsWith("/history") || path.EndsWith("/audit") ? "Audit"
        : path.Contains("/api-keys") ? "API keys"
        : path.Contains("/flags") ? "Flags"
        : path.Contains("/environments") ? "Environments"
        : path.Contains("/projects") ? "Projects"
        : path.Contains("/users") ? "Users"
        : "Organizations";

    /// <summary>Must run before authentication: the fallback policy would otherwise block the page's files.</summary>
    public static void UseApiDocs(this WebApplication app)
    {
        if (!(app.Configuration.GetValue<bool?>("ApiDocs:Enabled") ?? app.Environment.IsDevelopment())) return;

        app.MapOpenApi().AllowAnonymous();
        app.UseSwaggerUI(o =>
        {
            o.SwaggerEndpoint("/openapi/v1.json", "Feature Flag Platform");
            o.DocumentTitle = "Feature Flag Platform API";
        });
        app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();
    }
}
