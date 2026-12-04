# Changelog

All notable changes to this project are documented in this file.

## [Unreleased]

### Added

* Added generated `ExecuteWithout{Name}` and `ExecuteWithout{Name}Async` methods, and the matching `AmbientContextRuntime<TContext, TValue>.ExecuteWithout` and `ExecuteWithoutAsync` methods. They clear one ambient value for the duration of a delegate, so detached work can be scheduled without that value while tracing, logging scopes, and other ambient contexts keep flowing.
* Added `AmbientContextAttribute.Accessibility`, which declares the generated types `Public` or `Internal` instead of following the value type. `Public` with a value type that is not public reports `MAACGEN012`.
* Added `AmbientContextRegistrationAttribute.Namespace`, which places the generated registration classes in a namespace of your choosing instead of `Microsoft.Extensions.DependencyInjection` and `Microsoft.Extensions.Hosting`. An invalid namespace reports `MAACGEN013`.
* Added generator warning `MAACGEN014` for a context that a referenced assembly already declares under the same name, since the two do not share values.
* Added an aggregate registration overload for `IHostApplicationBuilder`, covering `Host.CreateApplicationBuilder` and `WebApplication.CreateBuilder`.
* Added `AmbientContextFlowSuppressedException`, thrown when an asynchronous scope is started while `ExecutionContext` flow is suppressed.
* Added analyzer rule `MAAC0005` for deferred queries and sequences returned from an ambient context scope.
* Added analyzer rule `MAAC0006` for optional ambient reads inside Entity Framework Core query filters, including reads made through a `DbContext` property or method that the filter calls.
* Added analyzer rule `MAAC0007` for ambient values captured by a `DbContext` constructor, initializer, or `OnModelCreating`.
* Added analyzer rule `MAAC0008` for `Thread.Start` inside an ambient context scope.
* Added analyzer rule `MAAC0009` for a method called inside an ambient context scope that starts detached work, followed through calls to other methods in the same compilation.
* Added analyzer rule `MAAC0010` for a `System.Threading.Timer` created inside an ambient context scope, which keeps the scope's value on every later tick.
* Added XML documentation to the generated public interfaces and registration methods.
* Documented deferred execution, Entity Framework Core usage, endpoint filter limitations, and integration testing.

### Changed

* **Breaking:** The packages now target .NET 10 and .NET 11. .NET 8 reached end of support and is no longer a target.
* **Breaking:** The package depends on `Microsoft.Extensions.DependencyInjection.Abstractions` instead of `Microsoft.Extensions.DependencyInjection`. Projects that build a `ServiceProvider` directly and relied on the transitive reference must reference the container package themselves.
* **Breaking:** Generated `I{Name}Context` interfaces have new `ExecuteWithout{Name}` members, which hand-written implementations must add.
* **Breaking:** `ExecuteAs*Async` now throws for a `null` value or delegate when it is called, instead of returning a faulted task.
* **Breaking:** Starting an asynchronous scope while `ExecutionContext` flow is suppressed now throws `AmbientContextFlowSuppressedException` before the delegate runs. This includes passing an asynchronous delegate to the synchronous `ExecuteAs*` and `ExecuteWithout*` methods. Previously the delegate ran, lost the value at its first `await`, and the call then failed with `AmbientContextStackCorruptionException`.
* **Breaking:** Context names that differ only by case are rejected with `MAACGEN002`. They previously crashed the generator.
* **Breaking:** Removed `AmbientContextRuntime<TContext, TValue>.CurrentOrDefault`. For a value type it returned `default(TValue)`, such as `Guid.Empty`, when no value was available, which could not be told apart from a real value. Use `TryGetCurrent` or `HasCurrent`; generated accessors keep their nullable `CurrentOrDefault`.
* Each target framework now depends on its matching `Microsoft.Extensions` abstractions: the 10.x packages for .NET 10, and the copies built into the framework for .NET 11.
* The source generator and analyzers are built against Roslyn 5.0, so they load in every .NET 10 and later SDK instead of requiring a recent feature band.
* Ambient values are now shared by every runtime instance for the same context, including instances from different service providers. Concurrent asynchronous flows remain isolated.
* Fire-and-forget analyzer rules `MAAC0002` through `MAAC0004` now also inspect synchronous `ExecuteAs*` delegates.
* Analyzer rules `MAAC0002` and `MAAC0004` now report only tasks that are dropped. A task that is awaited, returned, passed on, or stored belongs to the scope and is no longer reported.
* Analyzer flow-suppression detection is now based on symbols and also recognizes `using` declarations, `using` statements that declare a variable, and the context's `ExecuteWithout*` method.
* The source generator caches its output, so it no longer regenerates sources on every edit.
* The symbol package now includes symbols for `AmbientContext.Abstractions`.
* The GitHub and Forgejo workflows now run the same `eng/ci.sh` script, and the assembly, file, and package-validation baseline versions are derived from `VersionPrefix`.

### Fixed

* Contexts whose value type is not public no longer fail to compile. Their generated interfaces are `internal`.
* Generated code no longer fails to compile when the consuming project declares types or namespaces named like framework ones, such as `Task`, `Action`, or `System`.
* Declaring context names where one is the other prefixed with `I`, such as `Foo` and `IFoo`, now reports `MAACGEN008` instead of generating duplicate types.
* `MAACGEN008` is no longer reported when a referenced assembly declares the same context name in the same namespace.
* A namespace with a C# keyword as a segment now reports `MAACGEN006` instead of generating code that does not compile.
* A file-local value type now reports `MAACGEN004` instead of generating code that does not compile.
* Generated value-type accessors now return `null` from `CurrentOrDefault` when no value is available, instead of the type's default value such as `Guid.Empty`.
* An exception thrown by an `ExecuteAs*` delegate is no longer replaced by `AmbientContextStackCorruptionException`, and the previous value is restored before stack corruption is reported.
* `AmbientContextStackCorruptionException` no longer describes disposing scopes, which the API has not exposed since 2.0.
* Analyzer rule `MAAC0005` no longer reports a materialized collection returned as `IEnumerable<T>`.

## [2.0.0] - 2026-06-05

### Added

* Added optional `AmbientContextRegistrationAttribute` for collision-resistant, assembly-specific aggregate registration methods.
* Added generated `I{Name}Context` interfaces and synchronous `ExecuteAs{Name}` overloads.
* Added generator diagnostics for invalid namespaces, open generic values, duplicate or invalid aggregate registration declarations, and generated name collisions.
* Added approved public API snapshots and NuGet package validation.
* Added integration guidance and buildable ASP.NET Core and message-processing samples.

### Changed

* Consolidated the public core runtime into `AmbientContextRuntime<TContext, TValue>`.
* Generated markers, accessors, context implementations, constructors, and registration helpers are now internal.
* Generated dependency injection registration is idempotent.
* Analyzer matching now identifies generated AmbientContext methods semantically.

### Removed

* Removed public `ValueTask` execution overloads in favor of unambiguous Task-based delegates.
* Removed the collision-prone parameterless `AddAmbientContext()` aggregate methods.
* Removed the unused `MAAC0001` analyzer rule.
* Removed the previous public accessor, runner, state, and options infrastructure types.

### Fixed

* Updated Forgejo package publishing to use a dedicated package-scoped personal access token and support retrying an existing release tag manually.
* Enabled automatic NuGet.org trusted publishing for release tag pushes while retaining safe manual retries for existing tags.
* Publishing workflows now create idempotent GitHub and Forgejo releases from the matching changelog section after packages are published.

## [1.1.0] - 2026-06-05

### Added

* Added source-generated `AddAmbientContext()` helpers for `IServiceCollection` and `IHostBuilder` that register every ambient context declared in the consuming assembly.
* Added integration coverage for aggregate dependency injection and generic host registration.

### Changed

* Generated registration implementation helpers are now file-local types to avoid collisions in consuming projects.
* Updated the sample and primary documentation to use aggregate registration by default.

## [1.0.0] - 2026-05-31

### Added

* Strongly typed ambient context wrappers over `AsyncLocal<T>`.
* Source-generated named context APIs, accessors, and dependency injection registration helpers.
* Optional Roslyn diagnostics for fire-and-forget work that may capture ambient values.
* Support for .NET 8 and .NET 10.

## [0.1.0-alpha.3] - 2026-05-31

### Changed

* Added NuGet installation guidance and repository resource links.
* Added a dedicated README for the optional analyzer package.

## [0.1.0-alpha.2] - 2026-05-31

### Changed

* Refined package metadata and repository configuration for public preview publication.

## [0.1.0-alpha.1] - 2026-05-31

### Added

* Initial preview packages.

[Unreleased]: https://github.com/MarsArmories/AmbientContext/compare/v2.0.0...HEAD
[2.0.0]: https://github.com/MarsArmories/AmbientContext/compare/v1.1.0...v2.0.0
[1.1.0]: https://github.com/MarsArmories/AmbientContext/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/MarsArmories/AmbientContext/compare/v0.1.0-alpha.3...v1.0.0
[0.1.0-alpha.3]: https://github.com/MarsArmories/AmbientContext/compare/v0.1.0-alpha.2...v0.1.0-alpha.3
[0.1.0-alpha.2]: https://github.com/MarsArmories/AmbientContext/compare/v0.1.0-alpha.1...v0.1.0-alpha.2
[0.1.0-alpha.1]: https://github.com/MarsArmories/AmbientContext/releases/tag/v0.1.0-alpha.1
