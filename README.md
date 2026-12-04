# AmbientContext

[![CI](https://github.com/MarsArmories/AmbientContext/actions/workflows/ci.yml/badge.svg)](https://github.com/MarsArmories/AmbientContext/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/MarsArmories.AmbientContext.svg)](https://www.nuget.org/packages/MarsArmories.AmbientContext)

AmbientContext is a .NET 10 and .NET 11 library for strongly typed ambient values over `AsyncLocal<T>`. The runtime owns the scoped state, while the source generator creates named APIs such as `IClientIdContext`, `ITenantIdAccessor`, and optional aggregate registration helpers.

## Installation

Install the [MarsArmories.AmbientContext](https://www.nuget.org/packages/MarsArmories.AmbientContext) package:

```shell
dotnet package add MarsArmories.AmbientContext
```

The package includes the source generator, which needs the .NET 10 SDK or later. It depends only on the `Microsoft.Extensions` dependency injection and hosting abstractions, so a project that builds its own `ServiceProvider` references `Microsoft.Extensions.DependencyInjection` itself.

Install the optional [MarsArmories.AmbientContext.Analyzers](https://www.nuget.org/packages/MarsArmories.AmbientContext.Analyzers) package for diagnostics around detached work, deferred queries, and Entity Framework Core usage:

```shell
dotnet package add MarsArmories.AmbientContext.Analyzers
```

## Basic Usage

Define contexts with assembly attributes:

```csharp
using AmbientContext.Abstractions;

[assembly: AmbientContext(typeof(Guid), "ClientId")]
[assembly: AmbientContext(typeof(string), "TenantId")]
[assembly: AmbientContextRegistration("AddMyAppAmbientContexts")]
```

Register the generated services:

```csharp
services.AddMyAppAmbientContexts();
```

The optional `AmbientContextRegistration` attribute generates one aggregate registration method for the assembly. When the attribute is omitted, no aggregate method is generated. Individual methods such as `AddClientIdContext()` and `AddTenantIdContext()` are always available.

Generic host applications can register all generated contexts directly on `IHostBuilder`:

```csharp
Host.CreateDefaultBuilder(args)
    .AddMyAppAmbientContexts();
```

The same method is available on `IHostApplicationBuilder`, which covers `Host.CreateApplicationBuilder` and `WebApplication.CreateBuilder`, and returns the builder as its own type:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddMyAppAmbientContexts();
```

Context names are compared without regard to case, so `ClientId` and `clientid` cannot both be declared.

The generated `I{Name}Context` and `I{Name}Accessor` interfaces are `public` when the value type is public. When the value type, or any type it is built from, is not public, the interfaces are generated as `internal` so that they can still expose it. Set `Accessibility` to make the choice explicit:

```csharp
// A build error (MAACGEN012) if TenantInfo ever stops being public, instead of a silently internal API.
[assembly: AmbientContext(typeof(TenantInfo), "Tenant", Accessibility = AmbientContextAccessibility.Public)]

// Nothing generated for this context is public, including its Add{Name}Context method.
[assembly: AmbientContext(typeof(Guid), "RequestId", Accessibility = AmbientContextAccessibility.Internal)]
```

A library that publishes a context should declare it `Public`.

The aggregate registration classes are generated into `Microsoft.Extensions.DependencyInjection` and `Microsoft.Extensions.Hosting`, so the methods are found without an extra `using`. To keep generated types out of those namespaces, name your own:

```csharp
[assembly: AmbientContextRegistration("AddMyAppAmbientContexts", Namespace = "MyApp.Registration")]
```

## Sharing A Context Across Assemblies

A context belongs to the assembly that declares it. Two assemblies that each declare `TenantId` get two separate contexts that never see each other's values, even with the same name and value type. To share one, declare it once, in the assembly that owns it, and have the others reference that assembly and inject its `ITenantIdContext` and `ITenantIdAccessor`. The generator reports `MAACGEN014` when a context is declared again in an assembly that already references one of the same name.

Inject the generated context and accessor interfaces:

```csharp
public sealed class Worker
{
    private readonly IClientIdContext _clientIdContext;
    private readonly IClientIdAccessor _clientIdAccessor;

    public Worker(IClientIdContext clientIdContext, IClientIdAccessor clientIdAccessor)
    {
        _clientIdContext = clientIdContext;
        _clientIdAccessor = clientIdAccessor;
    }

    public Task RunAsync(Guid clientId, CancellationToken cancellationToken)
    {
        return _clientIdContext.ExecuteAsClientIdAsync(clientId, ct =>
        {
            Console.WriteLine(_clientIdAccessor.Current);
            return Task.CompletedTask;
        }, cancellationToken);
    }
}
```

Generated context interfaces also provide synchronous `ExecuteAs*` overloads for `Action` and `Func<TResult>`. Asynchronous execution accepts Task-returning delegates, so ordinary `async` lambdas compile without delegate casts.

## Reading Current

`Current` returns the value for the active ambient scope. Accessing `Current` outside a matching `ExecuteAs*` or `ExecuteAs*Async` scope throws `AmbientContextMissingException`.

`TryGetCurrent` and `CurrentOrDefault` are available for optional reads. Generated value-type accessors expose nullable `CurrentOrDefault`, for example `Guid?`.

The low-level `AmbientContextRuntime<TContext, TValue>` offers `TryGetCurrent` and `HasCurrent` only. It has no `CurrentOrDefault`, because for a value type that could only return `default(TValue)`, such as `Guid.Empty`, which is indistinguishable from a real value.

## Null Values

Ambient values are non-null. Passing `null` for a reference-type context throws `AmbientContextNullValueException`.

## Nested Scopes

Nested scopes restore the previous value when they complete. Different contexts are isolated by generated marker types, so `ClientId` and `CorrelationId` can both use `Guid` without colliding.

Exceptions inside `ExecuteAs*Async` do not leak context state. The previous value is restored whether the delegate completes or throws, and the delegate's exception is never replaced by a scope error.

If the ambient value is replaced or cleared underneath a scope, for example by `ExecutionContext.Restore` inside the delegate, the scope throws `AmbientContextStackCorruptionException` when it ends, even though the delegate completed. This is deliberate: part of the delegate ran under a different value than the scope established, so its result is not returned as if nothing had happened.

## Long-Lived Objects

Anything created inside a scope that outlives it can keep the scope's value. This is the most serious trap when the ambient value isolates tenants, because the value then reaches work that belongs to someone else:

* A `System.Threading.Timer` captures the `ExecutionContext` when it is constructed, and every tick runs with it. Create timers outside any scope or inside `ExecuteWithout*`. The analyzers report this as `MAAC0010`.
* A `Lazy<T>`, cache entry, or singleton that reads `Current` while it is being built stores that one value for every later caller, whichever scope they are in. Cache per value (for example, keyed by tenant), or read `Current` at the point of use instead of at construction.
* Registrations such as `CancellationToken.Register` and event handlers capture the `ExecutionContext` too. They are fine when they live no longer than the scope.

No analyzer can see cached values, so treat any `Current` read whose result is stored as something to review.

## Shared Across Service Providers

Each context has one ambient value per asynchronous flow, shared by every service provider in the process. A value established through `IClientIdContext` resolved from one container is visible through `IClientIdAccessor` resolved from another, which keeps integration tests that build their own containers consistent with the application under test. Concurrent flows, such as parallel requests or parallel tests, still observe only their own values.

## ExecutionContext Flow

AmbientContext uses `AsyncLocal<T>`. `AsyncLocal<T>` values flow with .NET's `ExecutionContext`.

This means work started inside an `ExecuteAs*` scope captures the current ambient value:

```csharp
await clientIdContext.ExecuteAsClientIdAsync(clientId, async ct =>
{
    _ = Task.Run(ProcessLaterAsync);
}, cancellationToken);
```

The queued task still observes the `ClientId` after `ExecuteAsClientIdAsync` has completed. This is expected .NET behavior, and it is what you want for work the scope awaits: `await Task.Run(...)` inside a scope reads the ambient value normally.

### Detaching Work From One Context

For fire-and-forget work that must not inherit a context, schedule it inside the generated `ExecuteWithout*` method:

```csharp
await clientIdContext.ExecuteAsClientIdAsync(clientId, async ct =>
{
    clientIdContext.ExecuteWithoutClientId(() =>
    {
        _ = Task.Run(ProcessLaterAsync);
    });
}, cancellationToken);
```

`ExecuteWithoutClientId` clears only the `ClientId` value for the duration of the delegate and restores it afterwards. Everything else in the `ExecutionContext` keeps flowing into the detached work: other ambient contexts, `Activity.Current`, logging scopes, and culture. `ExecuteWithout*Async` overloads do the same across awaits.

### Detaching Work From Everything

`ExecutionContext.SuppressFlow` cuts off the entire `ExecutionContext`, not just ambient contexts. Use it when detached work must start from a clean slate, and expect it to lose its tracing parent and logging scopes as well:

```csharp
AmbientContextFlow.SuppressFor(() =>
{
    _ = Task.Run(ProcessLaterAsync);
});
```

`AmbientContextFlow.SuppressFor` is a helper for `using (ExecutionContext.SuppressFlow()) { ... }`. Only suppress flow around the scheduling call, never across an `await`: `AsyncFlowControl` must be undone on the thread that created it.

An asynchronous scope cannot start while flow is suppressed, because its value could not survive the first `await`. `ExecuteAs*Async` and `ExecuteWithout*Async` throw `AmbientContextFlowSuppressedException` in that case, before running the delegate. So do the synchronous `ExecuteAs*` and `ExecuteWithout*` methods when they are given an asynchronous delegate, such as an `async` lambda. Start the scope inside the scheduled work instead:

```csharp
AmbientContextFlow.SuppressFor(() =>
{
    _ = Task.Run(() => clientIdContext.ExecuteAsClientIdAsync(otherClientId, ProcessAsync));
});
```

## Deferred Execution

The opposite problem occurs with work that is described inside a scope but executed after it ends. LINQ queries, `IQueryable<T>` (including Entity Framework Core queries), `IAsyncEnumerable<T>`, iterator methods, and lazily evaluated delegates all read ambient values when they run, not when they are created:

```csharp
// The query runs when the caller enumerates it, after the scope has ended.
var orders = await clientIdContext.ExecuteAsClientIdAsync(
    clientId,
    _ => Task.FromResult(db.Orders.Where(order => order.Total > 100)));
```

Materialize results inside the scope instead:

```csharp
var orders = await clientIdContext.ExecuteAsClientIdAsync(
    clientId,
    cancellationToken => db.Orders.Where(order => order.Total > 100).ToListAsync(cancellationToken));
```

Reading `Current` makes this failure loud: enumeration outside a scope throws `AmbientContextMissingException`. `CurrentOrDefault` and `TryGetCurrent` turn the same mistake into silently missing values, so avoid them anywhere the value guards data access.

## Analyzer Warnings

`AmbientContext.Analyzers` reports:

* Detached work started inside `ExecuteAs*` and `ExecuteAs*Async` lambdas: a `Task.Run` or `Task.Factory.StartNew` whose task is dropped, `ThreadPool.QueueUserWorkItem`, `Thread.Start`, and a `System.Threading.Timer` that is created there. Tasks that are awaited, returned, or stored are not reported, and neither is work scheduled inside `ExecuteWithout*`, `ExecutionContext.SuppressFlow`, or `AmbientContextFlow.SuppressFor`.
* Deferred queries and sequences returned from an ambient scope. `IQueryable<T>` and `IAsyncEnumerable<T>` results are always reported. An `IEnumerable<T>` result is reported only when the delegate visibly returns a lazy sequence, such as a LINQ operator, a query expression, or an iterator method, because the same interface also fronts materialized lists.
* Entity Framework Core query filters that read optional ambient values, directly or through a `DbContext` property or method that the filter calls.
* Ambient values captured once by a `DbContext` constructor, field initializer, or `OnModelCreating`.

Detached work is also reported when it is started by a method that the lambda calls. Calls are followed a few levels deep through methods declared in the same project; calls through interfaces, delegates, and other assemblies are not followed. These call-site warnings are produced at the end of compilation, so they appear on build rather than while typing.

The current analyzer rule inventory is maintained in:

* [Shipped analyzer rules](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Analyzers/AnalyzerReleases.Shipped.md)
* [Unshipped analyzer rules](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Analyzers/AnalyzerReleases.Unshipped.md)

Generator diagnostics are maintained in the [generator diagnostics inventory](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Generators/GeneratorDiagnostics.md).

* [Shipped generator diagnostics](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Generators/AnalyzerReleases.Shipped.md)
* [Unshipped generator diagnostics](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Generators/AnalyzerReleases.Unshipped.md)

## Migrating From 2.x

Version 3.0 targets .NET 10 and .NET 11 and changes a few behaviors:

* .NET 8 is no longer a target. Building requires the .NET 10 SDK or later.
* The package depends on `Microsoft.Extensions.DependencyInjection.Abstractions` instead of the full container. Add a `Microsoft.Extensions.DependencyInjection` reference if your project relied on getting `ServiceCollection` or `BuildServiceProvider` transitively.
* Generated `I{Name}Context` interfaces gain `ExecuteWithout{Name}` and `ExecuteWithout{Name}Async` members. Hand-written implementations, such as test fakes, must add them.
* `ExecuteAs*Async` throws for a `null` value, a `null` delegate, or suppressed `ExecutionContext` flow when it is called, instead of returning a faulted task.
* `AmbientContextRuntime<TContext, TValue>.CurrentOrDefault` is removed. Use `TryGetCurrent` or `HasCurrent`. Generated accessors keep `CurrentOrDefault`.
* Contexts whose value type is not public now generate `internal` interfaces instead of failing to compile. Declare `Accessibility = AmbientContextAccessibility.Public` on contexts a library publishes, so that this can never happen silently.
* Context names that differ only by case are rejected with `MAACGEN002`.
* Ambient values are shared by every service provider in the process. See [Shared Across Service Providers](#shared-across-service-providers).
* Analyzer rules `MAAC0002` and `MAAC0004` no longer report tasks that are awaited, returned, or stored.

## Migrating From 1.x

Version 2.0 intentionally reduces the public API surface:

* Inject generated `I{Name}Context` interfaces instead of concrete `{Name}Context` classes.
* Replace `AddAmbientContext()` with selective `Add{Name}Context()` calls, or opt into a uniquely named aggregate method with `AmbientContextRegistrationAttribute`.
* Replace `ValueTask` delegates with Task-returning delegates.
* Use `AmbientContextRuntime<TContext, TValue>` when directly consuming the low-level runtime API.

## Observability

AmbientContext does not emit OpenTelemetry spans, scopes, or metrics by default.

Ambient values are often tenant, client, user, correlation, or workflow identifiers. Automatically attaching those values to spans or meter tags can create high-cardinality telemetry, increase export cost, and accidentally expose sensitive application data.

Prefer adding metrics and spans at the application boundary where the ambient value has domain meaning. Consumer code can read generated accessors such as `IClientIdAccessor` and decide which values are safe to record, which should be hashed or bucketed, and which should never leave process memory.

## Integration Patterns

See the [integration patterns guide](docs/integration-patterns.md) for:

* ASP.NET Core middleware and endpoint filters.
* GraphQL request and resolver middleware.
* GraphQL DataLoader batching considerations.
* Message envelope and parallel-consumer patterns.
* Entity Framework Core query filters, DbContext pooling, and work without an ambient scope.
* Integration testing with `WebApplicationFactory` and `TestServer`.
* Multiple ambient values and fire-and-forget work.

## Building

Building needs the .NET 11 SDK, and running the tests also needs the .NET 10 runtime. The dev container provides both. `sh eng/ci.sh all` runs restore, the formatting check, build, and tests exactly as continuous integration does; both the GitHub and the Forgejo workflows call that script.

The source that the generator emits is public API. It is pinned by snapshot files under `test/AmbientContext.Generator.Tests/Snapshots`; see `GeneratedSourceSnapshotTests` for how to accept an intended change.

## Resources

* [GitHub repository](https://github.com/MarsArmories/AmbientContext)
* [NuGet package](https://www.nuget.org/packages/MarsArmories.AmbientContext)
* [Sample project](https://github.com/MarsArmories/AmbientContext/tree/main/samples/AmbientContext.Sample)
* [ASP.NET Core sample](https://github.com/MarsArmories/AmbientContext/tree/main/samples/AmbientContext.AspNetCore.Sample)
* [Messaging sample](https://github.com/MarsArmories/AmbientContext/tree/main/samples/AmbientContext.Messaging.Sample)
* [Changelog](https://github.com/MarsArmories/AmbientContext/blob/main/CHANGELOG.md)
* [Security policy](https://github.com/MarsArmories/AmbientContext/blob/main/SECURITY.md)
* [MIT license](https://github.com/MarsArmories/AmbientContext/blob/main/LICENSE)

Please use [GitHub Issues](https://github.com/MarsArmories/AmbientContext/issues) for bugs and feature requests. Report security vulnerabilities privately as described in the [security policy](https://github.com/MarsArmories/AmbientContext/blob/main/SECURITY.md).
