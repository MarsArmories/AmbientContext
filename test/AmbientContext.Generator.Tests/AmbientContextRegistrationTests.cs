using AmbientContext.Abstractions;
using AmbientContext.Generator.Tests.Generated;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: AmbientContext(typeof(Guid), "GeneratedClientId", Namespace = "AmbientContext.Generator.Tests.Generated")]
[assembly: AmbientContext(typeof(Guid), "GeneratedNewClientId", Namespace = "AmbientContext.Generator.Tests.Generated")]
[assembly: AmbientContext(typeof(string), "GeneratedTenantId", Namespace = "AmbientContext.Generator.Tests.Generated")]
[assembly: AmbientContextRegistration("AddGeneratorTestAmbientContexts")]

namespace AmbientContext.Generator.Tests;

[TestClass]
public sealed class AmbientContextRegistrationTests
{
    [TestMethod]
    public void Configured_aggregate_registers_all_generated_contexts_idempotently()
    {
        var services = new ServiceCollection();

        services.AddGeneratorTestAmbientContexts();
        services.AddGeneratorTestAmbientContexts();
        services.AddGeneratedClientIdContext();

        using var provider = services.BuildServiceProvider();

        provider.GetService<IGeneratedClientIdAccessor>().Should().NotBeNull();
        provider.GetService<IGeneratedClientIdContext>().Should().NotBeNull();
        provider.GetService<IGeneratedTenantIdAccessor>().Should().NotBeNull();
        provider.GetService<IGeneratedTenantIdContext>().Should().NotBeNull();
        provider.GetServices<IGeneratedClientIdAccessor>().Should().ContainSingle();
        provider.GetServices<IGeneratedClientIdContext>().Should().ContainSingle();
    }

    [TestMethod]
    public void Configured_aggregate_registers_all_generated_contexts_on_host_builder()
    {
        var hostBuilder = new HostBuilder();

        hostBuilder.AddGeneratorTestAmbientContexts();

        using var host = hostBuilder.Build();

        host.Services.GetService<IGeneratedClientIdAccessor>().Should().NotBeNull();
        host.Services.GetService<IGeneratedClientIdContext>().Should().NotBeNull();
        host.Services.GetService<IGeneratedTenantIdAccessor>().Should().NotBeNull();
        host.Services.GetService<IGeneratedTenantIdContext>().Should().NotBeNull();
    }

    [TestMethod]
    public async Task Generated_context_supports_sync_and_async_execution()
    {
        var services = new ServiceCollection();
        services.AddGeneratedClientIdContext();

        using var provider = services.BuildServiceProvider();
        var context = provider.GetRequiredService<IGeneratedClientIdContext>();
        var accessor = provider.GetRequiredService<IGeneratedClientIdAccessor>();
        var clientId = Guid.NewGuid();

        var syncResult = context.ExecuteAsGeneratedClientId(clientId, () => accessor.Current);
        var asyncResult = await context.ExecuteAsGeneratedClientIdAsync(clientId, async _ =>
        {
            await Task.Yield();
            return accessor.Current;
        });

        syncResult.Should().Be(clientId);
        asyncResult.Should().Be(clientId);
        accessor.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public async Task Async_lambda_passed_to_synchronous_name_observes_value_until_completion()
    {
        using var provider = new ServiceCollection().AddGeneratedClientIdContext().BuildServiceProvider();
        var context = provider.GetRequiredService<IGeneratedClientIdContext>();
        var accessor = provider.GetRequiredService<IGeneratedClientIdAccessor>();
        var clientId = Guid.NewGuid();
        var release = new TaskCompletionSource();
        var observed = default(Guid?);

        var execution = context.ExecuteAsGeneratedClientId(clientId, async () =>
        {
            await release.Task;
            observed = accessor.CurrentOrDefault;
        });
        var result = await context.ExecuteAsGeneratedClientId(clientId, async () =>
        {
            await Task.Yield();
            return accessor.Current;
        });

        execution.IsCompleted.Should().BeFalse();
        release.SetResult();
        await execution;

        observed.Should().Be(clientId);
        result.Should().Be(clientId);
        accessor.HasCurrent.Should().BeFalse();
    }

    [TestMethod]
    public void Contexts_from_different_service_providers_share_the_current_value()
    {
        using var appProvider = new ServiceCollection().AddGeneratedClientIdContext().BuildServiceProvider();
        using var testProvider = new ServiceCollection().AddGeneratedClientIdContext().BuildServiceProvider();
        var accessor = appProvider.GetRequiredService<IGeneratedClientIdAccessor>();
        var clientId = Guid.NewGuid();

        testProvider.GetRequiredService<IGeneratedClientIdContext>().ExecuteAsGeneratedClientId(
            clientId,
            () => accessor.Current.Should().Be(clientId));
    }

    [TestMethod]
    public void Contexts_with_the_same_value_type_are_independent()
    {
        using var provider = new ServiceCollection()
            .AddGeneratedClientIdContext()
            .AddGeneratedNewClientIdContext()
            .BuildServiceProvider();
        var clientId = Guid.NewGuid();
        var newClientIdAccessor = provider.GetRequiredService<IGeneratedNewClientIdAccessor>();

        provider.GetRequiredService<IGeneratedClientIdContext>().ExecuteAsGeneratedClientId(
            clientId,
            () => newClientIdAccessor.HasCurrent.Should().BeFalse());
    }

    [TestMethod]
    public void Value_type_CurrentOrDefault_is_null_without_a_scope()
    {
        using var provider = new ServiceCollection().AddGeneratedClientIdContext().BuildServiceProvider();
        var accessor = provider.GetRequiredService<IGeneratedClientIdAccessor>();

        accessor.CurrentOrDefault.Should().BeNull();
        provider.GetRequiredService<IGeneratedClientIdContext>().ExecuteAsGeneratedClientId(
            Guid.Empty,
            () => accessor.CurrentOrDefault.Should().Be(Guid.Empty));
    }

    [TestMethod]
    public void Configured_aggregate_registers_all_generated_contexts_on_host_application_builder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);

        // The builder comes back as its own type, so calls can keep chaining on it.
        HostApplicationBuilder returned = builder.AddGeneratorTestAmbientContexts();

        using var host = returned.Build();

        host.Services.GetService<IGeneratedClientIdAccessor>().Should().NotBeNull();
        host.Services.GetService<IGeneratedTenantIdContext>().Should().NotBeNull();
    }

    [TestMethod]
    public async Task Work_scheduled_inside_ExecuteWithout_does_not_inherit_that_context()
    {
        using var provider = new ServiceCollection().AddGeneratorTestAmbientContexts().BuildServiceProvider();
        var clientIdContext = provider.GetRequiredService<IGeneratedClientIdContext>();
        var clientIdAccessor = provider.GetRequiredService<IGeneratedClientIdAccessor>();
        var tenantIdContext = provider.GetRequiredService<IGeneratedTenantIdContext>();
        var tenantIdAccessor = provider.GetRequiredService<IGeneratedTenantIdAccessor>();
        Task<(bool HasClientId, string? TenantId)>? detached = null;

        await tenantIdContext.ExecuteAsGeneratedTenantIdAsync("tenant-1", cancellationToken =>
            clientIdContext.ExecuteAsGeneratedClientIdAsync(
                Guid.NewGuid(),
                _ =>
                {
                    clientIdContext.ExecuteWithoutGeneratedClientId(() =>
                    {
                        clientIdAccessor.HasCurrent.Should().BeFalse();
                        detached = Task.Run(() => (clientIdAccessor.HasCurrent, tenantIdAccessor.CurrentOrDefault));
                    });

                    clientIdAccessor.HasCurrent.Should().BeTrue();
                    return Task.CompletedTask;
                },
                cancellationToken));

        // Only the named context is cut off; everything else in the ExecutionContext still flows.
        (await detached!).Should().Be((false, "tenant-1"));
    }

    [TestMethod]
    public async Task ExecuteWithoutAsync_clears_the_value_across_awaits_and_restores_it()
    {
        using var provider = new ServiceCollection().AddGeneratedClientIdContext().BuildServiceProvider();
        var context = provider.GetRequiredService<IGeneratedClientIdContext>();
        var accessor = provider.GetRequiredService<IGeneratedClientIdAccessor>();
        var clientId = Guid.NewGuid();

        await context.ExecuteAsGeneratedClientIdAsync(clientId, async cancellationToken =>
        {
            var seenInside = await context.ExecuteWithoutGeneratedClientIdAsync(
                async _ =>
                {
                    await Task.Yield();
                    return accessor.CurrentOrDefault;
                },
                cancellationToken);

            seenInside.Should().BeNull();
            accessor.Current.Should().Be(clientId);
        });
    }
}
