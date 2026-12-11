; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category  | Severity | Notes
--------|-----------|----------|---------------------------------------
MJKB01 | ApiDesign | Warning  | Card type read from the C# class
MJKB02 | ApiDesign | Warning  | Raw write of a life total, poison count or card zone
MJKB03 | ApiDesign | Warning  | Side table keyed by a card
MJKB04 | ApiDesign | Warning  | Construction of a subclass of a game service
MJKB05 | ApiDesign | Warning  | Use of a member banned with a counted baseline
MJKB06 | ApiDesign | Warning  | Blocking on a task, or async void
MJKB07 | ApiDesign | Warning  | Move event's Card read where the destination zone is asked about
MJKB08 | ApiDesign | Warning  | One player picked from several
MJKB09 | ApiDesign | Warning  | Card behaviour captured in a non-static lambda
MJKB10 | ApiDesign | Warning  | Engine code names a card factory
MJKB11 | ApiDesign | Warning  | Switch over a definition kind
MJKB12 | ApiDesign | Warning  | Game-path code refers to the card text reader
MJKB13 | ApiDesign | Warning  | Synchronous battlefield entry
MJKB14 | ApiDesign | Warning  | Synchronous departure from the battlefield
