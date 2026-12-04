using System.Text.RegularExpressions;
using AmbientContext.Generators;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AmbientContext.Generator.Tests;

/// <summary>
/// Compares the generated source with approved snapshots.
/// </summary>
/// <remarks>
/// The generated interfaces and extension methods are the API that consumers compile against, so a change to
/// them is a change to the package's public surface and should show up in review as a snapshot diff. To accept
/// an intended change, run the tests with the <c>AMBIENTCONTEXT_UPDATE_SNAPSHOTS</c> environment variable set
/// to the path of this project's <c>Snapshots</c> directory, then review and commit the rewritten files.
/// </remarks>
[TestClass]
public sealed partial class GeneratedSourceSnapshotTests
{
    private const string UpdateVariable = "AMBIENTCONTEXT_UPDATE_SNAPSHOTS";

    private const string Source = """
        using System;
        using AmbientContext.Abstractions;

        [assembly: AmbientContextRegistration("AddSnapshotAmbientContexts")]
        [assembly: AmbientContext(typeof(string), "TenantId", Namespace = "Snapshot.Contexts")]
        [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "Snapshot.Contexts")]
        [assembly: AmbientContext(typeof(Snapshot.InternalValue), "InternalValue", Namespace = "Snapshot.Contexts")]
        [assembly: AmbientContext(
            typeof(int),
            "Hidden",
            Namespace = "Snapshot.Contexts",
            Accessibility = AmbientContextAccessibility.Internal)]

        namespace Snapshot;

        sealed class InternalValue
        {
        }
        """;

    [TestMethod]
    [DataRow("AmbientContext_TenantId.g.cs")]
    [DataRow("AmbientContext_ClientId.g.cs")]
    [DataRow("AmbientContext_InternalValue.g.cs")]
    [DataRow("AmbientContext_Hidden.g.cs")]
    [DataRow("AmbientContext_Registration.g.cs")]
    public void Generated_source_matches_the_approved_snapshot(string hintName)
    {
        var generated = Generate().Should().ContainKey(hintName).WhoseValue;
        var snapshotName = Path.ChangeExtension(hintName, ".txt");

        if (Environment.GetEnvironmentVariable(UpdateVariable) is { Length: > 0 } snapshotDirectory)
        {
            File.WriteAllText(Path.Combine(snapshotDirectory, snapshotName), generated);
            return;
        }

        var approved = Normalize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", snapshotName)));

        generated.Should().Be(
            approved,
            $"generated source is public API; set {UpdateVariable} to accept an intended change");
    }

    private static Dictionary<string, string> Generate()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "AmbientContext.Snapshot",
            [CSharpSyntaxTree.ParseText(Source, parseOptions)],
            AmbientContextGeneratorTests.GetReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = CSharpGeneratorDriver
            .Create([new AmbientContextGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGenerators(compilation)
            .GetRunResult();

        result.Diagnostics.Should().BeEmpty();

        return result.Results.Single().GeneratedSources.ToDictionary(
            static source => source.HintName,
            static source => Normalize(source.SourceText.ToString()));
    }

    private static string Normalize(string text)
    {
        // The generator stamps its own version into GeneratedCodeAttribute, and line endings depend on how the
        // repository was checked out; neither is part of the API.
        return GeneratorVersion().Replace(text, "$1VERSION$2").ReplaceLineEndings("\n");
    }

    [GeneratedRegex("""(GeneratedCode\("AmbientContext\.Generators", ")[^"]*("\))""")]
    private static partial Regex GeneratorVersion();
}
