using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

using CloudTask.Api.Auth;
using CloudTask.Api.Endpoints;
using CloudTask.Application.Common;
using CloudTask.Domain.Organizations;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;

using Scalar.AspNetCore;

namespace CloudTask.Api.OpenApi;

/// <summary>
/// The OpenAPI document (<c>/openapi/v1.json</c>), generated from the endpoints at runtime, and an
/// interactive reference page (<c>/docs</c>). Both are anonymous: they describe a public API and
/// contain no data. <c>ApiDocumentation:Enabled=false</c> turns them off.
/// </summary>
internal static partial class ApiDocumentation
{
    public const string DocumentPath = "/openapi/v1.json";
    public const string ReferencePath = "/docs";

    /// <summary>
    /// Content Security Policy for the reference page only. Its scripts and styles are served by this
    /// API (no CDN). The one inline script, which passes the page its configuration, runs only with
    /// the nonce Scalar generates for this response, so an injected script would not.
    /// <c>connect-src 'self'</c> lets "try it" requests reach this API and nothing else. Styles stay
    /// inline-capable because the page's framework injects them at runtime; a style cannot run code.
    /// Without a nonce (the page's own script and style files), no inline script may run at all.
    /// </summary>
    public static string ReferenceContentSecurityPolicy(HttpContext context)
    {
        var nonce = context.Items[ScalarOptions.NonceHttpContextItemKey] as string;
        var scripts = nonce is null ? "'self'" : $"'self' 'nonce-{nonce}'";
        return $"default-src 'none'; script-src {scripts}; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data:; font-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; " +
            "base-uri 'none'; form-action 'none'";
    }

    private const string BearerScheme = "Bearer";
    private const string ProblemDetailsSchema = "ProblemDetails";
    private const string ValidationProblemSchema = "HttpValidationProblemDetails";
    private static readonly NullabilityInfoContext Nullability = new();

    public static IServiceCollection AddApiDocumentation(this IServiceCollection services) =>
        services.AddOpenApi("v1", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                DescribeDocument(document);
                DeclareRouteParameters(document);
                return Task.CompletedTask;
            });
            options.AddSchemaTransformer(DescribePartialUpdateFieldsAsync);
            options.AddOperationTransformer(DescribeOperationAsync);
        });

    public static WebApplication MapApiDocumentation(this WebApplication app)
    {
        if (!app.Configuration.GetValue("ApiDocumentation:Enabled", defaultValue: true))
        {
            return app;
        }

        app.MapOpenApi(DocumentPath).AllowAnonymous();
        app.MapScalarApiReference(ReferencePath, scalar => scalar
                .WithTitle("CloudTask API")
                .WithOpenApiRoutePattern(DocumentPath)
                .AddPreferredSecuritySchemes(BearerScheme)
                .WithNonce()
                .HideDeveloperTools()
                .HideClientButton()
                .DisableAgent()
                .DisableTelemetry())
            .AllowAnonymous();

        return app;
    }

    public static bool IsReferencePage(PathString path) => path.StartsWithSegments(ReferencePath);

    private static void DescribeDocument(OpenApiDocument document)
    {
        document.Info = new OpenApiInfo
        {
            Title = "CloudTask API",
            Version = "v1",
            Description =
                "Multi-tenant task management. Sign in with `POST /api/v1/auth/login` and send the access " +
                "token as `Authorization: Bearer <token>`. Errors are RFC 9457 Problem Details with a `traceId`. " +
                "Under `/organizations/{orgId}`, a caller who is not a member gets 404, exactly like an unknown " +
                "organization, and a member whose role is too low gets 403. Every status code is described in " +
                "docs/API.md.",
            License = new OpenApiLicense { Name = "MIT" },
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Access token from POST /api/v1/auth/login (valid 15 minutes).",
        };

        // PatchField<T> is described as plain T where it is used (see below); drop the empty wrappers.
        if (document.Components.Schemas is { } schemas)
        {
            foreach (var name in schemas.Keys.Where(name => name.StartsWith("PatchFieldOf", StringComparison.Ordinal)).ToList())
            {
                schemas.Remove(name);
            }
        }
    }

    /// <summary>
    /// Route values the handler does not bind itself (such as <c>{orgId}</c>, read by the
    /// authorization policy) are missing from the generated operation, which makes the document
    /// invalid: OpenAPI requires every path template variable to be declared.
    /// </summary>
    private static void DeclareRouteParameters(OpenApiDocument document)
    {
        foreach (var (path, item) in document.Paths)
        {
            var names = RouteParameterPattern().Matches(path).Select(match => match.Groups[1].Value).ToList();
            foreach (var operation in (IEnumerable<OpenApiOperation>?)item.Operations?.Values ?? [])
            {
                operation.Parameters ??= [];
                foreach (var name in names.Where(name => !operation.Parameters.Any(p => p.In == ParameterLocation.Path && p.Name == name)))
                {
                    operation.Parameters.Insert(0, new OpenApiParameter
                    {
                        Name = name,
                        In = ParameterLocation.Path,
                        Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                    });
                }
            }
        }
    }

    /// <summary>
    /// <see cref="PatchField{T}"/> has its own JSON converter, so the generator cannot see inside
    /// it and marks it as required. On the wire it is just the value: optional, and nullable where
    /// <c>null</c> clears the field.
    /// </summary>
    private static async Task DescribePartialUpdateFieldsAsync(
        OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (schema.Properties is null)
        {
            return;
        }

        foreach (var property in context.JsonTypeInfo.Properties)
        {
            if (!property.PropertyType.IsGenericType || property.PropertyType.GetGenericTypeDefinition() != typeof(PatchField<>))
            {
                continue;
            }

            var valueType = property.PropertyType.GetGenericArguments()[0];
            var valueSchema = await context.GetOrCreateSchemaAsync(valueType, null, cancellationToken);
            schema.Properties[property.Name] = AllowsNull(property, valueType) ? Nullable(valueSchema) : valueSchema;
            schema.Required?.Remove(property.Name);
        }
    }

    private static bool AllowsNull(System.Text.Json.Serialization.Metadata.JsonPropertyInfo property, Type valueType)
    {
        if (System.Nullable.GetUnderlyingType(valueType) is not null)
        {
            return true;
        }

        return property.AttributeProvider is PropertyInfo info
            && Nullability.Create(info).GenericTypeArguments is [{ ReadState: NullabilityState.Nullable }];
    }

    private static OpenApiSchema Nullable(IOpenApiSchema schema) => schema switch
    {
        OpenApiSchema inline => WithNull(inline),
        _ => new OpenApiSchema { OneOf = [schema, new OpenApiSchema { Type = JsonSchemaType.Null }] },
    };

    private static OpenApiSchema WithNull(OpenApiSchema schema)
    {
        schema.Type |= JsonSchemaType.Null;
        return schema;
    }

    /// <summary>
    /// Security requirement, camelCase query parameter names (binding is case-insensitive; the
    /// generator uses the C# property names) and the error responses that follow from the
    /// endpoint's own metadata, so the document never promises a status code the endpoint can't return.
    /// </summary>
    private static async Task DescribeOperationAsync(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;

        foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
        {
            if (parameter.In == ParameterLocation.Query && parameter.Name is { } name)
            {
                parameter.Name = JsonNamingPolicy.CamelCase.ConvertName(name);
            }
        }

        operation.Responses ??= [];
        if (metadata.OfType<ValidatedRequestMetadata>().Any())
        {
            await AddProblemAsync(operation, context, "400", "The request is invalid; `errors` lists each field.", validation: true, cancellationToken);
        }

        if (!metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(BearerScheme, context.Document)] = [],
            });
            await AddProblemAsync(operation, context, "401", "Missing, invalid or expired access token.", validation: false, cancellationToken);
        }

        var minimumRole = metadata.OfType<IAuthorizeData>()
            .Select(data => RoleOf(data.Policy))
            .Where(role => role is not null)
            .Max();
        if (minimumRole is { } role)
        {
            if (role > Role.Viewer)
            {
                await AddProblemAsync(operation, context, "403", $"Requires the {role} role or higher in the organization.", validation: false, cancellationToken);
            }

            await AddProblemAsync(operation, context, "404", "Not found, or the caller is not a member of the organization.", validation: false, cancellationToken);
        }

        if (metadata.OfType<EnableRateLimitingAttribute>().Any())
        {
            await AddProblemAsync(operation, context, "429", "Too many requests from this address; see `Retry-After`.", validation: false, cancellationToken);
        }
    }

    private static Role? RoleOf(string? policy) =>
        Enum.GetValues<Role>().Where(role => OrganizationPolicies.For(role) == policy).Select(role => (Role?)role).FirstOrDefault();

    private static async Task AddProblemAsync(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, string status, string description, bool validation, CancellationToken cancellationToken)
    {
        if (operation.Responses!.ContainsKey(status) || context.Document is not { } document)
        {
            return;
        }

        var (id, type) = validation
            ? (ValidationProblemSchema, typeof(HttpValidationProblemDetails))
            : (ProblemDetailsSchema, typeof(ProblemDetails));
        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        if (!document.Components.Schemas.ContainsKey(id))
        {
            document.AddComponent(id, await context.GetOrCreateSchemaAsync(type, null, cancellationToken));
        }

        operation.Responses[status] = new OpenApiResponse
        {
            Description = description,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/problem+json"] = new() { Schema = new OpenApiSchemaReference(id, document) },
            },
        };
    }

    [GeneratedRegex(@"\{([A-Za-z0-9_]+)(?::[^}]*)?\}")]
    private static partial Regex RouteParameterPattern();
}