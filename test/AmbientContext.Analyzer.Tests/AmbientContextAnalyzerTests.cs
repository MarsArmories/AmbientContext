using System.Collections.Immutable;
using AmbientContext.Analyzers;
using AmbientContext.Core;
using AmbientContext.Generators;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AmbientContext.Analyzer.Tests;

[TestClass]
public sealed class AmbientContextAnalyzerTests
{
    [TestMethod]
    public async Task Warns_for_TaskRun_inside_ExecuteAsAsync()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        _ = Task.Run(() => Task.CompletedTask);
                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAAC0002");
    }

    [TestMethod]
    public async Task Does_not_warn_for_TaskRun_inside_ExecutionContextSuppressFlow()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        using (ExecutionContext.SuppressFlow())
                        {
                            _ = Task.Run(() => Task.CompletedTask);
                        }

                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Does_not_warn_for_TaskRun_inside_AmbientContextFlowSuppressFor()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using AmbientContext.Core;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        AmbientContextFlow.SuppressFor(() =>
                        {
                            _ = Task.Run(() => Task.CompletedTask);
                        });

                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Warns_for_ThreadPoolQueueUserWorkItem()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        ThreadPool.QueueUserWorkItem(_ => { });
                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAAC0003");
    }

    [TestMethod]
    public async Task Warns_for_TaskFactoryStartNew()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        _ = Task.Factory.StartNew(() => { });
                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Contain("MAAC0004");
    }

    [TestMethod]
    public async Task Does_not_warn_outside_ExecuteAsAsync()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public void Run()
                {
                    _ = Task.Run(() => Task.CompletedTask);
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Does_not_warn_for_a_user_defined_lookalike_method()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class UserContext
            {
                public Task ExecuteAsUserAsync(
                    Guid value,
                    Func<CancellationToken, Task> action,
                    CancellationToken cancellationToken = default)
                {
                    return action(cancellationToken);
                }
            }

            public sealed class Worker
            {
                public Task Run(UserContext context)
                {
                    return context.ExecuteAsUserAsync(Guid.NewGuid(), cancellationToken =>
                    {
                        _ = Task.Run(() => Task.CompletedTask);
                        return Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Warns_for_TaskRun_inside_async_lambda_passed_to_synchronous_ExecuteAs()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public Task Run(IClientIdContext context)
                {
                    return context.ExecuteAsClientId(Guid.NewGuid(), async () =>
                    {
                        _ = Task.Run(() => Task.CompletedTask);
                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0002");
    }

    [TestMethod]
    [DataRow("IQueryable<int>", "Task.FromResult(new[] { 1 }.AsQueryable())")]
    [DataRow("IEnumerable<int>", "Task.FromResult(new[] { 1 }.Select(item => item))")]
    [DataRow("IAsyncEnumerable<int>", "Task.FromResult(Values())")]
    public async Task Warns_when_ExecuteAsAsync_returns_a_deferred_sequence(string type, string expression)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public Task<{{type}}> Run(IClientIdContext context)
                {
                    return context.ExecuteAsClientIdAsync(Guid.NewGuid(), _ => {{expression}});
                }

                private static async IAsyncEnumerable<int> Values()
                {
                    await Task.Yield();
                    yield return 1;
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0005");
    }

    [TestMethod]
    public async Task Warns_when_synchronous_ExecuteAs_returns_a_deferred_query()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Linq;

            public sealed class Worker
            {
                public IQueryable<int> Run(IClientIdContext context, IQueryable<int> source)
                {
                    return context.ExecuteAsClientId(Guid.NewGuid(), () => source.Where(item => item > 0));
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0005");
    }

    [TestMethod]
    public async Task Does_not_warn_when_ExecuteAs_returns_materialized_results()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context, IQueryable<int> source)
                {
                    List<int> list = await context.ExecuteAsClientIdAsync(
                        Guid.NewGuid(),
                        _ => Task.FromResult(source.ToList()));
                    int[] array = context.ExecuteAsClientId(Guid.NewGuid(), () => source.ToArray());
                    string text = context.ExecuteAsClientId(Guid.NewGuid(), () => "text");
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("_accessor.CurrentOrDefault == item.ClientId")]
    [DataRow("!_accessor.HasCurrent || item.ClientId == _accessor.Current")]
    public async Task Warns_for_optional_read_inside_query_filter(string filter)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            {{DbPreamble}}
            public sealed class AppDb(IClientIdAccessor accessor) : DbContext
            {
                private readonly IClientIdAccessor _accessor = accessor;

                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<Item>().HasQueryFilter(item => {{filter}});
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0006");
    }

    [TestMethod]
    public async Task Does_not_warn_for_values_read_per_query()
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            {{DbPreamble}}
            public sealed class AppDb(IClientIdAccessor accessor) : DbContext
            {
                private readonly IClientIdAccessor _accessor = accessor;

                private Guid CurrentClientId => _accessor.Current;

                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<Item>().HasQueryFilter(item => item.ClientId == _accessor.Current);
                    modelBuilder.Entity<Item>().HasQueryFilter(item => item.ClientId == CurrentClientId);
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("public AppDb(IClientIdAccessor accessor) { _clientId = accessor.Current; }")]
    [DataRow("public AppDb(IClientIdAccessor accessor) { if (accessor.TryGetCurrent(out var id)) { _clientId = id; } }")]
    [DataRow("private readonly Guid _other = Accessor.Current;")]
    [DataRow("public Guid Other { get; } = Accessor.Current;")]
    [DataRow("protected override void OnModelCreating(ModelBuilder modelBuilder) { var id = Accessor.Current; modelBuilder.Entity<Item>().HasQueryFilter(item => item.ClientId == id); }")]
    [DataRow("protected override void OnModelCreating(ModelBuilder modelBuilder) { modelBuilder.Entity<Item>(builder => builder.HasQueryFilter(item => item.ClientId == _clientId)); _clientId = Accessor.Current; }")]
    public async Task Warns_for_value_captured_by_DbContext(string member)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            {{DbPreamble}}
            public sealed class AppDb : DbContext
            {
                public static IClientIdAccessor Accessor = null!;

                private Guid _clientId;

                {{member}}
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0007");
    }

    [TestMethod]
    public async Task Does_not_warn_for_value_read_in_constructor_of_other_types()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;

            public sealed class Job
            {
                private readonly Guid _clientId;

                public Job(IClientIdAccessor accessor)
                {
                    _clientId = accessor.Current;
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("await Task.Run(() => 1);")]
    [DataRow("await Task.Run(() => 1).ConfigureAwait(false);")]
    [DataRow("var work = Task.Run(() => 1); await work;")]
    [DataRow("Task<int> work; work = Task.Run(() => 1); await Task.WhenAll(work);")]
    [DataRow("await Task.WhenAll(Task.Run(() => 1), Task.Factory.StartNew(() => 2));")]
    [DataRow("_pending = Task.Run(() => 1); await Task.CompletedTask;")]
    public async Task Does_not_warn_when_the_scheduled_task_is_observed(string body)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                private Task? _pending;

                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        {{body}}
                    });
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Does_not_warn_when_the_scheduled_task_is_returned_from_the_scope()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public Task Run(IClientIdContext context)
                {
                    return context.ExecuteAsClientIdAsync(Guid.NewGuid(), ct => Task.Run(() => { }, ct));
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("Task.Run(() => 1);")]
    [DataRow("var unused = Task.Run(() => 1);")]
    [DataRow("Task.Run(() => 1).ContinueWith(_ => { });")]
    [DataRow("Action later = () => Task.Run(() => 1); later();")]
    public async Task Warns_when_the_scheduled_task_is_dropped(string body)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        {{body}}
                        await Task.CompletedTask;
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0002");
    }

    [TestMethod]
    [DataRow("using var flow = ExecutionContext.SuppressFlow(); _ = Task.Run(() => 1);")]
    [DataRow("using (var flow = ExecutionContext.SuppressFlow()) { _ = Task.Run(() => 1); }")]
    [DataRow("using (System.Threading.ExecutionContext.SuppressFlow()) { new Thread(() => { }).Start(); }")]
    [DataRow("context.ExecuteWithoutClientId(() => { _ = Task.Run(() => 1); ThreadPool.QueueUserWorkItem(_ => { }); });")]
    public async Task Does_not_warn_when_the_ambient_value_is_cut_off(string body)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () =>
                    {
                        {{body}}
                    });
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Warns_when_flow_is_suppressed_only_after_the_work_was_scheduled()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () =>
                    {
                        _ = Task.Run(() => 1);
                        using var flow = ExecutionContext.SuppressFlow();
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0002");
    }

    [TestMethod]
    public async Task Does_not_treat_a_lookalike_SuppressFlow_as_flow_suppression()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading.Tasks;

            public static class ExecutionContext
            {
                public static IDisposable SuppressFlow() => null!;
            }

            public sealed class Worker
            {
                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () =>
                    {
                        using (ExecutionContext.SuppressFlow())
                        {
                            _ = Task.Run(() => 1);
                        }
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0002");
    }

    [TestMethod]
    public async Task Warns_for_thread_started_inside_scope()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;

            public sealed class Worker
            {
                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () => new Thread(() => { }).Start());
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0008");
    }

    [TestMethod]
    [DataRow("Task.FromResult<IEnumerable<int>>(new List<int> { 1 })")]
    [DataRow("Task.FromResult<IEnumerable<int>>(source.ToArray())")]
    [DataRow("LoadAsync()")]
    [DataRow("Task.FromResult(Enumerable.Empty<int>())")]
    public async Task Does_not_warn_for_a_materialized_sequence_exposed_as_IEnumerable(string expression)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public Task<IEnumerable<int>> Run(IClientIdContext context, IQueryable<int> source)
                {
                    return context.ExecuteAsClientIdAsync(Guid.NewGuid(), _ => {{expression}});
                }

                // Typical of data access libraries: the interface hides an already buffered list.
                private static Task<IEnumerable<int>> LoadAsync() => Task.FromResult<IEnumerable<int>>(new List<int>());
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("() => from item in items where item > 0 select item")]
    [DataRow("() => Iterate()")]
    [DataRow("() => { if (items.Count == 0) { return items; } return items.Where(item => item > 0); }")]
    [DataRow("() => (IEnumerable<int>)items.AsQueryable()")]
    public async Task Warns_when_ExecuteAs_visibly_returns_a_lazy_IEnumerable(string lambda)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;

            public sealed class Worker
            {
                public IEnumerable<int> Run(IClientIdContext context, List<int> items)
                {
                    return context.ExecuteAsClientId<IEnumerable<int>>(Guid.NewGuid(), {{lambda}});
                }

                private static IEnumerable<int> Iterate()
                {
                    yield return 1;
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0005");
    }

    [TestMethod]
    [DataRow("private Guid? CurrentClientId => _accessor.CurrentOrDefault;", "item.ClientId == CurrentClientId")]
    [DataRow("private Guid CurrentClientId => _accessor.TryGetCurrent(out var id) ? id : Guid.Empty;", "CurrentClientId == Guid.Empty || item.ClientId == CurrentClientId")]
    [DataRow("private bool Unscoped() { return !_accessor.HasCurrent; }", "Unscoped() || item.ClientId == _accessor.Current")]
    public async Task Warns_for_optional_read_in_a_DbContext_member_used_by_a_query_filter(string member, string filter)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            {{DbPreamble}}
            public sealed class AppDb(IClientIdAccessor accessor) : DbContext
            {
                private readonly IClientIdAccessor _accessor = accessor;

                {{member}}

                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<Item>().HasQueryFilter(item => {{filter}});
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0006");
    }

    [TestMethod]
    public async Task Does_not_warn_for_optional_read_in_a_DbContext_member_no_query_filter_uses()
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            {{DbPreamble}}
            public sealed class AppDb(IClientIdAccessor accessor) : DbContext
            {
                private readonly IClientIdAccessor _accessor = accessor;

                public Guid? AuditClientId => _accessor.CurrentOrDefault;

                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<Item>().HasQueryFilter(item => item.ClientId == _accessor.Current);
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("Helper.FireAndForget();")]
    [DataRow("await Helper.FireAndForgetAsync();")]
    [DataRow("Helper.StartsThread();")]
    [DataRow("var dropped = Helper.Scheduled();")]
    [DataRow("Helper.Scheduled();")]
    [DataRow("Helper.Outer();")]
    [DataRow("Helper.DropsWhatItWasHanded();")]
    [DataRow("1.Detach();")]
    public async Task Warns_when_a_called_method_starts_detached_work(string body)
    {
        var diagnostics = await RunAnalyzerAsync(
            $$"""
            using System;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        {{body}}
                        await Task.CompletedTask;
                    });
                }
            }
            """,
            HelperSource);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0009");
    }

    [TestMethod]
    [DataRow("await Helper.Scheduled();")]
    [DataRow("await Helper.AwaitsItsWork();")]
    [DataRow("Helper.Suppressed();")]
    [DataRow("Helper.Recursive(3);")]
    [DataRow("context.ExecuteWithoutClientId(() => Helper.FireAndForget());")]
    [DataRow("AmbientContext.Core.AmbientContextFlow.SuppressFor(() => Helper.FireAndForget());")]
    [DataRow("Helper.Harmless();")]
    public async Task Does_not_warn_when_a_called_method_keeps_its_work_inside_the_scope(string body)
    {
        var diagnostics = await RunAnalyzerAsync(
            $$"""
            using System;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                public async Task Run(IClientIdContext context)
                {
                    await context.ExecuteAsClientIdAsync(Guid.NewGuid(), async ct =>
                    {
                        {{body}}
                        await Task.CompletedTask;
                    });
                }
            }
            """,
            HelperSource);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Does_not_warn_for_detached_work_in_a_method_no_scope_calls()
    {
        var diagnostics = await RunAnalyzerAsync(
            """
            public sealed class Worker
            {
                public void Run()
                {
                    Helper.FireAndForget();
                }
            }
            """,
            HelperSource);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("var timer = new Timer(_ => { }, null, 1000, 1000); GC.KeepAlive(timer);")]
    [DataRow("Timer timer = new(_ => { }); GC.KeepAlive(timer);")]
    [DataRow("_timer = new System.Threading.Timer(_ => { });")]
    public async Task Warns_for_timer_created_inside_scope(string body)
    {
        var diagnostics = await RunAnalyzerAsync($$"""
            using System;
            using System.Threading;

            public sealed class Worker
            {
                private Timer? _timer;

                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () =>
                    {
                        {{body}}
                    });
                }
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0010");
    }

    [TestMethod]
    public async Task Does_not_warn_for_timer_created_without_the_ambient_value()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;

            public sealed class Worker
            {
                private Timer? _timer;

                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () =>
                    {
                        context.ExecuteWithoutClientId(() => _timer = new Timer(_ => { }));
                    });
                }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Warns_when_a_called_method_creates_a_timer_or_calls_a_local_function_that_detaches()
    {
        var diagnostics = await RunAnalyzerAsync("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Worker
            {
                private Timer? _timer;

                public void Run(IClientIdContext context)
                {
                    context.ExecuteAsClientId(Guid.NewGuid(), () =>
                    {
                        StartTimer();
                        Local();
                    });

                    void Local() { _ = Task.Run(() => 1); }
                }

                private void StartTimer() => _timer = new Timer(_ => { });
            }
            """);

        diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MAAC0009", "MAAC0009");
    }

    private static async Task<IReadOnlyCollection<Diagnostic>> RunAnalyzerAsync(
        string source,
        params string[] additionalSources)
    {
        var compilation = CSharpCompilation.Create(
            "AmbientContext.AnalyzerTest",
            additionalSources.Prepend(source)
                .Select(text => CSharpSyntaxTree.ParseText(text, s_parseOptions))
                .Concat(s_supportTrees.Value),
            GetReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var compilationDiagnostics = compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        compilationDiagnostics.Should().BeEmpty();

        var analyzerCompilation = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new AmbientContextAnalyzer()));

        return await analyzerCompilation.GetAnalyzerDiagnosticsAsync();
    }

    private static readonly CSharpParseOptions s_parseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    // The ClientId context that the tests use is produced by the real source generator rather than written
    // out by hand, so the analyzer is always tested against the code consumers actually compile. Generated
    // once: the output is the same for every test. Lazy, because static field initializers run in textual
    // order and this depends on the references declared below.
    private static readonly Lazy<SyntaxTree[]> s_supportTrees = new(static () =>
    {
        var supportTree = CSharpSyntaxTree.ParseText(SupportSource, s_parseOptions);
        var compilation = CSharpCompilation.Create(
            "AmbientContext.AnalyzerTest",
            [supportTree],
            GetReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = CSharpGeneratorDriver
            .Create([new AmbientContextGenerator().AsSourceGenerator()], parseOptions: s_parseOptions)
            .RunGenerators(compilation)
            .GetRunResult();

        result.Diagnostics.Should().BeEmpty();

        return [supportTree, .. result.GeneratedTrees];
    });

    // Loaded once per test process. Creating the references anew for every test re-reads the metadata of
    // every framework assembly, which costs enough memory across parallel test processes to exhaust a CI runner.
    private static readonly MetadataReference[] s_references = LoadReferences().ToArray();

    private static MetadataReference[] GetReferences()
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
            MetadataReference.CreateFromFile(typeof(AmbientContextFlow).Assembly.Location)
        });
    }

    // Declared in its own syntax tree: helpers usually live in a different file from the scope that calls them.
    private const string HelperSource = """
        using System.Threading;
        using System.Threading.Tasks;

        public static class Helper
        {
            public static void FireAndForget() { _ = Task.Run(() => 1); }

            public static async Task FireAndForgetAsync() { _ = Task.Run(() => 1); await Task.Yield(); }

            public static void StartsThread() => new Thread(() => { }).Start();

            public static Task<int> Scheduled() => Task.Run(() => 1);

            public static void Outer() { Middle(); }

            private static void Middle() => FireAndForget();

            public static void DropsWhatItWasHanded() { Scheduled(); }

            public static void Detach(this int value) { ThreadPool.QueueUserWorkItem(_ => { }); }

            public static async Task AwaitsItsWork() { await Scheduled(); await Task.Run(() => 1); }

            public static void Suppressed() { using (ExecutionContext.SuppressFlow()) { _ = Task.Run(() => 1); } }

            public static int Recursive(int depth) => depth == 0 ? 0 : Recursive(depth - 1);

            public static int Harmless() => 1;
        }
        """;

    private const string DbPreamble = """
            using System;
            using Microsoft.EntityFrameworkCore;

            public sealed class Item
            {
                public Guid ClientId { get; set; }
            }
        """;

    private const string SupportSource = """
        global using AmbientContext.AnalyzerTest.Generated;

        using System;
        using System.Linq.Expressions;
        using AmbientContext.Abstractions;

        [assembly: AmbientContext(typeof(Guid), "ClientId", Namespace = "AmbientContext.AnalyzerTest.Generated")]

        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext
            {
                protected virtual void OnModelCreating(ModelBuilder modelBuilder)
                {
                }
            }

            public sealed class ModelBuilder
            {
                public Metadata.Builders.EntityTypeBuilder<T> Entity<T>() where T : class => new();

                public ModelBuilder Entity<T>(Action<Metadata.Builders.EntityTypeBuilder<T>> configure) where T : class => this;
            }
        }

        namespace Microsoft.EntityFrameworkCore.Metadata.Builders
        {
            public sealed class EntityTypeBuilder<T>
            {
                public EntityTypeBuilder<T> HasQueryFilter(Expression<Func<T, bool>> filter) => this;
            }
        }
        """;
}
