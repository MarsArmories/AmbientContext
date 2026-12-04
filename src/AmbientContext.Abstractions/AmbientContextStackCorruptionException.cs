namespace AmbientContext.Abstractions;

/// <summary>
/// Represents an error that occurs when an ambient value is replaced or cleared underneath an active scope.
/// </summary>
/// <remarks>
/// This is thrown when a scope ends, in place of the delegate's result, even though the delegate itself
/// completed. Part of the delegate ran with a different ambient value than the scope established, so its
/// result cannot be trusted to belong to that value. When the delegate throws, its own exception is reported
/// instead.
/// </remarks>
public sealed class AmbientContextStackCorruptionException : AmbientContextException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AmbientContextStackCorruptionException"/> class.
    /// </summary>
    /// <param name="contextName">The ambient context name.</param>
    /// <param name="valueType">The ambient context value type.</param>
    public AmbientContextStackCorruptionException(string contextName, Type valueType)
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
        return $"Ambient context stack corruption was detected for context '{contextName}' " +
            $"with value type '{valueType.FullName}'. " +
            "The ambient value was replaced or cleared before the scope that established it ended, " +
            "for example by ExecutionContext.Restore inside the scope delegate.";
    }
}
