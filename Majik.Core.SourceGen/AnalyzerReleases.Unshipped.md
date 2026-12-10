; Format described at https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category         | Severity | Notes
--------|------------------|----------|------
MJK001  | Majik.CardData   | Error    | Duplicate [CardName] across factories.
MJK002  | Majik.CardData   | Error    | Factory missing Create(Player) overload.
MJK003  | Majik.CardData   | Error    | Duplicate card name across JSON definitions.
MJK004  | Majik.CardData   | Error    | Duplicate Definition(SpellBindContext) for a card name.
MJK005  | Majik.CardData   | Warning  | Factory with Create(CardBuildContext) keeps a public Create the dispatcher cannot call.
MJK006  | Majik.CardData   | Error    | A card with a CardDefinition also declares Create or Define().
MJK007  | Majik.CardData   | Error    | A definition card class is not partial.
