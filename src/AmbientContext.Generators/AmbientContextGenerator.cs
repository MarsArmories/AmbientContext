using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace AmbientContext.Generators;

/// <summary>
/// Generates named ambient context APIs from assembly-level declarations.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class AmbientContextGenerator : IIncrementalGenerator
{
    /// <summary>
    /// The tracking name of the pipeline step that produces the generation model.
    /// </summary>
    internal const string ModelStepName = "AmbientContextModel";

    private const string AttributeMetadataName = "AmbientContext.Abstractions.AmbientContextAttribute";
    private const string RegistrationAttributeMetadataName =
        "AmbientContext.Abstractions.AmbientContextRegistrationAttribute";
    private const string DefaultNamespace = "AmbientContext.Generated";

    // Values of AmbientContext.Abstractions.AmbientContextAccessibility.
    private const int AccessibilityAuto = 0;
    private const int AccessibilityPublic = 1;
    private const int AccessibilityInternal = 2;

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var rootNamespace = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) => GetRootNamespace(options));

        // Validation needs the whole compilation (assembly attributes, existing type names), so this step runs
        // for every compilation. Its result is compared by value, so the source output below only runs again
        // when a declaration or a diagnostic actually changes, not on every keystroke.
        var model = context.CompilationProvider
            .Combine(rootNamespace)
            .Select(static (source, cancellationToken) => Collect(source.Left, source.Right, cancellationToken))
            .WithTrackingName(ModelStepName);

        context.RegisterSourceOutput(model, static (sourceProductionContext, generation) =>
        {
            foreach (var diagnostic in generation.Diagnostics)
            {
                sourceProductionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            foreach (var ambientContext in generation.Contexts)
            {
                sourceProductionContext.AddSource(
                    $"AmbientContext_{ambientContext.Name}.g.cs",
                    SourceText.From(AmbientContextSourceWriter.WriteContext(ambientContext), Encoding.UTF8));
            }

            if (generation.Registration is not null && generation.Contexts.Count > 0)
            {
                sourceProductionContext.AddSource(
                    "AmbientContext_Registration.g.cs",
                    SourceText.From(
                        AmbientContextSourceWriter.WriteRegistration(generation.Contexts, generation.Registration),
                        Encoding.UTF8));
            }
        });
    }

    private static GenerationModel Collect(
        Compilation compilation,
        string rootNamespace,
        CancellationToken cancellationToken)
    {
        var attributeSymbol = compilation.GetTypeByMetadataName(AttributeMetadataName);

        if (attributeSymbol is null)
        {
            return GenerationModel.Empty;
        }

        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticModel>();
        var declarations = new List<Declaration>();

        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeSymbol))
            {
                continue;
            }

            var location = LocationModel.From(GetLocation(attribute, cancellationToken));

            if (TryCreateContext(attribute, rootNamespace, location, diagnostics) is { } context)
            {
                declarations.Add(new Declaration(context, location));
            }
        }

        var contexts = RejectCollisions(compilation, declarations, diagnostics);
        ReportDeclarationsInReferences(compilation, attributeSymbol, declarations, contexts, diagnostics);
        var registration = CollectRegistration(compilation, contexts, diagnostics, cancellationToken);

        return new GenerationModel(
            new EquatableArray<AmbientContextModel>(contexts),
            registration,
            new EquatableArray<DiagnosticModel>(diagnostics.ToImmutable()));
    }

    private static AmbientContextModel? TryCreateContext(
        AttributeData attribute,
        string rootNamespace,
        LocationModel? location,
        ImmutableArray<DiagnosticModel>.Builder diagnostics)
    {
        var valueType = attribute.ConstructorArguments.Length > 0
            ? attribute.ConstructorArguments[0].Value as ITypeSymbol
            : null;
        var name = attribute.ConstructorArguments.Length > 1
            ? attribute.ConstructorArguments[1].Value as string
            : null;
        var targetNamespace = GetNamedArgument(attribute, "Namespace") is string { } declaredNamespace &&
            !string.IsNullOrWhiteSpace(declaredNamespace)
                ? declaredNamespace
                : rootNamespace;

        if (!IsComposableIdentifier(name))
        {
            Report(AmbientContextDiagnosticDescriptors.InvalidName, name ?? string.Empty);
            return null;
        }

        if (!IsValidNamespace(targetNamespace))
        {
            Report(AmbientContextDiagnosticDescriptors.InvalidNamespace, targetNamespace, name!);
            return null;
        }

        if (valueType is null || valueType.TypeKind == TypeKind.Error)
        {
            Report(AmbientContextDiagnosticDescriptors.UnresolvedValueType, name!);
            return null;
        }

        if (IsNullableValueType(valueType))
        {
            Report(AmbientContextDiagnosticDescriptors.NullableValueType, name!, valueType.ToDisplayString());
            return null;
        }

        if (ContainsTypeParameter(valueType))
        {
            Report(AmbientContextDiagnosticDescriptors.OpenGenericValueType, name!, valueType.ToDisplayString());
            return null;
        }

        if (IsUnsupported(valueType))
        {
            Report(AmbientContextDiagnosticDescriptors.UnsupportedValueType, name!, valueType.ToDisplayString());
            return null;
        }

        // The enum is read by its underlying value: the generator cannot reference the attribute assembly.
        var accessibility = GetNamedArgument(attribute, "Accessibility") as int? ?? AccessibilityAuto;
        var valueTypeIsPublic = IsPublic(valueType);

        if (accessibility == AccessibilityPublic && !valueTypeIsPublic)
        {
            Report(
                AmbientContextDiagnosticDescriptors.PublicContextWithNonPublicValueType,
                name!,
                valueType.ToDisplayString());
            return null;
        }

        return new AmbientContextModel(
            name!,
            targetNamespace,
            valueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            valueType.IsValueType,
            IsPublic: accessibility != AccessibilityInternal && valueTypeIsPublic,
            IsRegistrationPublic: accessibility != AccessibilityInternal);

        void Report(DiagnosticDescriptor descriptor, params string[] arguments)
        {
            diagnostics.Add(CreateDiagnostic(descriptor, location, arguments));
        }
    }

    private static ImmutableArray<AmbientContextModel> RejectCollisions(
        Compilation compilation,
        List<Declaration> declarations,
        ImmutableArray<DiagnosticModel>.Builder diagnostics)
    {
        // Names that differ only by case are rejected too: each context gets a generated file named after it,
        // and both the compiler's generated-file names and Windows file systems ignore case.
        var duplicateNames = new HashSet<string>(
            declarations
                .GroupBy(static declaration => declaration.Context.Name, StringComparer.OrdinalIgnoreCase)
                .Where(static group => group.Count() > 1)
                .SelectMany(static group => group.Select(static declaration => declaration.Context.Name)),
            StringComparer.Ordinal);

        var uniquelyNamed = new List<Declaration>();

        foreach (var declaration in declarations)
        {
            if (duplicateNames.Contains(declaration.Context.Name))
            {
                diagnostics.Add(CreateDiagnostic(
                    AmbientContextDiagnosticDescriptors.DuplicateName,
                    declaration.Location,
                    declaration.Context.Name));
                continue;
            }

            uniquelyNamed.Add(declaration);
        }

        // Two differently named contexts can still produce the same type, for example "Foo" and "IFoo" both
        // produce IFooAccessor. Count how many contexts want each fully qualified type name.
        var generatedNameCounts = uniquelyNamed
            .SelectMany(static declaration => GetGeneratedTypeNames(declaration.Context))
            .GroupBy(static typeName => typeName, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);

        var contexts = ImmutableArray.CreateBuilder<AmbientContextModel>();

        foreach (var declaration in uniquelyNamed)
        {
            // Only types declared in this assembly collide with generated code. A type of the same name in a
            // referenced assembly, such as another library's internal marker, lives in a different assembly
            // and never conflicts.
            var collision = GetGeneratedTypeNames(declaration.Context).FirstOrDefault(typeName =>
                generatedNameCounts[typeName] > 1 ||
                compilation.Assembly.GetTypeByMetadataName(typeName) is not null);

            if (collision is not null)
            {
                diagnostics.Add(CreateDiagnostic(
                    AmbientContextDiagnosticDescriptors.GeneratedNameCollision,
                    declaration.Location,
                    collision));
                continue;
            }

            contexts.Add(declaration.Context);
        }

        // A stable order keeps the aggregate registration file identical between runs.
        contexts.Sort(static (left, right) =>
        {
            var byNamespace = StringComparer.Ordinal.Compare(left.Namespace, right.Namespace);
            return byNamespace != 0 ? byNamespace : StringComparer.Ordinal.Compare(left.Name, right.Name);
        });

        return contexts.ToImmutable();
    }

    /// <summary>
    /// Warns about a context that a referenced assembly declares under the same name. Each assembly gets its
    /// own marker type, so the two never share a value, which is rarely what the second declaration intended.
    /// </summary>
    private static void ReportDeclarationsInReferences(
        Compilation compilation,
        INamedTypeSymbol attributeSymbol,
        List<Declaration> declarations,
        ImmutableArray<AmbientContextModel> contexts,
        ImmutableArray<DiagnosticModel>.Builder diagnostics)
    {
        if (contexts.IsEmpty)
        {
            return;
        }

        var abstractionsName = attributeSymbol.ContainingAssembly.Name;

        foreach (var reference in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            // Reading assembly attributes decodes metadata, so skip the many assemblies, such as the whole
            // framework, that cannot carry the attribute because they do not reference its assembly.
            if (!reference.Modules.Any(module =>
                module.ReferencedAssemblies.Any(identity => identity.Name == abstractionsName)))
            {
                continue;
            }

            foreach (var attribute in reference.GetAttributes())
            {
                if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeSymbol) ||
                    attribute.ConstructorArguments.Length < 2 ||
                    attribute.ConstructorArguments[1].Value is not string referencedName)
                {
                    continue;
                }

                foreach (var declaration in declarations)
                {
                    if (declaration.Context.Name == referencedName && contexts.Contains(declaration.Context))
                    {
                        diagnostics.Add(CreateDiagnostic(
                            AmbientContextDiagnosticDescriptors.DeclaredByReferencedAssembly,
                            declaration.Location,
                            referencedName,
                            reference.Name));
                    }
                }
            }
        }
    }

    private static AmbientContextRegistrationModel? CollectRegistration(
        Compilation compilation,
        ImmutableArray<AmbientContextModel> contexts,
        ImmutableArray<DiagnosticModel>.Builder diagnostics,
        CancellationToken cancellationToken)
    {
        var registrationAttributeSymbol = compilation.GetTypeByMetadataName(RegistrationAttributeMetadataName);

        if (registrationAttributeSymbol is null)
        {
            return null;
        }

        var attributes = compilation.Assembly.GetAttributes()
            .Where(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, registrationAttributeSymbol))
            .ToArray();

        if (attributes.Length == 0)
        {
            return null;
        }

        if (attributes.Length > 1)
        {
            foreach (var attribute in attributes)
            {
                diagnostics.Add(CreateDiagnostic(
                    AmbientContextDiagnosticDescriptors.DuplicateRegistration,
                    LocationModel.From(GetLocation(attribute, cancellationToken))));
            }

            return null;
        }

        var registrationAttribute = attributes[0];
        var location = LocationModel.From(GetLocation(registrationAttribute, cancellationToken));
        var methodName = registrationAttribute.ConstructorArguments.Length > 0
            ? registrationAttribute.ConstructorArguments[0].Value as string
            : null;

        if (!IsComposableIdentifier(methodName))
        {
            diagnostics.Add(CreateDiagnostic(
                AmbientContextDiagnosticDescriptors.InvalidRegistrationName,
                location,
                methodName ?? string.Empty));
            return null;
        }

        if (contexts.Any(context =>
            string.Equals($"Add{context.Name}Context", methodName, StringComparison.Ordinal)))
        {
            diagnostics.Add(CreateDiagnostic(
                AmbientContextDiagnosticDescriptors.RegistrationNameCollision,
                location,
                methodName!));
            return null;
        }

        var registrationNamespace = GetNamedArgument(registrationAttribute, "Namespace") as string;

        if (registrationNamespace is not null && !IsValidNamespace(registrationNamespace))
        {
            diagnostics.Add(CreateDiagnostic(
                AmbientContextDiagnosticDescriptors.InvalidRegistrationNamespace,
                location,
                registrationNamespace,
                methodName!));
            return null;
        }

        var model = new AmbientContextRegistrationModel(
            methodName!,
            registrationNamespace,
            HasHostBuilder: compilation.GetTypeByMetadataName("Microsoft.Extensions.Hosting.IHostBuilder") is not null,
            HasHostApplicationBuilder:
                compilation.GetTypeByMetadataName("Microsoft.Extensions.Hosting.IHostApplicationBuilder") is not null);

        // Unlike the per-context types, these are checked against referenced assemblies as well: the same
        // extension method in two assemblies makes every call to it ambiguous.
        var collision = new[]
            {
                $"{model.ServiceCollectionNamespace}.{model.ServiceCollectionExtensionsName}",
                model.HasHostBuilder || model.HasHostApplicationBuilder
                    ? $"{model.HostingNamespace}.{model.HostBuilderExtensionsName}"
                    : null
            }
            .FirstOrDefault(typeName => typeName is not null && compilation.GetTypeByMetadataName(typeName) is not null);

        if (collision is not null)
        {
            diagnostics.Add(CreateDiagnostic(
                AmbientContextDiagnosticDescriptors.GeneratedNameCollision,
                location,
                collision));
            return null;
        }

        return model;
    }

    private static IEnumerable<string> GetGeneratedTypeNames(AmbientContextModel model)
    {
        yield return $"{model.Namespace}.{model.Name}AmbientContextMarker";
        yield return $"{model.Namespace}.I{model.Name}Accessor";
        yield return $"{model.Namespace}.{model.Name}Accessor";
        yield return $"{model.Namespace}.I{model.Name}Context";
        yield return $"{model.Namespace}.{model.Name}Context";
        yield return $"{model.Namespace}.{model.Name}AmbientContextServiceCollectionExtensions";
    }

    private static DiagnosticModel CreateDiagnostic(
        DiagnosticDescriptor descriptor,
        LocationModel? location,
        params string[] arguments)
    {
        return new DiagnosticModel(
            descriptor,
            location,
            new EquatableArray<string>(ImmutableArray.Create(arguments)));
    }

    private static string GetRootNamespace(AnalyzerConfigOptionsProvider optionsProvider)
    {
        return optionsProvider.GlobalOptions.TryGetValue(
                "build_property.RootNamespace",
                out var rootNamespace) &&
            !string.IsNullOrWhiteSpace(rootNamespace)
            ? rootNamespace!
            : DefaultNamespace;
    }

    private static object? GetNamedArgument(AttributeData attribute, string name)
    {
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument.Key == name)
            {
                return argument.Value.Value;
            }
        }

        return null;
    }

    private static Location? GetLocation(
        AttributeData attribute,
        CancellationToken cancellationToken)
    {
        return attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation();
    }

    private static bool IsValidNamespace(string value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            value.Split('.').All(IsPlainIdentifier);
    }

    private static bool IsComposableIdentifier(string? value)
    {
        // The name is spliced into larger identifiers such as I{Name}Accessor, so an escaped name cannot work.
        // A keyword can: "class" becomes IclassAccessor.
        return !string.IsNullOrWhiteSpace(value) &&
            value!.IndexOf('@') < 0 &&
            SyntaxFacts.IsValidIdentifier(value);
    }

    private static bool IsPlainIdentifier(string value)
    {
        // IsValidIdentifier accepts keywords, which are not valid namespace segments unless escaped.
        return SyntaxFacts.IsValidIdentifier(value) &&
            SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None;
    }

    private static bool IsNullableValueType(ITypeSymbol symbol)
    {
        return symbol is INamedTypeSymbol namedType &&
            namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
    }

    private static bool ContainsTypeParameter(ITypeSymbol symbol)
    {
        if (symbol.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        return symbol is INamedTypeSymbol namedType &&
            (namedType.IsUnboundGenericType ||
                namedType.TypeArguments.Any(ContainsTypeParameter));
    }

    private static bool IsUnsupported(ITypeSymbol symbol)
    {
        if (symbol.SpecialType == SpecialType.System_Void ||
            symbol.TypeKind == TypeKind.Pointer ||
            symbol.TypeKind == TypeKind.FunctionPointer ||
            symbol.TypeKind == TypeKind.Module)
        {
            return true;
        }

        // Generated code lives in its own file, where a file-local type cannot be named.
        return symbol is INamedTypeSymbol { IsRefLikeType: true } or INamedTypeSymbol { IsStatic: true } ||
            AnyConstituentType(symbol, static type => type.IsFileLocal);
    }

    private static bool IsPublic(ITypeSymbol symbol)
    {
        return !AnyConstituentType(symbol, static type => type.DeclaredAccessibility != Accessibility.Public);
    }

    /// <summary>
    /// Tests every named type that the value type is built from: element types, type arguments, and the types
    /// it is nested in.
    /// </summary>
    private static bool AnyConstituentType(ITypeSymbol symbol, Func<INamedTypeSymbol, bool> predicate)
    {
        switch (symbol)
        {
            case IArrayTypeSymbol array:
                return AnyConstituentType(array.ElementType, predicate);
            case INamedTypeSymbol named:
                return predicate(named) ||
                    (named.ContainingType is { } containingType && AnyConstituentType(containingType, predicate)) ||
                    named.TypeArguments.Any(argument => AnyConstituentType(argument, predicate));
            default:
                return false;
        }
    }

    private sealed class Declaration
    {
        public Declaration(AmbientContextModel context, LocationModel? location)
        {
            Context = context;
            Location = location;
        }

        public AmbientContextModel Context { get; }

        public LocationModel? Location { get; }
    }
}
