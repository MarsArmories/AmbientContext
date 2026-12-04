using System.Globalization;
using System.Text;
using AmbientContext.Abstractions;
using AmbientContext.Core;
using AmbientContext.Generators;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AmbientContext.Generator.Tests;

[TestClass]
public sealed class AmbientContextGeneratorTests
{
    [TestMethod]
    public void Generates_public_contracts_and_internal_implementations()
    {
        var result = RunGenerator("""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "MyApp.Contexts")]
            """);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().Contain("public interface IClientIdAccessor");
        result.GeneratedSource.Should().Contain("public interface IClientIdContext");
        result.GeneratedSource.Should().Contain("internal sealed class ClientIdAmbientContextMarker");
        result.GeneratedSource.Should().Contain("internal sealed class ClientIdAccessor");
        result.GeneratedSource.Should().Contain("internal sealed class ClientIdContext");
        result.GeneratedSource.Should().Contain(
            "public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddClientIdContext(");
        result.GeneratedSource.Should().NotContain("ValueTask");
    }

    [TestMethod]
    public void Generates_nullable_annotations_for_accessors()
    {
        var referenceResult = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.Contexts")]
            """);
        var valueResult = RunGenerator("""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "MyApp.Contexts")]
            """);

        referenceResult.GeneratedSource.Should().Contain("string? CurrentOrDefault");
        referenceResult.GeneratedSource.Should().Contain(
            "bool TryGetCurrent([global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)");
        valueResult.GeneratedSource.Should().Contain("global::System.Guid? CurrentOrDefault");
        valueResult.GeneratedSource.Should().Contain(
            "bool TryGetCurrent(out global::System.Guid value)");
    }

    [TestMethod]
    public void Does_not_generate_aggregate_registration_without_opt_in()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.Contexts")]
            """);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().NotContain("IHostBuilder");
        result.GeneratedSource.Should().NotContain("AddMyAppAmbientContexts");
    }

    [TestMethod]
    public void Generates_configured_aggregate_registration()
    {
        var result = RunGenerator("""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddMyAppAmbientContexts")]
            [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "MyApp.Contexts")]
            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.Contexts")]
            """);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().Contain(
            "public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddMyAppAmbientContexts(");
        result.GeneratedSource.Should().Contain(
            "public static global::Microsoft.Extensions.Hosting.IHostBuilder AddMyAppAmbientContexts(");
        result.GeneratedSource.Should().Contain(
            "public static TBuilder AddMyAppAmbientContexts<TBuilder>(this TBuilder builder)");
        result.GeneratedSource.Should().Contain(
            "global::MyApp.Contexts.ClientIdAmbientContextServiceCollectionExtensions.AddClientIdContext(services);");
        result.GeneratedSource.Should().Contain(
            "global::MyApp.Contexts.TenantIdAmbientContextServiceCollectionExtensions.AddTenantIdContext(services);");
    }

    [TestMethod]
    public void Ordinary_async_lambda_compiles_without_a_delegate_cast()
    {
        var result = RunGenerator("""
            using System;
            using System.Threading.Tasks;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "MyApp.Contexts")]

            namespace MyApp.Contexts;

            public sealed class Worker
            {
                public Task RunAsync(IClientIdContext context, Guid clientId)
                {
                    return context.ExecuteAsClientIdAsync(clientId, async cancellationToken =>
                    {
                        await Task.Yield();
                    });
                }
            }
            """);

        result.Diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("123ClientId", "MAACGEN001")]
    [DataRow("Client-Id", "MAACGEN001")]
    public void Rejects_invalid_context_name(string name, string diagnosticId)
    {
        var result = RunGenerator($$"""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid), "{{name}}")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain(diagnosticId);
    }

    [TestMethod]
    public void Rejects_escaped_context_name_with_clear_diagnostic()
    {
        var result = RunGenerator("""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid), "@ClientId")]
            """);

        var diagnostic = result.Diagnostics.Should()
            .ContainSingle(item => item.Id == "MAACGEN001")
            .Which;

        diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Should().Contain("non-escaped C# identifier");
    }

    [TestMethod]
    public void Rejects_duplicate_context_name()
    {
        var result = RunGenerator("""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid), "ClientId")]
            [assembly: AmbientContext(typeof(string), "ClientId")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN002");
    }

    [TestMethod]
    public void Rejects_nullable_value_type()
    {
        var result = RunGenerator("""
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Guid?), "ClientId")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN003");
    }

    [TestMethod]
    public void Rejects_void_value_type()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(void), "Nothing")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN004");
    }

    [TestMethod]
    public void Rejects_static_value_type()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(StaticValues), "Values")]

            public static class StaticValues
            {
            }
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN004");
    }

    [TestMethod]
    public void Rejects_invalid_namespace()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "Not-A.Namespace")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN006");
    }

    [TestMethod]
    public void Rejects_open_generic_value_type()
    {
        var result = RunGenerator("""
            using System.Collections.Generic;
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Dictionary<,>), "Lookup")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN007");
    }

    [TestMethod]
    public void Rejects_generated_type_name_collision()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.Contexts")]

            namespace MyApp.Contexts;
            public interface ITenantIdAccessor
            {
            }
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN008");
    }

    [TestMethod]
    public void Rejects_duplicate_registration_declarations()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddOne")]
            [assembly: AmbientContextRegistration("AddTwo")]
            [assembly: AmbientContext(typeof(string), "TenantId")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN009");
    }

    [TestMethod]
    public void Rejects_invalid_registration_method_name()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("Add-All")]
            [assembly: AmbientContext(typeof(string), "TenantId")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN010");
    }

    [TestMethod]
    public void Rejects_escaped_registration_method_name_with_clear_diagnostic()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("@AddAll")]
            [assembly: AmbientContext(typeof(string), "TenantId")]
            """);

        var diagnostic = result.Diagnostics.Should()
            .ContainSingle(item => item.Id == "MAACGEN010")
            .Which;

        diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Should().Contain("non-escaped C# identifier");
    }

    [TestMethod]
    public void Rejects_registration_name_that_matches_a_selective_method()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddTenantIdContext")]
            [assembly: AmbientContext(typeof(string), "TenantId")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAACGEN011");
    }

    [TestMethod]
    public void Distinct_aggregate_names_compile_across_multiple_libraries()
    {
        var libraryA = CompileLibrary(
            "LibraryA",
            """
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddLibraryAAmbientContexts")]
            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "LibraryA")]
            """);
        var libraryB = CompileLibrary(
            "LibraryB",
            """
            using System;
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddLibraryBAmbientContexts")]
            [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "LibraryB")]
            """);
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var appCompilation = CSharpCompilation.Create(
            "Application",
            new[]
            {
                CSharpSyntaxTree.ParseText(
                    """
                    using Microsoft.Extensions.DependencyInjection;

                    public static class Startup
                    {
                        public static void Configure(IServiceCollection services)
                        {
                            services.AddLibraryAAmbientContexts();
                            services.AddLibraryBAmbientContexts();
                        }
                    }
                    """,
                    parseOptions)
            },
            GetReferences().Concat(new[] { libraryA, libraryB }),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        appCompilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should()
            .BeEmpty();
    }

    [TestMethod]
    [DataRow("typeof(MyApp.TenantInfo)")]
    [DataRow("typeof(System.Collections.Generic.List<MyApp.TenantInfo>)")]
    [DataRow("typeof(MyApp.TenantInfo[])")]
    [DataRow("typeof(MyApp.Outer.Nested)")]
    public void Generates_internal_contracts_for_a_value_type_that_is_not_public(string valueType)
    {
        var result = RunGenerator($$"""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext({{valueType}}, "Tenant", Namespace = "MyApp.Contexts")]

            namespace MyApp;

            record TenantInfo(string Id);

            class Outer
            {
                public sealed class Nested
                {
                }
            }
            """);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().Contain("internal interface ITenantAccessor");
        result.GeneratedSource.Should().Contain("internal interface ITenantContext");
        result.GeneratedSource.Should().Contain("public static class TenantAmbientContextServiceCollectionExtensions");
    }

    [TestMethod]
    public void Generated_code_compiles_when_consumer_types_shadow_framework_names()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddMyAppAmbientContexts")]
            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp")]
            [assembly: AmbientContext(typeof(System.Guid), "ClientId", Namespace = "MyApp")]

            namespace MyApp
            {
                public sealed class Task { }
                public sealed class Action { }
                public sealed class Func { }
                public sealed class CancellationToken { }
                public sealed class IServiceCollection { }
                public sealed class AmbientContextRuntime { }
                public sealed class NotNullWhen { }
            }

            namespace MyApp.System { public sealed class Placeholder { } }
            namespace MyApp.Microsoft { public sealed class Placeholder { } }
            namespace MyApp.AmbientContext { public sealed class Placeholder { } }
            """);

        result.Diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public void Rejects_context_names_that_differ_only_by_case()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "ClientId")]
            [assembly: AmbientContext(typeof(string), "clientid")]
            """);

        // CS8785 would mean the generator crashed on the duplicate generated file name instead of reporting it.
        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN002", "MAACGEN002");
        result.GeneratedSource.Should().BeEmpty();
    }

    [TestMethod]
    public void Rejects_contexts_whose_generated_type_names_collide_with_each_other()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "Foo")]
            [assembly: AmbientContext(typeof(string), "IFoo")]
            [assembly: AmbientContext(typeof(string), "Bar")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN008", "MAACGEN008");
        result.GeneratedSource.Should().Contain("interface IBarAccessor");
    }

    [TestMethod]
    public void Rejects_namespace_with_a_keyword_segment()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.event")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN006");
    }

    [TestMethod]
    public void Rejects_file_local_value_type()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(Hidden), "Hidden")]

            file sealed class Hidden
            {
            }
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN004");
    }

    [TestMethod]
    public void Public_accessibility_rejects_a_value_type_that_is_not_public()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(
                typeof(MyApp.TenantInfo),
                "Tenant",
                Namespace = "MyApp.Contexts",
                Accessibility = AmbientContextAccessibility.Public)]

            namespace MyApp;

            record TenantInfo(string Id);
            """);

        // Without the explicit request this would quietly generate internal interfaces.
        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN012");
    }

    [TestMethod]
    public void Internal_accessibility_generates_nothing_public()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(
                typeof(string),
                "TenantId",
                Namespace = "MyApp.Contexts",
                Accessibility = AmbientContextAccessibility.Internal)]
            """);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().Contain("internal interface ITenantIdAccessor");
        result.GeneratedSource.Should().Contain("internal static class TenantIdAmbientContextServiceCollectionExtensions");
        result.GeneratedSource.Should().NotContain("public interface");
        result.GeneratedSource.Should().NotContain("public static class");
    }

    [TestMethod]
    public void Aggregate_registration_can_be_generated_into_a_declared_namespace()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;
            using Microsoft.Extensions.Hosting;
            using MyApp.Registration;

            [assembly: AmbientContextRegistration("AddMyAppAmbientContexts", Namespace = "MyApp.Registration")]
            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.Contexts")]

            public static class Startup
            {
                public static void Configure(HostApplicationBuilder builder)
                {
                    builder.Services.AddMyAppAmbientContexts();
                    builder.AddMyAppAmbientContexts();
                }
            }
            """);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().Contain("namespace MyApp.Registration");
        result.GeneratedSource.Should().NotContain("namespace Microsoft.Extensions");
    }

    [TestMethod]
    public void Rejects_invalid_registration_namespace()
    {
        var result = RunGenerator("""
            using AmbientContext.Abstractions;

            [assembly: AmbientContextRegistration("AddAll", Namespace = "Not-A.Namespace")]
            [assembly: AmbientContext(typeof(string), "TenantId")]
            """);

        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN013");
    }

    [TestMethod]
    public void Same_context_in_a_referenced_library_does_not_collide()
    {
        const string Declaration = """
            using AmbientContext.Abstractions;

            [assembly: AmbientContext(typeof(string), "ClientId", Namespace = "Contoso.Ambient")]
            """;
        var library = CompileLibrary("Library", Declaration);

        var result = RunGenerator(Declaration, library);

        // Not a collision, but worth a warning: the two declarations are separate contexts.
        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN014");
        result.GeneratedSource.Should().Contain("interface IClientIdAccessor");
    }

    [TestMethod]
    public void Unrelated_edits_do_not_regenerate_sources()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "AmbientContext.GeneratorTest",
            new[]
            {
                CSharpSyntaxTree.ParseText(
                    """
                    using AmbientContext.Abstractions;

                    [assembly: AmbientContextRegistration("AddAll")]
                    [assembly: AmbientContext(typeof(string), "TenantId")]
                    [assembly: AmbientContext(typeof(string), "Broken-Name")]
                    """,
                    parseOptions)
            },
            GetReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { new AmbientContextGenerator().AsSourceGenerator() },
            parseOptions: parseOptions,
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(compilation);
        var edited = compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("public sealed class Unrelated { }", parseOptions));
        var result = driver.RunGenerators(edited).GetRunResult().Results.Should().ContainSingle().Which;

        // The model is rebuilt for the new compilation but compares equal, so nothing downstream runs again.
        result.TrackedSteps["AmbientContextModel"]
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .Should().OnlyContain(reason => reason == IncrementalStepRunReason.Unchanged);
        result.TrackedOutputSteps
            .SelectMany(steps => steps.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .Should().OnlyContain(reason => reason == IncrementalStepRunReason.Cached);
        result.GeneratedSources.Should().HaveCount(2);
        result.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAACGEN001");
    }

    [TestMethod]
    public void Aggregate_registration_omits_host_overloads_when_hosting_is_not_referenced()
    {
        var withoutHosting = GetReferences().Where(reference =>
            !Path.GetFileName(reference.Display!).StartsWith("Microsoft.Extensions.Hosting", StringComparison.Ordinal));

        var result = RunGenerator(
            """
            using AmbientContext.Abstractions;
            using Microsoft.Extensions.DependencyInjection;

            [assembly: AmbientContextRegistration("AddMyAppAmbientContexts")]
            [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "MyApp.Contexts")]

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddMyAppAmbientContexts();
            }
            """,
            withoutHosting);

        result.Diagnostics.Should().BeEmpty();
        result.GeneratedSource.Should().NotContain("Microsoft.Extensions.Hosting");
    }

    private static GeneratorResult RunGenerator(string source, params MetadataReference[] additionalReferences)
    {
        return RunGenerator(source, GetReferences().Concat(additionalReferences));
    }

    private static GeneratorResult RunGenerator(string source, IEnumerable<MetadataReference> references)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var sourceTree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var compilation = CSharpCompilation.Create(
            "AmbientContext.GeneratorTest",
            new[] { sourceTree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new AmbientContextGenerator().AsSourceGenerator() },
            parseOptions: parseOptions);

        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics);

        var outputDiagnostics = outputCompilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var generatedSource = outputCompilation.SyntaxTrees
            .Where(tree => !ReferenceEquals(tree, sourceTree))
            .Select(tree => tree.ToString())
            .Aggregate(new StringBuilder(), static (builder, sourceText) =>
                builder.AppendLine(sourceText))
            .ToString();

        return new GeneratorResult(
            generatedSource,
            generatorDiagnostics.Concat(outputDiagnostics).ToArray());
    }

    private static PortableExecutableReference CompileLibrary(string assemblyName, string source)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { CSharpSyntaxTree.ParseText(source, parseOptions) },
            GetReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            new[] { new AmbientContextGenerator().AsSourceGenerator() },
            parseOptions: parseOptions);

        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics);
        generatorDiagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should()
            .BeEmpty();

        using var stream = new MemoryStream();
        var emitResult = outputCompilation.Emit(stream);
        emitResult.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should()
            .BeEmpty();

        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    // Loaded once per test process. Creating the references anew for every test re-reads the metadata of
    // every framework assembly, which costs enough memory across parallel test processes to exhaust a CI runner.
    private static readonly MetadataReference[] s_references = LoadReferences().ToArray();

    internal static MetadataReference[] GetReferences()
    {
        return s_references;
    }

    private static IEnumerable<MetadataReference> LoadReferences()
    {
        var trustedPlatformAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));

        return trustedPlatformAssemblies.Concat(new[]
        {
            MetadataReference.CreateFromFile(typeof(AmbientContextAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(AmbientContextRuntime<,>).Assembly.Location),
            MetadataReference.CreateFromFile(
                typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location),
            MetadataReference.CreateFromFile(
                typeof(Microsoft.Extensions.Hosting.IHostBuilder).Assembly.Location)
        });
    }

    private sealed record GeneratorResult(
        string GeneratedSource,
        IReadOnlyCollection<Diagnostic> Diagnostics);
}
