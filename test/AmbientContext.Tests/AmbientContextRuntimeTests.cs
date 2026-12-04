using AmbientContext.Abstractions;
using AmbientContext.Core;
using AwesomeAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AmbientContext.Tests;

[TestClass]
public sealed class AmbientContextRuntimeTests
{
    [TestMethod]
    public void Current_throws_when_value_is_missing()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, Guid>("ClientId");

        var act = () => runtime.Current;

        act.Should().Throw<AmbientContextMissingException>()
            .Which.ContextName.Should().Be("ClientId");
    }

    [TestMethod]
    public void Optional_reads_report_a_missing_value()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        runtime.HasCurrent.Should().BeFalse();
        runtime.TryGetCurrent(out var value).Should().BeFalse();
        value.Should().BeNull();
    }

    [TestMethod]
    public void Execute_exposes_current_value_and_restores_it()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, Guid>("ClientId");
        var value = Guid.NewGuid();

        runtime.Execute(value, () => runtime.Current.Should().Be(value));

        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public void Execute_returns_result()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var result = runtime.Execute("tenant-1", () => runtime.Current.Length);

        result.Should().Be(8);
    }

    [TestMethod]
    public void Execute_restores_previous_value_after_exception()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var act = () => runtime.Execute("outer", () => throw new InvalidOperationException("boom"));

        act.Should().Throw<InvalidOperationException>();
        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public async Task ExecuteAsync_accepts_an_async_lambda_without_a_cast()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, Guid>("ClientId");
        var value = Guid.NewGuid();

        await runtime.ExecuteAsync(value, async _ =>
        {
            await Task.Yield();
            runtime.Current.Should().Be(value);
        });

        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public async Task ExecuteAsync_restores_previous_value_after_completion()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        await runtime.ExecuteAsync("outer", async cancellationToken =>
        {
            await runtime.ExecuteAsync("inner", _ =>
            {
                runtime.Current.Should().Be("inner");
                return Task.CompletedTask;
            }, cancellationToken);

            runtime.Current.Should().Be("outer");
        });

        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public async Task ExecuteAsync_restores_previous_value_after_exception()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var act = () => runtime.ExecuteAsync(
            "outer",
            _ => throw new InvalidOperationException("boom"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public async Task Different_contexts_are_independent()
    {
        var clientRuntime = CreateRuntime<ClientIdContextMarker, Guid>("ClientId");
        var tenantRuntime = CreateRuntime<TenantIdContextMarker, string>("TenantId");
        var clientId = Guid.NewGuid();

        await clientRuntime.ExecuteAsync(clientId, async cancellationToken =>
        {
            await tenantRuntime.ExecuteAsync("tenant-1", _ =>
            {
                clientRuntime.Current.Should().Be(clientId);
                tenantRuntime.Current.Should().Be("tenant-1");
                return Task.CompletedTask;
            }, cancellationToken);

            clientRuntime.Current.Should().Be(clientId);
            tenantRuntime.HasCurrent.Should().BeFalse();
        });
    }

    [TestMethod]
    public async Task CancellationToken_is_passed_to_delegate()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");
        using var cancellationTokenSource = new CancellationTokenSource();
        var observed = default(CancellationToken);

        await runtime.ExecuteAsync("tenant-1", cancellationToken =>
        {
            observed = cancellationToken;
            return Task.CompletedTask;
        }, cancellationTokenSource.Token);

        observed.Should().Be(cancellationTokenSource.Token);
    }

    [TestMethod]
    public async Task Task_result_overload_returns_result()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var result = await runtime.ExecuteAsync("tenant-1", _ => Task.FromResult(42));

        result.Should().Be(42);
    }

    [TestMethod]
    public void Null_reference_value_throws()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var act = () => runtime.Execute(null!, () => { });

        act.Should().Throw<AmbientContextNullValueException>()
            .Which.ContextName.Should().Be("TenantId");
    }

    [TestMethod]
    public void Execute_does_not_mask_delegate_exception_when_scope_is_corrupted()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");
        var outside = ExecutionContext.Capture()!;

        var act = () => runtime.Execute("tenant-1", () =>
        {
            ExecutionContext.Restore(outside);
            throw new InvalidOperationException("boom");
        });

        act.Should().Throw<InvalidOperationException>().WithMessage("boom");
        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public void Execute_restores_previous_value_before_reporting_stack_corruption()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        runtime.Execute("outer", () =>
        {
            var insideOuter = ExecutionContext.Capture()!;

            var act = () => runtime.Execute("inner", () => ExecutionContext.Restore(insideOuter));

            act.Should().Throw<AmbientContextStackCorruptionException>();
            runtime.Current.Should().Be("outer");
        });

        runtime.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public void Runtime_instances_for_the_same_context_share_the_current_value()
    {
        var first = CreateRuntime<ClientIdContextMarker, string>("TenantId");
        var second = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        first.Execute("tenant-1", () => second.Current.Should().Be("tenant-1"));

        second.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public async Task Concurrent_flows_observe_only_their_own_value()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");
        string[] tenants = ["tenant-1", "tenant-2"];
        using var bothInside = new Barrier(participantCount: 2);

        var observed = await Task.WhenAll(tenants.Select(tenant => Task.Run(() =>
            runtime.ExecuteAsync(tenant, async cancellationToken =>
            {
                // Hold both scopes open at once so the values would collide if they were shared.
                bothInside.SignalAndWait(TimeSpan.FromSeconds(30), cancellationToken);
                await Task.Yield();
                return runtime.Current;
            }))));

        observed.Should().Equal("tenant-1", "tenant-2");
    }

    [TestMethod]
    public void ExecuteAsync_reports_invalid_arguments_before_returning_a_task()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        Action nullValue = () => _ = runtime.ExecuteAsync(null!, _ => Task.CompletedTask);
        Action nullAction = () => _ = runtime.ExecuteAsync("tenant-1", (Func<CancellationToken, Task>)null!);

        // Synchronous assertions: the exception must escape the call itself, not sit in the returned task.
        nullValue.Should().Throw<AmbientContextNullValueException>();
        nullAction.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void ExecuteAsync_refuses_to_start_while_flow_is_suppressed()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");
        var started = false;

        Action act = () => _ = AmbientContextFlow.SuppressFor(() => runtime.ExecuteAsync("tenant-1", _ =>
        {
            started = true;
            return Task.CompletedTask;
        }));

        // The value cannot survive an await without ExecutionContext flow, so fail before any work is done
        // rather than report corruption once the delegate has already had its side effects.
        act.Should().Throw<AmbientContextFlowSuppressedException>()
            .Which.ContextName.Should().Be("TenantId");
        started.Should().BeFalse();
    }

    [TestMethod]
    public void Synchronous_Execute_refuses_an_asynchronous_delegate_while_flow_is_suppressed()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");
        var started = false;

        // An async lambda binds to the Func<Task> overload of the synchronous method.
        Action act = () => _ = AmbientContextFlow.SuppressFor(() => runtime.Execute("tenant-1", async () =>
        {
            started = true;
            await Task.Yield();
        }));
        Action withoutValue = () => _ = AmbientContextFlow.SuppressFor(() => runtime.ExecuteWithout(async () =>
        {
            started = true;
            await Task.Yield();
        }));

        act.Should().Throw<AmbientContextFlowSuppressedException>();
        withoutValue.Should().Throw<AmbientContextFlowSuppressedException>();
        started.Should().BeFalse();
    }

    [TestMethod]
    public void Synchronous_Execute_still_runs_synchronous_delegates_while_flow_is_suppressed()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var observed = AmbientContextFlow.SuppressFor(() => runtime.Execute("tenant-1", () => runtime.Current));

        observed.Should().Be("tenant-1");
    }

    [TestMethod]
    public async Task Scope_started_by_detached_work_keeps_its_value()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        var detached = AmbientContextFlow.SuppressFor(() => Task.Run(() =>
            runtime.ExecuteAsync("tenant-1", async _ =>
            {
                await Task.Yield();
                return runtime.Current;
            })));

        (await detached).Should().Be("tenant-1");
    }

    [TestMethod]
    public void ExecuteWithout_clears_the_value_and_restores_it()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        runtime.Execute("tenant-1", () =>
        {
            var hadValueInside = runtime.ExecuteWithout(() => runtime.HasCurrent);

            hadValueInside.Should().BeFalse();
            runtime.Current.Should().Be("tenant-1");
        });
    }

    [TestMethod]
    public void ExecuteWithout_restores_the_value_after_exception()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, string>("TenantId");

        runtime.Execute("tenant-1", () =>
        {
            var act = () => runtime.ExecuteWithout(() => throw new InvalidOperationException("boom"));

            act.Should().Throw<InvalidOperationException>();
            runtime.Current.Should().Be("tenant-1");
        });
    }

    [TestMethod]
    public void Value_type_runtime_distinguishes_a_missing_value_from_a_default_value()
    {
        var runtime = CreateRuntime<ClientIdContextMarker, Guid>("ClientId");

        // A scope that carries default(T) is still a scope: only the return value tells the two cases apart.
        runtime.TryGetCurrent(out _).Should().BeFalse();
        runtime.Execute(Guid.Empty, () => runtime.TryGetCurrent(out _).Should().BeTrue());
    }

    private static AmbientContextRuntime<TContext, TValue> CreateRuntime<TContext, TValue>(string name)
        where TContext : notnull
        where TValue : notnull
    {
        return new AmbientContextRuntime<TContext, TValue>(name);
    }

    private sealed class ClientIdContextMarker
    {
    }

    private sealed class TenantIdContextMarker
    {
    }
}
