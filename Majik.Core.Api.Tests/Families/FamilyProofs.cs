namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// The lines of done records that a family proves instead of a test of the
/// card (<see cref="Majik.Core.CardData.CardRecords.FamilyProofPrefix"/>). Each
/// family source gives its claims here: the card, the printed line and the
/// citation, only for cards a real game has shown to be built from the family.
/// </summary>
public static class FamilyProofs
{
    /// <summary>Every family claim.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        KeywordActionLinesInAGameTests.Claims()
            .Concat(ArmyTokenAndExertLinesInAGameTests.Claims())
            .Concat(PredefinedTokenLinesInAGameTests.Claims().Select(l => ((l.Card, l.Line), l.Citation)))
            .Concat(TapForManaLinesInAGameTests.Claims())
            .Concat(EntersTappedLinesInAGameTests.Claims())
            .Concat(ZoneKeywordLinesInAGameTests.Claims())
            .Concat(PrintedZoneAbilityLinesInAGameTests.Claims())
            .Concat(LineFamilies.SelectMany(f => f.Claims()));

    /// <summary>The families of whole printed lines found by a
    /// <see cref="LineFamily"/> reader (majik.project#124). Each is played by
    /// its own test class, card by card.</summary>
    public static IReadOnlyList<LineFamily> LineFamilies { get; } =
    [
        CombatKeywordLinesInAGameTests.Family,
        PaidManaLinesInAGameTests.Family,
        PainManaLinesInAGameTests.Family,
        PayLifeOrEntersTappedLinesInAGameTests.Family,
        EntersTappedUnlessLinesInAGameTests.Family,
        DamageToAnyTargetLinesInAGameTests.Family,
        DestroyTargetLinesInAGameTests.Family,
        CounterTargetSpellLinesInAGameTests.Family,
        DrawCardsLinesInAGameTests.Family, FetchLandLinesInAGameTests.Family,
        // #4999 — the land lines.
        LandEntersGainLifeLinesInAGameTests.Family,
        LandEntersReturnALandLinesInAGameTests.Family,
        FilterManaLinesInAGameTests.Family,
        LandCountEntersTappedLinesInAGameTests.OrMoreOtherLands,
        LandCountEntersTappedLinesInAGameTests.OrFewerOtherLands,
        LandCountEntersTappedLinesInAGameTests.OrMoreBasicLands,
        BasicLandSearchLinesInAGameTests.Family,
        PayAndTapToSurveilLinesInAGameTests.Family,
        // #5000 — the keyword and one-sentence lines.
        .. KeywordLineFamilies.All,
    ];

    /// <summary>Cards all of whose rules text is claimed by families: line 0
    /// is all that is left to prove, and no <c>[Validates]</c> names them.</summary>
    public static IEnumerable<string> CardsMadeOfFamilies()
    {
        var claimed = Claims().Select(c => c.Item1).ToHashSet();
        return claimed.Select(c => c.Card).Distinct().Where(card =>
            DeckValidation.DeckValidation.Lines(card).Where(l => l.Line > 0).All(l => claimed.Contains((card, l.Line))));
    }
}
