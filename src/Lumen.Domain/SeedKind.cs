using System.Text.Json.Serialization;

namespace Lumen.Domain;

/// <summary>The kind of entry point a feature slice grows from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SeedKind>))]
public enum SeedKind
{
    RazorPage,
    WebFormsPage,
    ApiController,
    MinimalApi,
    HostedService,
    Middleware,
    Filter,
    TestOnly,
}
