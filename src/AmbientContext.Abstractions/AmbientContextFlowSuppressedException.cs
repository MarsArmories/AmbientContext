namespace AmbientContext.Abstractions;

/// <summary>
/// Represents an error that occurs when an asynchronous ambient context scope is started while
/// <see cref="ExecutionContext"/> flow is suppressed.
/// </summary>
public sealed class AmbientContextFlowSuppressedException : AmbientContextException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AmbientContextFlowSuppressedException"/> class.
    /// </summary>
    /// <param name="contextName">The ambient context name.</param>
    /// <param name="valueType">The ambient context value type.</param>
    public AmbientContextFlowSuppressedException(string contextName, Type valueType)
        : base(CreateMessage(contextName, valueType))
    {
        ContextName = contextName;
        ValueType = valueType;
    }

    /// <summary>
    /// Gets the ambient context name.
    /// </summary>
    public string ContextName { get; }

    /// <summary>
    /// Gets the ambient context value type.
    /// </summary>
    public Type ValueType { get; }

    private static string CreateMessage(string contextName, Type valueType)
    {
        return $"An asynchronous scope for ambient context '{contextName}' with value type '{valueType.FullName}' " +
            "cannot start while ExecutionContext flow is suppressed, because the value would be lost at the first " +
            "await. Start the scope outside ExecutionContext.SuppressFlow and AmbientContextFlow.SuppressFor, or " +
            "inside the work that is scheduled from them.";
    }
}
