using System.Text.Json.Serialization;

namespace Lumen.Domain;

/// <summary>A red flag's kind: one per row of the red-flag table.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FlagKind>))]
public enum FlagKind
{
    WeakenedTests,
    AntiforgeryOff,
    AuthorisationLoosened,
    OverPosting,
    GuardRemoved,
    RawOutput,
    RawSql,
    QuerySafety,
    SwallowedErrors,
    WarningsSilenced,
    DependenciesAndBuild,
    SecurityConfig,
    SecretExposed,
}
