using Majik.Core.CardData;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// What the three-seat table (<see cref="ThreeSeatTable"/>) has not proved yet.
/// <para><see cref="EachOpponent"/>: every "each opponent" line without a
/// proof, each naming the OPEN issue that says why not. One entry per line
/// (<c>Card|Line</c>), sorted ordinally, so parallel edits merge. The guard
/// fails on an unproved line that is not listed and on a listed line that is
/// now proved: the list only shrinks.</para>
/// <para><see cref="TargetOpponent"/> and <see cref="EachPlayer"/>: the same
/// for "target opponent" (#4813) and "each player" (#4814).</para>
/// <para>For the wordings whose proofs are still to be written (#4815,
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

    public static readonly IReadOnlyDictionary<string, int> TargetOpponent = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Alms of the Vein|1"] = 4237,
        ["Archive Trap|2"] = 4877,
        ["Collective Brutality|3"] = 4043,
        ["Collective Brutality|5"] = 4043,
        ["Collective Defiance|5"] = 4233,
        ["Dai Li Indoctrination|2"] = 4043,
        ["Emrakul, the Promised End|2"] = 4569,
        ["Harsh Scrutiny|1"] = 4043,
        ["Hired Claw|1"] = 3953,
        ["Jeskai Charm|3"] = 4233,
        ["Lonis, Cryptozoologist|2"] = 4958,
        ["Pelakka Predation // Pelakka Caverns|1"] = 3641,
        ["Risk Factor|1"] = 4859,
    };

    public static readonly IReadOnlyDictionary<string, int> EachPlayer = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Archon of Emeria|2"] = 4786,
        ["Blasphemous Edict|2"] = 4877,
        ["Burning Inquiry|1"] = 4931,
        ["Exhume|1"] = 4795,
        ["Reforge the Soul|1"] = 4405,
        ["Show and Tell|1"] = 4795,
        ["Spirit of the Labyrinth|1"] = 4790,
        ["Wheel of Fortune|1"] = 4795,
    };

    /// <summary>The wordings that keep a list, with the list.</summary>
    public static readonly IReadOnlyDictionary<OpponentWordings, IReadOnlyDictionary<string, int>> Listed =
        new Dictionary<OpponentWordings, IReadOnlyDictionary<string, int>>
        {
            [OpponentWordings.EachOpponent] = EachOpponent,
            [OpponentWordings.TargetOpponent] = TargetOpponent,
            [OpponentWordings.EachPlayer] = EachPlayer,
        };
}
