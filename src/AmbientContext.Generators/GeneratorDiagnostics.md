# Generator Diagnostics

ID | Severity | Notes
---|----------|------
MAACGEN001 | Error | Invalid ambient context name.
MAACGEN002 | Error | Duplicate ambient context name. Names that differ only by case are duplicates.
MAACGEN003 | Error | Nullable<T> value type is unsupported.
MAACGEN004 | Error | Unsupported value type, such as a pointer, a ref struct, a static class, or a file-local type.
MAACGEN005 | Error | Could not resolve value type.
MAACGEN006 | Error | Invalid generated namespace, including one with a C# keyword as a segment.
MAACGEN007 | Error | Open generic value type is unsupported.
MAACGEN008 | Error | Generated type name collides with a type in the assembly or with a type generated for another context.
MAACGEN009 | Error | Aggregate registration is declared more than once.
MAACGEN010 | Error | Invalid aggregate registration method name.
MAACGEN011 | Error | Aggregate registration method name conflicts with a per-context method.
MAACGEN012 | Error | Context declared with public accessibility has a value type that is not public.
MAACGEN013 | Error | Invalid aggregate registration namespace.
MAACGEN014 | Warning | Context is also declared by a referenced assembly; the two do not share values.
