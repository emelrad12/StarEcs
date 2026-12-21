; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|--------------------
SECS005 | StarEcs.Schema | Error | Component access membership cannot be proven
SECS006 | StarEcs.Schema | Error | Invalid query callback
SECS007 | StarEcs.Schema | Error | Query target is not an archetype
SECS008 | StarEcs.Schema | Error | Invalid query parameter
SECS009 | StarEcs.Schema | Error | Duplicate query component binding
SECS011 | StarEcs.Schema | Error | Repeated attribute type
SECS013 | StarEcs.Schema | Error | Component group cycle
SECS014 | StarEcs.Schema | Error | Invalid [Without]
SECS015 | StarEcs.Schema | Error | Tag access membership cannot be proven
SECS016 | StarEcs.Schema | Error | Invalid tag filter
SECS017 | StarEcs.Schema | Error | Columnar component is not partial
SECS018 | StarEcs.Schema | Error | Columnar component used as a struct
SECS019 | StarEcs.Schema | Error | Columnar view in the wrong query form
