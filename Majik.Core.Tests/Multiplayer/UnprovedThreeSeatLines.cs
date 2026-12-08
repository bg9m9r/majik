using Majik.Core.CardData;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// What the three-seat table (<see cref="ThreeSeatTable"/>) has not proved yet.
/// <para><see cref="EachOpponent"/>: every "each opponent" line without a
/// proof, each naming the OPEN issue that says why not. One entry per line
/// (<c>Card|Line</c>), sorted ordinally, so parallel edits merge. The guard
/// fails on an unproved line that is not listed and on a listed line that is
/// now proved: the list only shrinks.</para>
/// <para>For the wordings whose proofs are still to be written (#4813 to
/// #4816) no list is kept: the number of unproved rows of the table only falls
/// against main's (<c>ThreeSeatTableTests.TheUnprovedCount_OnlyFalls</c>,
/// #4869), so a new card that names opponents arrives with its proof. #4700
/// added, once, the lines of cards that arrived with the Legacy and Vintage
/// pool and are refused.</para>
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
}
