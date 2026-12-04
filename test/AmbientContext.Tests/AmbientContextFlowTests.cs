using AmbientContext.Core;
using AwesomeAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AmbientContext.Tests;

[TestClass]
public sealed class AmbientContextFlowTests
{
    private static readonly AsyncLocal<string?> s_ambient = new();

    [TestMethod]
    public void SuppressFor_executes_action()
    {
        var called = false;

        AmbientContextFlow.SuppressFor(() => called = true);

        called.Should().BeTrue();
    }

    [TestMethod]
    public void SuppressFor_returns_result()
    {
        var result = AmbientContextFlow.SuppressFor(() => 42);

        result.Should().Be(42);
    }

    [TestMethod]
    public async Task Work_scheduled_inside_SuppressFor_does_not_inherit_ambient_state()
    {
        s_ambient.Value = "outer";

        var flowing = Task.Run(() => s_ambient.Value);
        var suppressed = AmbientContextFlow.SuppressFor(() => Task.Run(() => s_ambient.Value));

        (await flowing).Should().Be("outer");
        (await suppressed).Should().BeNull();
    }

    [TestMethod]
    public void SuppressFor_restores_flow_afterwards()
    {
        AmbientContextFlow.SuppressFor(() => ExecutionContext.IsFlowSuppressed().Should().BeTrue());

        ExecutionContext.IsFlowSuppressed().Should().BeFalse();
    }
}
