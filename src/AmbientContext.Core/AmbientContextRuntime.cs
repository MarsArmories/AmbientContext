using System.Diagnostics.CodeAnalysis;
using AmbientContext.Abstractions;

namespace AmbientContext.Core;

/// <summary>
/// Provides storage and scoped execution for an ambient context.
/// </summary>
/// <typeparam name="TContext">The marker type that isolates this ambient context.</typeparam>
/// <typeparam name="TValue">The non-null value type carried by this ambient context.</typeparam>
/// <remarks>
/// Every instance created for the same <typeparamref name="TContext"/> and <typeparamref name="TValue"/> shares one
/// ambient value per asynchronous flow. Instances are safe to use concurrently.
/// </remarks>
public sealed class AmbientContextRuntime<TContext, TValue>
    where TContext : notnull
    where TValue : notnull
{
    // Static so every runtime instance for the same marker type shares one value, even across service providers.
    // AsyncLocal already isolates concurrent flows; generated marker types isolate contexts that share a value type.
    private static readonly AsyncLocal<Frame?> s_current = new();
    private readonly string _contextName;

    /// <summary>
    /// Initializes a new instance of the <see cref="AmbientContextRuntime{TContext, TValue}"/> class.
    /// </summary>
    /// <param name="contextName">The context name used in diagnostics and exception messages.</param>
    /// <exception cref="ArgumentException"><paramref name="contextName"/> is empty or white space.</exception>
    public AmbientContextRuntime(string contextName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextName);
        _contextName = contextName;
    }

    /// <summary>
    /// Gets a value indicating whether a current ambient value exists.
    /// </summary>
    public bool HasCurrent => s_current.Value is not null;

    /// <summary>
    /// Gets the current ambient value.
    /// </summary>
    /// <exception cref="AmbientContextMissingException">No ambient value is available.</exception>
    public TValue Current
    {
        get
        {
            if (s_current.Value is not { } frame)
            {
                throw new AmbientContextMissingException(_contextName, typeof(TValue));
            }

            return frame.Value;
        }
    }

    /// <summary>
    /// Attempts to get the current ambient value.
    /// </summary>
    /// <param name="value">The current ambient value when one is available.</param>
    /// <returns><see langword="true"/> when a value is available; otherwise, <see langword="false"/>.</returns>
    public bool TryGetCurrent([NotNullWhen(true)] out TValue? value)
    {
        if (s_current.Value is { } frame)
        {
            value = frame.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Executes a delegate inside an ambient context scope.
    /// </summary>
    /// <param name="value">The ambient value visible to the delegate.</param>
    /// <param name="action">The delegate to execute.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextNullValueException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextStackCorruptionException">
    /// The delegate completed after the ambient value was replaced or cleared underneath the scope.
    /// </exception>
    public void Execute(TValue value, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        Run(CreateFrame(value), action);
    }

    /// <summary>
    /// Executes a delegate inside an ambient context scope and returns its result.
    /// </summary>
    /// <typeparam name="TResult">The delegate result type.</typeparam>
    /// <param name="value">The ambient value visible to the delegate.</param>
    /// <param name="action">The delegate to execute.</param>
    /// <returns>The result returned by <paramref name="action"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextNullValueException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextFlowSuppressedException">
    /// <typeparamref name="TResult"/> is a task type, which means the delegate is asynchronous, and
    /// <see cref="ExecutionContext"/> flow is suppressed on the calling thread.
    /// </exception>
    /// <exception cref="AmbientContextStackCorruptionException">
    /// The delegate completed after the ambient value was replaced or cleared underneath the scope.
    /// </exception>
    public TResult Execute<TResult>(TValue value, Func<TResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var frame = CreateFrame(value);
        ThrowIfTaskResultWithFlowSuppressed<TResult>();

        return Run(frame, action);
    }

    /// <summary>
    /// Executes an asynchronous delegate inside an ambient context scope.
    /// </summary>
    /// <param name="value">The ambient value visible to the delegate.</param>
    /// <param name="action">The delegate to execute.</param>
    /// <param name="cancellationToken">The token passed to <paramref name="action"/>.</param>
    /// <returns>A task that completes when <paramref name="action"/> completes.</returns>
    /// <remarks>
    /// Invalid arguments and suppressed <see cref="ExecutionContext"/> flow are reported by throwing from this
    /// method, before <paramref name="action"/> runs. Failures of <paramref name="action"/> are reported through the
    /// returned task.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextNullValueException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextFlowSuppressedException">
    /// <see cref="ExecutionContext"/> flow is suppressed on the calling thread.
    /// </exception>
    public Task ExecuteAsync(
        TValue value,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var frame = CreateFrame(value);
        ThrowIfFlowSuppressed();

        return RunAsync(frame, action, cancellationToken);
    }

    /// <summary>
    /// Executes an asynchronous delegate inside an ambient context scope and returns its result.
    /// </summary>
    /// <typeparam name="TResult">The delegate result type.</typeparam>
    /// <param name="value">The ambient value visible to the delegate.</param>
    /// <param name="action">The delegate to execute.</param>
    /// <param name="cancellationToken">The token passed to <paramref name="action"/>.</param>
    /// <returns>A task that completes with the result of <paramref name="action"/>.</returns>
    /// <remarks>
    /// Invalid arguments and suppressed <see cref="ExecutionContext"/> flow are reported by throwing from this
    /// method, before <paramref name="action"/> runs. Failures of <paramref name="action"/> are reported through the
    /// returned task.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextNullValueException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextFlowSuppressedException">
    /// <see cref="ExecutionContext"/> flow is suppressed on the calling thread.
    /// </exception>
    public Task<TResult> ExecuteAsync<TResult>(
        TValue value,
        Func<CancellationToken, Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var frame = CreateFrame(value);
        ThrowIfFlowSuppressed();

        return RunAsync(frame, action, cancellationToken);
    }

    /// <summary>
    /// Executes a delegate with no ambient value for this context, then restores the previous value.
    /// </summary>
    /// <param name="action">The delegate to execute.</param>
    /// <remarks>
    /// Work scheduled by <paramref name="action"/>, such as <see cref="Task.Run(Action)"/>, does not observe this
    /// context's value. Other ambient state, including other ambient contexts, continues to flow.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextStackCorruptionException">
    /// The delegate completed after an ambient value was established underneath the scope.
    /// </exception>
    public void ExecuteWithout(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        Run(frame: null, action);
    }

    /// <summary>
    /// Executes a delegate with no ambient value for this context, restores the previous value, and returns the
    /// delegate's result.
    /// </summary>
    /// <typeparam name="TResult">The delegate result type.</typeparam>
    /// <param name="action">The delegate to execute.</param>
    /// <returns>The result returned by <paramref name="action"/>.</returns>
    /// <remarks>
    /// Work scheduled by <paramref name="action"/>, such as <see cref="Task.Run(Action)"/>, does not observe this
    /// context's value. Other ambient state, including other ambient contexts, continues to flow.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextFlowSuppressedException">
    /// <typeparamref name="TResult"/> is a task type, which means the delegate is asynchronous, and
    /// <see cref="ExecutionContext"/> flow is suppressed on the calling thread.
    /// </exception>
    /// <exception cref="AmbientContextStackCorruptionException">
    /// The delegate completed after an ambient value was established underneath the scope.
    /// </exception>
    public TResult ExecuteWithout<TResult>(Func<TResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfTaskResultWithFlowSuppressed<TResult>();

        return Run(frame: null, action);
    }

    /// <summary>
    /// Executes an asynchronous delegate with no ambient value for this context.
    /// </summary>
    /// <param name="action">The delegate to execute.</param>
    /// <param name="cancellationToken">The token passed to <paramref name="action"/>.</param>
    /// <returns>A task that completes when <paramref name="action"/> completes.</returns>
    /// <remarks>
    /// Other ambient state, including other ambient contexts, continues to flow. Invalid arguments and suppressed
    /// <see cref="ExecutionContext"/> flow are reported by throwing from this method, before
    /// <paramref name="action"/> runs.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextFlowSuppressedException">
    /// <see cref="ExecutionContext"/> flow is suppressed on the calling thread.
    /// </exception>
    public Task ExecuteWithoutAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfFlowSuppressed();

        return RunAsync(frame: null, action, cancellationToken);
    }

    /// <summary>
    /// Executes an asynchronous delegate with no ambient value for this context and returns its result.
    /// </summary>
    /// <typeparam name="TResult">The delegate result type.</typeparam>
    /// <param name="action">The delegate to execute.</param>
    /// <param name="cancellationToken">The token passed to <paramref name="action"/>.</param>
    /// <returns>A task that completes with the result of <paramref name="action"/>.</returns>
    /// <remarks>
    /// Other ambient state, including other ambient contexts, continues to flow. Invalid arguments and suppressed
    /// <see cref="ExecutionContext"/> flow are reported by throwing from this method, before
    /// <paramref name="action"/> runs.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="AmbientContextFlowSuppressedException">
    /// <see cref="ExecutionContext"/> flow is suppressed on the calling thread.
    /// </exception>
    public Task<TResult> ExecuteWithoutAsync<TResult>(
        Func<CancellationToken, Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfFlowSuppressed();

        return RunAsync(frame: null, action, cancellationToken);
    }

    private static void Run(Frame? frame, Action action)
    {
        var scope = Scope.Enter(frame);
        try
        {
            action();
        }
        catch
        {
            scope.Abandon();
            throw;
        }

        scope.Complete();
    }

    private static TResult Run<TResult>(Frame? frame, Func<TResult> action)
    {
        var scope = Scope.Enter(frame);
        TResult result;
        try
        {
            result = action();
        }
        catch
        {
            scope.Abandon();
            throw;
        }

        scope.Complete();
        return result;
    }

    // The scope is entered inside the async method, never in the public wrapper: the runtime undoes AsyncLocal
    // changes made by an async method when it returns to its caller, which is what keeps the value from leaking
    // into the code that follows an un-awaited call.
    private static async Task RunAsync(
        Frame? frame,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken)
    {
        var scope = Scope.Enter(frame);
        try
        {
            await action(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            scope.Abandon();
            throw;
        }

        scope.Complete();
    }

    private static async Task<TResult> RunAsync<TResult>(
        Frame? frame,
        Func<CancellationToken, Task<TResult>> action,
        CancellationToken cancellationToken)
    {
        var scope = Scope.Enter(frame);
        TResult result;
        try
        {
            result = await action(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            scope.Abandon();
            throw;
        }

        scope.Complete();
        return result;
    }

    private Frame CreateFrame(TValue value)
    {
        if (value is null)
        {
            throw new AmbientContextNullValueException(_contextName, typeof(TValue));
        }

        return new Frame(_contextName, value);
    }

    private void ThrowIfFlowSuppressed()
    {
        // With flow suppressed, an await does not capture the ExecutionContext, so the delegate would lose the
        // value at its first incomplete await and the scope could only report that after the work had run.
        if (ExecutionContext.IsFlowSuppressed())
        {
            throw new AmbientContextFlowSuppressedException(_contextName, typeof(TValue));
        }
    }

    private void ThrowIfTaskResultWithFlowSuppressed<TResult>()
    {
        // An async lambda passed to a synchronous overload binds to Func<Task>. Its body keeps the ambient
        // value across awaits only because each await captures the ExecutionContext, which suppressed flow
        // prevents, so this is the same failure as starting an asynchronous scope under suppressed flow.
        if (ExecutionContext.IsFlowSuppressed() && IsTaskType(typeof(TResult)))
        {
            throw new AmbientContextFlowSuppressedException(_contextName, typeof(TValue));
        }
    }

    private static bool IsTaskType(Type type)
    {
        return typeof(Task).IsAssignableFrom(type) ||
            type == typeof(ValueTask) ||
            (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>));
    }

    private sealed class Frame
    {
        public Frame(string contextName, TValue value)
        {
            ContextName = contextName;
            Value = value;
        }

        public string ContextName { get; }

        public TValue Value { get; }
    }

    private readonly struct Scope
    {
        // Null when the scope clears the value instead of establishing one.
        private readonly Frame? _entered;
        private readonly Frame? _previous;

        private Scope(Frame? entered, Frame? previous)
        {
            _entered = entered;
            _previous = previous;
        }

        public static Scope Enter(Frame? frame)
        {
            var previous = s_current.Value;
            s_current.Value = frame;

            return new Scope(frame, previous);
        }

        /// <summary>
        /// Restores the previous value after the delegate completed, then verifies the scope was not corrupted.
        /// </summary>
        public void Complete()
        {
            var found = s_current.Value;
            s_current.Value = _previous;

            if (!ReferenceEquals(found, _entered))
            {
                // Name the context from whichever frame is available; a clearing scope has none of its own.
                var contextName = (_entered ?? found ?? _previous)?.ContextName ?? typeof(TContext).Name;
                throw new AmbientContextStackCorruptionException(contextName, typeof(TValue));
            }
        }

        /// <summary>
        /// Restores the previous value after the delegate threw, without replacing the delegate's exception.
        /// </summary>
        public void Abandon()
        {
            s_current.Value = _previous;
        }
    }
}
