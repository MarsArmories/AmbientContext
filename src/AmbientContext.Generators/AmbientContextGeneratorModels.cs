using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace AmbientContext.Generators;

// These models are the generator's cached state. They hold only strings and value types: a Compilation, symbol,
// syntax node, or Location kept here would never compare equal between runs, and would keep the whole
// compilation alive for as long as the IDE caches the pipeline.

/// <summary>
/// Everything the generator emits for one compilation.
/// </summary>
internal sealed record GenerationModel(
    EquatableArray<AmbientContextModel> Contexts,
    AmbientContextRegistrationModel? Registration,
    EquatableArray<DiagnosticModel> Diagnostics)
{
    public static readonly GenerationModel Empty = new(default, null, default);
}

/// <summary>
/// One declared ambient context that passed validation.
/// </summary>
internal sealed record AmbientContextModel(
    string Name,
    string Namespace,
    string ValueTypeName,
    bool IsValueType,
    bool IsPublic,
    bool IsRegistrationPublic);

/// <summary>
/// The opt-in aggregate registration method for the assembly.
/// </summary>
internal sealed record AmbientContextRegistrationModel(
    string MethodName,
    string? Namespace,
    bool HasHostBuilder,
    bool HasHostApplicationBuilder)
{
    public string ServiceCollectionExtensionsName => $"{MethodName}ServiceCollectionExtensions";

    public string HostBuilderExtensionsName => $"{MethodName}HostBuilderExtensions";

    // By default the extension classes sit beside the types they extend, so the methods are found without an
    // extra using directive. A declared namespace replaces both.
    public string ServiceCollectionNamespace => Namespace ?? "Microsoft.Extensions.DependencyInjection";

    public string HostingNamespace => Namespace ?? "Microsoft.Extensions.Hosting";
}

/// <summary>
/// A diagnostic described by value, turned into a <see cref="Diagnostic"/> only when it is reported.
/// </summary>
internal sealed record DiagnosticModel(
    DiagnosticDescriptor Descriptor,
    LocationModel? Location,
    EquatableArray<string> Arguments)
{
    public Diagnostic ToDiagnostic()
    {
        var arguments = new object[Arguments.Count];
        var index = 0;

        foreach (var argument in Arguments)
        {
            arguments[index++] = argument;
        }

        return Diagnostic.Create(Descriptor, Location?.ToLocation(), arguments);
    }
}

/// <summary>
/// A source position described by value.
/// </summary>
internal sealed record LocationModel(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan)
{
    public static LocationModel? From(Location? location)
    {
        return location?.SourceTree is { } tree
            ? new LocationModel(tree.FilePath, location.SourceSpan, location.GetLineSpan().Span)
            : null;
    }

    public Location ToLocation()
    {
        return Location.Create(FilePath, TextSpan, LineSpan);
    }
}
