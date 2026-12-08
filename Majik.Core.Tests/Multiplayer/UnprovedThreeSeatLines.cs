using Majik.Core.CardData;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// What the three-seat table (<see cref="ThreeSeatTable"/>) has not proved yet.
/// <para><see cref="EachOpponent"/>: every "each opponent" line without a
/// proof, each naming the OPEN issue that says why not. One entry per line
/// (<c>Card|Line</c>), sorted ordinally, so parallel edits merge. The guard
/// fails on an unproved line that is not listed and on a listed line that is
/// now proved: the list only shrinks.</para>
/// <para><see cref="Ceilings"/>: for the wordings whose proofs are still to be
/// written (#4813 to #4816), the number of unproved rows. The guard fails when
/// the count differs: a new card that names opponents arrives with its proof,
/// and a proof lowers the number in the same change.</para>
/// </summary>
public static class UnprovedThreeSeatLines
{
    public static readonly IReadOnlyDictionary<string, int> EachOpponent = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Adeline, Resplendent Cathar|3"] = 3953,
        ["Ashiok, Dream Render|2"] = 4832,
        ["Atarka's Command|3"] = 4233,
        ["Creeping Chill|1"] = 4237,
        ["Kaya's Guile|2"] = 4043,
        ["Liliana's Triumph|1"] = 4043,
        ["Lunar Convocation|1"] = 4788,
        ["Narset, Parter of Veils|1"] = 4789,
        ["Soaring Thought-Thief|4"] = 3953,
        ["Teferi, Time Raveler|1"] = 4422,
    };

    public static readonly IReadOnlyDictionary<OpponentWordings, int> Ceilings = new Dictionary<OpponentWordings, int>
    {
        // #4700 added, once, the lines of cards that arrived with the Legacy and
        // Vintage pool and are refused: Grief; Exhume, Show and Tell, Sulfuric
        // Vortex, Wheel of Fortune; Aboleth Spawn, Oko (+1, +4, +2).
        [OpponentWordings.TargetOpponent] = 48, // #4813
        [OpponentWordings.EachPlayer] = 33, // #4814
        [OpponentWordings.AnOpponent] = 135, // #4815
        [OpponentWordings.DefendingPlayer] = 9, // #4816
    };
}
