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
SECS020 | StarEcs.Schema | Error | Invalid schema declaration
SECS021 | StarEcs.Schema | Error | Member reaches archetype more than once
SECS022 | StarEcs.Schema | Error | Type accessed in the wrong role
SECS023 | StarEcs.Schema | Error | Spawn is not committed
SECS024 | StarEcs.Schema | Error | Query handle is dropped
SECS025 | StarEcs.Schema | Error | Direct structural change in a query callback
SECS026 | StarEcs.Schema | Error | Invalid manager
SECS027 | StarEcs.Schema | Error | Invalid update method
SECS028 | StarEcs.Schema | Error | Undeclared manager dependency
SECS029 | StarEcs.Schema | Error | Entity may not be alive
