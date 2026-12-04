using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AmbientContext.Analyzers;

/// <summary>
/// What happens to the value a call produces.
/// </summary>
internal enum ResultUsage
{
    /// <summary>Nothing receives the value.</summary>
    Dropped,

    /// <summary>The value is handed back to the caller of the enclosing function.</summary>
    Returned,

    /// <summary>The value is awaited, passed on, or stored.</summary>
    Observed
}

/// <summary>
/// A call from one method to another method that has a body in the compilation.
/// </summary>
internal readonly struct Call
{
    public Call(IMethodSymbol callee, ResultUsage usage)
    {
        Callee = callee;
        Usage = usage;
    }

    public IMethodSymbol Callee { get; }

    public ResultUsage Usage { get; }
}

/// <summary>
/// What a single method body does with the work it schedules.
/// </summary>
internal sealed class MethodFacts
{
    /// <summary>
    /// Gets or sets a value indicating whether the method starts work that nothing observes.
    /// </summary>
    public bool DropsWork { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the method hands a task it scheduled back to its caller, leaving
    /// the caller responsible for observing it.
    /// </summary>
    public bool ReturnsScheduledTask { get; set; }

    /// <summary>
    /// Gets the calls the method makes to other methods that can be followed.
    /// </summary>
    public List<Call> Calls { get; } = new();
}

/// <summary>
/// Collects, across a whole compilation, the calls made from ambient scopes and what each called method does,
/// then reports the calls that end up starting detached work.
/// </summary>
/// <remarks>
/// A syntax node action only sees the tree it runs on, and a called method usually lives in another file. The
/// facts are therefore gathered while each file is analyzed and combined once the compilation is complete.
/// Instances are safe for the concurrent use that analyzer callbacks make of them.
/// </remarks>
internal sealed class CallGraph
{
    private readonly ConcurrentDictionary<IMethodSymbol, MethodFacts> _methods =
        new(SymbolEqualityComparer.Default);

    private readonly ConcurrentBag<ScopeCall> _scopeCalls = new();
    private readonly ConcurrentDictionary<string, bool> _memberNames = new();
    private readonly ConditionalWeakTable<SyntaxTree, HashSet<string>> _localFunctionNames = new();
    private readonly Compilation _compilation;
    private readonly int _depthLimit;

    /// <summary>
    /// Initializes a new instance of the <see cref="CallGraph"/> class.
    /// </summary>
    /// <param name="compilation">The compilation being analyzed.</param>
    /// <param name="depthLimit">How many calls deep a method called from a scope is followed.</param>
    public CallGraph(Compilation compilation, int depthLimit)
    {
        _compilation = compilation;
        _depthLimit = depthLimit;
    }

    /// <summary>
    /// Determines, without binding, whether a call to something named <paramref name="name"/> at
    /// <paramref name="callSite"/> could target a method declared in this compilation.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> only when no source method or local function has that name, so the call can be
    /// skipped; <see langword="true"/> means it has to be bound to find out.
    /// </returns>
    public bool MayBeDeclaredInSource(string name, SyntaxNode callSite)
    {
        // The compilation answers name queries from its declaration table without binding anything.
        if (_memberNames.GetOrAdd(name, _compilation.ContainsSymbolsWithName(name, SymbolFilter.Member)))
        {
            return true;
        }

        // Local functions are not in the declaration table, so their names are collected once per file.
        return _localFunctionNames
            .GetValue(callSite.SyntaxTree, static tree => new HashSet<string>(
                tree.GetRoot().DescendantNodes()
                    .OfType<LocalFunctionStatementSyntax>()
                    .Select(static function => function.Identifier.ValueText)))
            .Contains(name);
    }

    /// <summary>
    /// Records what <paramref name="method"/> does with the work it schedules.
    /// </summary>
    public void AddMethod(IMethodSymbol method, MethodFacts facts)
    {
        // A partial method can be declared in two places; only one has a body, so the last writer is fine.
        _methods[method] = facts;
    }

    /// <summary>
    /// Records a call made from inside an ambient scope whose ambient value is not otherwise cut off.
    /// </summary>
    public void AddScopeCall(Location location, IMethodSymbol callee, ResultUsage usage)
    {
        _scopeCalls.Add(new ScopeCall(location, callee, usage));
    }

    /// <summary>
    /// Reports every recorded scope call that reaches detached work.
    /// </summary>
    public void Report(CompilationAnalysisContext context)
    {
        foreach (var call in _scopeCalls)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            var behavior = Resolve(call.Callee, _depthLimit, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default));

            // A task the callee hands back is this caller's to observe; dropping it detaches the work here.
            if (behavior.DropsWork || (behavior.ReturnsScheduledTask && call.Usage == ResultUsage.Dropped))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    AmbientContextAnalyzerDiagnosticDescriptors.DetachedWorkInCalledMethod,
                    call.Location,
                    call.Callee.Name));
            }
        }
    }

    private Behavior Resolve(IMethodSymbol method, int remainingDepth, HashSet<IMethodSymbol> visiting)
    {
        // The visiting set breaks recursion cycles; the depth limit bounds the cost on deep call chains.
        if (remainingDepth == 0 || !_methods.TryGetValue(method, out var facts) || !visiting.Add(method))
        {
            return default;
        }

        var dropsWork = facts.DropsWork;
        var returnsScheduledTask = facts.ReturnsScheduledTask;

        foreach (var call in facts.Calls)
        {
            var callee = Resolve(call.Callee, remainingDepth - 1, visiting);

            dropsWork |= callee.DropsWork || (callee.ReturnsScheduledTask && call.Usage == ResultUsage.Dropped);
            returnsScheduledTask |= callee.ReturnsScheduledTask && call.Usage == ResultUsage.Returned;
        }

        visiting.Remove(method);

        return new Behavior(dropsWork, returnsScheduledTask);
    }

    private readonly struct Behavior
    {
        public Behavior(bool dropsWork, bool returnsScheduledTask)
        {
            DropsWork = dropsWork;
            ReturnsScheduledTask = returnsScheduledTask;
        }

        public bool DropsWork { get; }

        public bool ReturnsScheduledTask { get; }
    }

    private sealed class ScopeCall
    {
        public ScopeCall(Location location, IMethodSymbol callee, ResultUsage usage)
        {
            Location = location;
            Callee = callee;
            Usage = usage;
        }

        public Location Location { get; }

        public IMethodSymbol Callee { get; }

        public ResultUsage Usage { get; }
    }
}
