; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|--------------------
SECS001 | StarEcs.Schema | Error | Invalid archetype declaration
SECS002 | StarEcs.Schema | Error | Invalid component declaration
SECS003 | StarEcs.Schema | Error | Component target is not an archetype
SECS004 | StarEcs.Schema | Error | Duplicate component membership
SECS005 | StarEcs.Schema | Error | Component access membership cannot be proven
SECS006 | StarEcs.Schema | Error | Invalid query callback
SECS007 | StarEcs.Schema | Error | Query target is not an archetype
SECS008 | StarEcs.Schema | Error | Invalid query parameter
SECS009 | StarEcs.Schema | Error | Duplicate query component binding
