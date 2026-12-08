namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the families of a keyword's line and of a one-sentence line that
/// many cards print. Each is a <see cref="LineFamily"/> played card by card
/// by its own test class; <see cref="FamilyProofs.LineFamilies"/> lists them
/// with the others.
/// </summary>
public static class KeywordLineFamilies
{
    public static IReadOnlyList<LineFamily> All { get; } =
    [
        CyclingLinesInAGameTests.Family,
        IndestructibleLinesInAGameTests.Family,
        InfectLinesInAGameTests.Family,
        FlashLinesInAGameTests.Family,
        EquipLinesInAGameTests.Family,
        EntersDrawLinesInAGameTests.Family,
        TargetCreatureGetsLinesInAGameTests.Family,
    ];
}
