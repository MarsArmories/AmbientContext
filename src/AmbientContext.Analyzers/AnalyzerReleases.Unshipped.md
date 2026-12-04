; Unshipped analyzer release
; https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
MAAC0005 | AmbientContext | Warning | Deferred query or sequence returned from an ambient context scope.
MAAC0006 | AmbientContext | Warning | Optional ambient read inside an Entity Framework Core query filter.
MAAC0007 | AmbientContext | Warning | Ambient value captured when a DbContext is created or its model is built.
MAAC0008 | AmbientContext | Warning | Thread started inside an ambient context scope without cutting off the ambient value.
MAAC0009 | AmbientContext | Warning | Method called inside an ambient context scope starts detached work.
MAAC0010 | AmbientContext | Warning | Timer created inside an ambient context scope.

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
