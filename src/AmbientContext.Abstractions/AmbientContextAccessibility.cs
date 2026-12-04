namespace AmbientContext.Abstractions;

/// <summary>
/// Specifies the accessibility of the types generated for an ambient context.
/// </summary>
public enum AmbientContextAccessibility
{
    /// <summary>
    /// The generated interfaces are public when the value type is public, and internal otherwise.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// The generated interfaces are public. Declaring this for a value type that is not public is a build error,
    /// which keeps a published API from silently becoming internal when the value type changes.
    /// </summary>
    Public = 1,

    /// <summary>
    /// The generated interfaces and the per-context registration method are internal.
    /// </summary>
    Internal = 2
}
