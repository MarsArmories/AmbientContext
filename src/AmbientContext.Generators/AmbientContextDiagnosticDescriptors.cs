using Microsoft.CodeAnalysis;

namespace AmbientContext.Generators;

internal static class AmbientContextDiagnosticDescriptors
{
    public static readonly DiagnosticDescriptor InvalidName = new(
        "MAACGEN001",
        "Invalid ambient context name",
        "Ambient context name '{0}' must be a valid non-escaped C# identifier",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DuplicateName = new(
        "MAACGEN002",
        "Duplicate ambient context name",
        "Ambient context name '{0}' is declared more than once; names that differ only by case count as the same name",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NullableValueType = new(
        "MAACGEN003",
        "Nullable value type is unsupported",
        "Ambient context '{0}' cannot use nullable value type '{1}'",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedValueType = new(
        "MAACGEN004",
        "Ambient context value type is unsupported",
        "Ambient context '{0}' cannot use unsupported value type '{1}'",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnresolvedValueType = new(
        "MAACGEN005",
        "Could not resolve ambient context value type",
        "Ambient context '{0}' value type could not be resolved",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidNamespace = new(
        "MAACGEN006",
        "Invalid ambient context namespace",
        "Namespace '{0}' for ambient context '{1}' must be a valid C# namespace",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor OpenGenericValueType = new(
        "MAACGEN007",
        "Open generic ambient context value type is unsupported",
        "Ambient context '{0}' cannot use open generic value type '{1}'",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor GeneratedNameCollision = new(
        "MAACGEN008",
        "Generated ambient context name collision",
        "AmbientContext cannot generate '{0}' because that type already exists or is generated for another ambient context",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DuplicateRegistration = new(
        "MAACGEN009",
        "Duplicate aggregate registration declaration",
        "AmbientContextRegistrationAttribute may only be declared once per assembly",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRegistrationName = new(
        "MAACGEN010",
        "Invalid aggregate registration method name",
        "Aggregate registration method name '{0}' must be a valid non-escaped C# identifier",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RegistrationNameCollision = new(
        "MAACGEN011",
        "Aggregate registration method name collision",
        "Aggregate registration method name '{0}' conflicts with a generated per-context registration method",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor PublicContextWithNonPublicValueType = new(
        "MAACGEN012",
        "Public ambient context exposes a value type that is not public",
        "Ambient context '{0}' is declared with public accessibility, but value type '{1}' is not public",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRegistrationNamespace = new(
        "MAACGEN013",
        "Invalid aggregate registration namespace",
        "Namespace '{0}' for aggregate registration method '{1}' must be a valid C# namespace",
        "AmbientContext",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DeclaredByReferencedAssembly = new(
        "MAACGEN014",
        "Ambient context is also declared by a referenced assembly",
        "Ambient context '{0}' is also declared by referenced assembly '{1}'; the two are separate contexts that do not share values, so use the interfaces from one declaration",
        "AmbientContext",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);
}
