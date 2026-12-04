# Integration Patterns

AmbientContext works best at application boundaries. Extract and validate a value from the incoming request or message, then wrap the complete downstream operation in the generated `ExecuteAs*Async` method.

```csharp
await clientIdContext.ExecuteAsClientIdAsync(
    clientId,
    cancellationToken => HandleAsync(request, cancellationToken),
    cancellationToken);
```

The delegate-based API keeps scope lifetime explicit and guarantees that the previous value is restored after completion or failure.

## ASP.NET Core Middleware

Middleware is a good fit when a value comes from a header or another request-wide source.

```csharp
public async Task InvokeAsync(
    HttpContext httpContext,
    IClientIdContext clientIdContext)
{
    if (!Guid.TryParse(
        httpContext.Request.Headers["X-Client-Id"],
        out var clientId))
    {
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    await clientIdContext.ExecuteAsClientIdAsync(
        clientId,
        _ => _next(httpContext),
        httpContext.RequestAborted);
}
```

Place the middleware after components needed to authenticate or normalize the value, and before components that read the generated accessor.

Treat headers as untrusted input. Authentication and authorization should establish whether the caller may act for the supplied tenant, client, or user identifier.

The sample registers `ClientIdHeaderMiddleware` globally with
`app.UseMiddleware<ClientIdHeaderMiddleware>()`. Its route-filter endpoint then
demonstrates a nested, route-derived override within that request-wide context.
See `samples/AmbientContext.AspNetCore.Sample`.

## ASP.NET Core Endpoint Filters

Endpoint filters are useful when the value comes from route values, bound arguments, or a parsed request body. The filter can read the bound value and wrap the remainder of the endpoint pipeline.

```csharp
public async ValueTask<object?> InvokeAsync(
    EndpointFilterInvocationContext invocationContext,
    EndpointFilterDelegate next)
{
    var clientId = invocationContext.GetArgument<Guid>(0);

    return await _clientIdContext.ExecuteAsClientIdAsync(
        clientId,
        _ => next(invocationContext).AsTask(),
        invocationContext.HttpContext.RequestAborted);
}
```

The generated AmbientContext API remains Task-based. When a framework callback returns `ValueTask<T>`, adapt that framework result with `AsTask()` at the boundary.

An endpoint filter only wraps the handler call. The framework writes the response after the filter returns, so anything the handler returns lazily is enumerated outside the ambient scope. Returning an Entity Framework Core query, `IAsyncEnumerable<T>`, or a LINQ projection from an endpoint behind this filter runs that query without the ambient value. Prefer middleware, which wraps response writing too, when a value must apply to the whole request. When an endpoint filter is the right fit, have the handler materialize its results, for example with `ToListAsync`, before returning them.

## GraphQL

GraphQL request or resolver middleware follows the same pattern:

1. Read the identifier from authenticated request state, arguments, or the operation context.
2. Validate authorization before establishing the ambient value.
3. Wrap the complete downstream request or resolver delegate in `ExecuteAs*Async`.

Request middleware is appropriate when one value applies to the entire operation. Resolver middleware is more appropriate when different fields may establish different values.

Be careful with parallel resolver execution. Ambient values flow through the captured `ExecutionContext`, but a value should never be mutated and assumed to affect sibling work that has already been scheduled.

## GraphQL DataLoaders

DataLoaders batch work that may originate from multiple resolvers. Do not use an ambient value as an invisible part of a DataLoader cache or batch key.

If tenant or client identity affects the result:

* Include it explicitly in the DataLoader key.
* Partition loaders by that identity.
* Pass it explicitly to the batch operation.

The batch operation may establish an ambient context around its own downstream work, but only after verifying that every item in the batch belongs to the same logical context.

## Message-Driven Systems

Establish ambient values once per delivered message from trusted envelope metadata, headers, keys, or validated body fields.

```csharp
await clientIdContext.ExecuteAsClientIdAsync(
    message.ClientId,
    cancellationToken => handler.HandleAsync(message, cancellationToken),
    cancellationToken);
```

Parallel message processing is supported because each asynchronous operation captures its own `ExecutionContext`. Do not establish one ambient scope around a loop that schedules work for messages belonging to different clients.

Prefer this:

```csharp
await Task.WhenAll(messages.Select(message =>
    ProcessMessageAsync(message, cancellationToken)));
```

Each `ProcessMessageAsync` call should establish its own ambient context. See `samples/AmbientContext.Messaging.Sample`.

## Entity Framework Core

### Query Filters

Read the ambient value through a member of the `DbContext` inside the filter expression:

```csharp
public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    ITenantIdAccessor tenantIdAccessor) : DbContext(options)
{
    private string CurrentTenantId => tenantIdAccessor.Current;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>().HasQueryFilter(order => order.TenantId == CurrentTenantId);
    }
}
```

Entity Framework Core builds the model once per `DbContext` type and caches it. It re-evaluates members of the `DbContext` instance on every query, but anything else in the filter is frozen into the cached model. Reading the value into a local, a static, or a field during construction or `OnModelCreating` makes the first value observed apply to every later query, which exposes one tenant's rows to another.

Injecting the accessor is safe because it is a stateless singleton. Capturing the value it returns is not. Keep the value behind a property or the accessor so that a single `DbContext` follows whichever scope is active when each query runs. This also supports background processes and internal users acting on behalf of different tenants.

Use `Current` in filters. A query that runs without a scope then throws `AmbientContextMissingException` instead of comparing against a missing value.

### DbContext Pooling

Pooled contexts are reused across requests, and their constructors run once per pooled instance. Never store the ambient value in a field of a pooled context.

Pooled contexts can only accept `DbContextOptions` in their constructor, so the accessor cannot be injected. Because the generated accessor is a stateless singleton, holding the accessor itself in a static is safe. Read the value from it through a property, per query:

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    // Assigned once at startup, for example from app.Services.GetRequiredService<ITenantIdAccessor>().
    public static ITenantIdAccessor TenantIdAccessor { get; set; } = null!;

    private string CurrentTenantId => TenantIdAccessor.Current;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>().HasQueryFilter(order => order.TenantId == CurrentTenantId);
    }
}
```

### Deferred Queries

Queries run when they are enumerated. Materialize results inside the ambient scope, and do not return an `IQueryable<T>`, `IAsyncEnumerable<T>`, or lazy-loading navigation from an `ExecuteAs*` delegate for enumeration later. See [Deferred Execution](../README.md#deferred-execution).

### Work Without an Ambient Scope

Background services, startup seeding, health checks, and administrative jobs run outside request middleware, so tenant query filters throw `AmbientContextMissingException`. Decide which kind of work it is:

* **Work on behalf of a tenant**, such as a scheduled job per tenant or a message consumer, establishes a scope for each unit of work, exactly like a request. See [Message-Driven Systems](#message-driven-systems).
* **Work across tenants**, such as seeding, reporting, or health checks, opts out at the query with `IgnoreQueryFilters()`. With Entity Framework Core 10 named query filters, ignore only the tenant filter and keep the others.

Do not represent cross-tenant access with a sentinel ambient value such as `"*"` or `Guid.Empty` that the filter treats as unfiltered. A sentinel turns a missing or mistyped scope into access to every tenant's data, and makes that access invisible at the call site.

## Integration Testing

`WebApplicationFactory<TEntryPoint>.Services` is the application's own service provider, and every provider shares the same ambient values, so a test can resolve generated contexts from either the application or its own container.

`TestServer` does not flow the test's `ExecutionContext` into requests by default. An ambient scope established around `HttpClient` calls is therefore not visible to the server. Send the value the way production callers do, such as the `X-Client-Id` header read by middleware. Only set `TestServerOptions.PreserveExecutionContext` to `true` when a test intentionally exercises in-process flow.

## Multiple Ambient Values

Nest generated context methods when an operation needs more than one value:

```csharp
await clientIdContext.ExecuteAsClientIdAsync(clientId, cancellationToken =>
    tenantIdContext.ExecuteAsTenantIdAsync(
        tenantId,
        innerCancellationToken => handler.HandleAsync(innerCancellationToken),
        cancellationToken),
    cancellationToken);
```

Each context restores independently.

## Fire-And-Forget Work

Work scheduled inside an ambient scope captures the current `ExecutionContext` by default. For detached work that must not inherit one ambient value, schedule it inside that context's `ExecuteWithout*` method. Tracing, logging scopes, and other ambient contexts keep flowing:

```csharp
clientIdContext.ExecuteWithoutClientId(() =>
{
    _ = Task.Run(ProcessLaterAsync);
});
```

For detached work that must inherit nothing at all, suppress `ExecutionContext` flow around the scheduling operation:

```csharp
AmbientContextFlow.SuppressFor(() =>
{
    _ = Task.Run(ProcessLaterAsync);
});
```

Do not suppress flow across an `await`, and do not start an `ExecuteAs*Async` scope directly inside the suppressed region. It throws `AmbientContextFlowSuppressedException`, because the value could not survive the first `await`. Establish the scope inside the scheduled work instead.
