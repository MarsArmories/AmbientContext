using Microsoft.CodeAnalysis;

namespace AmbientContext.Analyzers;

internal static class AmbientContextAnalyzerDiagnosticDescriptors
{
    private const string Category = "AmbientContext";

    // Shared by every rule about work that outlives the scope, so the advice stays identical across them.
    private const string DetachedWorkAdvice =
        "schedule it within the context's ExecuteWithout method, ExecutionContext.SuppressFlow, or AmbientContextFlow.SuppressFor";

    public static readonly DiagnosticDescriptor TaskRun = new(
        "MAAC0002",
        "Fire-and-forget Task.Run inside ambient context scope",
        "The task started by Task.Run is not observed, so it keeps the ambient value after the scope ends; await it, or " + DetachedWorkAdvice,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ThreadPoolQueue = new(
        "MAAC0003",
        "ThreadPool work item queued inside ambient context scope",
        "The work item queued by ThreadPool.QueueUserWorkItem keeps the ambient value after the scope ends; " + DetachedWorkAdvice,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TaskFactoryStartNew = new(
        "MAAC0004",
        "Fire-and-forget Task.Factory.StartNew inside ambient context scope",
        "The task started by TaskFactory.StartNew is not observed, so it keeps the ambient value after the scope ends; await it, or " + DetachedWorkAdvice,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DeferredResult = new(
        "MAAC0005",
        "Deferred query escapes ambient context scope",
        "'{0}' is evaluated lazily, so enumerating it after the ambient context scope ends runs without the ambient value; materialize the results inside the scope",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor OptionalReadInQueryFilter = new(
        "MAAC0006",
        "Optional ambient read in query filter",
        "'{0}' in a query filter yields no value when the query runs outside an ambient context scope, which can silently disable the filter; use Current so a missing scope throws",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor CapturedByDbContext = new(
        "MAAC0007",
        "Ambient value captured by DbContext",
        "'{0}' is read once when the DbContext is created or its model is built, so later queries can use another scope's value; read it from a DbContext member referenced inside the query filter",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ThreadStart = new(
        "MAAC0008",
        "Thread started inside ambient context scope",
        "The thread started by Thread.Start keeps the ambient value after the scope ends; " + DetachedWorkAdvice,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TimerCreated = new(
        "MAAC0010",
        "Timer created inside ambient context scope",
        "The timer captures the ambient value when it is created and every later tick keeps it, long after the scope ends; create it outside the scope, or within the context's ExecuteWithout method, ExecutionContext.SuppressFlow, or AmbientContextFlow.SuppressFor",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    // Reported once every method in the compilation has been analyzed, which the CompilationEnd tag declares.
    public static readonly DiagnosticDescriptor DetachedWorkInCalledMethod = new(
        "MAAC0009",
        "Method called inside ambient context scope starts detached work",
        "'{0}' starts work that is not observed, so that work keeps the ambient value after the scope ends; observe the work, or call '{0}' within the context's ExecuteWithout method, ExecutionContext.SuppressFlow, or AmbientContextFlow.SuppressFor",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);
}
