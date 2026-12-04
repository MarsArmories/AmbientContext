namespace System.Runtime.CompilerServices;

// Records and init-only setters need this marker type, which netstandard2.0 does not define.
internal static class IsExternalInit
{
}
