# AmbientContext Analyzers

[![NuGet](https://img.shields.io/nuget/v/MarsArmories.AmbientContext.Analyzers.svg)](https://www.nuget.org/packages/MarsArmories.AmbientContext.Analyzers)

`MarsArmories.AmbientContext.Analyzers` provides optional Roslyn diagnostics for projects that use [MarsArmories.AmbientContext](https://www.nuget.org/packages/MarsArmories.AmbientContext).

The analyzers identify ambient context usage that runs outside, or captures a stale value from, an ambient scope:

* Detached work started inside generated `ExecuteAs*` and `ExecuteAs*Async` scopes: a `Task.Run` or `Task.Factory.StartNew` whose task is dropped, `ThreadPool.QueueUserWorkItem`, `Thread.Start`, and a `System.Threading.Timer` that is created there. Such work captures the current `ExecutionContext` and keeps observing ambient values after the scope has completed. Tasks that are awaited, returned, or stored are not reported.
* Deferred queries and sequences returned from a scope, which run without the ambient value when enumerated later. An `IEnumerable<T>` result is reported only when the delegate visibly returns a lazy sequence.
* Entity Framework Core query filters that use `CurrentOrDefault`, `HasCurrent`, or `TryGetCurrent`, directly or through a `DbContext` member, which can silently disable the filter outside a scope.
* Ambient values read once by a `DbContext` constructor, field or property initializer, or `OnModelCreating`, which apply that value to later queries.

Detached-work warnings are not reported inside the context's `ExecuteWithout*` method, a `using` of `ExecutionContext.SuppressFlow()`, or `AmbientContextFlow.SuppressFor`.

Detached work is also reported when it is started by a method that the scope calls (`MAAC0009`). Calls are followed a few levels deep through methods declared in the same project; calls through interfaces, delegates, and other assemblies are not followed. `MAAC0009` is produced at the end of compilation, so it appears on build rather than while typing.

A manual `AsyncFlowControl.Undo()` pattern is not recognized as suppression.

## Installation

Install the package in projects where you want the diagnostics to run:

```shell
dotnet package add MarsArmories.AmbientContext.Analyzers
```

For direct project references, keep the analyzer private to the consuming project:

```xml
<PackageReference Include="MarsArmories.AmbientContext.Analyzers"
                  Version="<version>"
                  PrivateAssets="all" />
```

## Diagnostics

The current analyzer rule inventory is maintained in:

* [Shipped analyzer rules](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Analyzers/AnalyzerReleases.Shipped.md)
* [Unshipped analyzer rules](https://github.com/MarsArmories/AmbientContext/blob/main/src/AmbientContext.Analyzers/AnalyzerReleases.Unshipped.md)

## Resources

* [GitHub repository](https://github.com/MarsArmories/AmbientContext)
* [Runtime package](https://www.nuget.org/packages/MarsArmories.AmbientContext)
* [Security policy](https://github.com/MarsArmories/AmbientContext/blob/main/SECURITY.md)
* [MIT license](https://github.com/MarsArmories/AmbientContext/blob/main/LICENSE)

Please use [GitHub Issues](https://github.com/MarsArmories/AmbientContext/issues) for bugs and feature requests. Report security vulnerabilities privately as described in the [security policy](https://github.com/MarsArmories/AmbientContext/blob/main/SECURITY.md).
