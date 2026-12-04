; Unshipped generator diagnostic release
; https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
MAACGEN012 | AmbientContext | Error | Public ambient context exposes a value type that is not public.
MAACGEN013 | AmbientContext | Error | Invalid aggregate registration namespace.
MAACGEN014 | AmbientContext | Warning | Ambient context is also declared by a referenced assembly.
