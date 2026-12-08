using Majik.Core.CardData;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// What the three-seat table (<see cref="ThreeSeatTable"/>) has not proved yet.
/// <para><see cref="EachOpponent"/>: every "each opponent" line without a
/// proof, each naming the OPEN issue that says why not. One entry per line
/// (<c>Card|Line</c>), sorted ordinally, so parallel edits merge. The guard
/// fails on an unproved line that is not listed and on a listed line that is
/// now proved: the list only shrinks.</para>
/// <para><see cref="TargetOpponent"/>, <see cref="EachPlayer"/> and
/// <see cref="AnOpponent"/>: the same for "target opponent" (#4813), "each
/// player" (#4814) and "an opponent" (#4815).</para>
/// <para>For "defending player", whose proofs wait for multi-defender combat
/// (#4816, #4781), no list is kept: the number of unproved rows of the table only falls
/// against main's (<c>ThreeSeatTableTests.TheUnprovedCount_OnlyFalls</c>,
/// #4869), so a new card that names opponents arrives with its proof. #4700
/// added, once, the lines of cards that arrived with the Legacy and Vintage
/// pool and are refused.</para>
/// </summary>
public static class UnprovedThreeSeatLines
{
    public static readonly IReadOnlyDictionary<string, int> EachOpponent = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Ashiok, Dream Render|2"] = 4832,
        ["Atarka's Command|3"] = 4233,
        ["Creeping Chill|1"] = 4237,
        ["Drannith Stinger|1"] = 5069,
        ["Kaya's Guile|2"] = 4043,
        ["Liliana's Triumph|1"] = 4043,
        ["Lunar Convocation|1"] = 4788,
        ["Magmakin Artillerist|1"] = 5069,
        ["Magmakin Artillerist|3"] = 5069,
        ["Malboro|1"] = 5069,
        ["Molten Gatekeeper|1"] = 5069,
        ["Narset, Parter of Veils|1"] = 4789,
        ["Netherborn Phalanx|1"] = 5069,
        ["Resolute Survivors|2"] = 5066,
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
        ["Imaginary Threats|1"] = 5069,
        ["Inferno Jet|1"] = 5069,
        ["Intimidation Tactics|1"] = 5069,
        ["Jeskai Charm|3"] = 4233,
        ["Lonis, Cryptozoologist|2"] = 4958,
        ["Memory Leak|1"] = 5069,
        ["Pelakka Predation // Pelakka Caverns|1"] = 3641,
        ["Risk Factor|1"] = 4859,
    };

    public static readonly IReadOnlyDictionary<string, int> EachPlayer = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Archon of Emeria|2"] = 4786,
        ["Blasphemous Edict|2"] = 4877,
        ["Burning Inquiry|1"] = 4931,
        ["Exhume|1"] = 4795,
        ["Homing Sliver|1"] = 5069,
        ["Reforge the Soul|1"] = 4405,
        ["Rotting Rats|1"] = 5069,
        ["Show and Tell|1"] = 4795,
        ["Spirit of the Labyrinth|1"] = 4790,
        ["Wheel of Fortune|1"] = 4795,
    };

    public static readonly IReadOnlyDictionary<string, int> AnOpponent = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Aboleth Spawn|3"] = 4798,
        ["Alabaster Host Intercessor|1"] = 5069,
        ["Angel of Sanctions|2"] = 5069,
        ["Archfiend of Ifnir|2"] = 5069,
        ["Archfiend of Sorrows|2"] = 5069,
        ["Archive Trap|1"] = 4877,
        ["Artist's Talent|5"] = 4989,
        ["Ashiok, Dream Render|1"] = 4832,
        ["Atarka's Command|2"] = 4233,
        ["Aven Mindcensor|3"] = 4989,
        ["Baleful Mastery|2"] = 4236,
        ["Crime // Punishment|1"] = 3730,
        ["Deceiver Exarch|4"] = 4912,
        ["Detention Chariot|1"] = 5069,
        ["Fact or Fiction|1"] = 4912,
        ["Falkenrath Pit Fighter|1"] = 4989,
        ["Fellwar Stone|1"] = 4989,
        ["Grand Abolisher|1"] = 3828,
        ["Hampering Snare|1"] = 5069,
        ["Howler's Heavy|2"] = 5069,
        ["Ice Flan|1"] = 5069,
        ["Kalitas, Traitor of Ghet|2"] = 3930,
        ["Karn, Scion of Urza|1"] = 4687,
        ["Kaya's Guile|3"] = 4043,
        ["Landscaper Colos|1"] = 5069,
        ["Maha, Its Feathers Night|3"] = 4789,
        ["Obstinate Baloth|2"] = 4989,
        ["Oko, Thief of Crowns|3"] = 4818,
        ["Pawpatch Recruit|3"] = 4989,
        ["Runaway Boulder|2"] = 5069,
        ["Shadowspear|2"] = 4913,
        ["Sheltered by Ghosts|2"] = 4790,
        ["Sheoldred, the Apocalypse|3"] = 3735,
        ["Sigarda, Host of Herons|2"] = 4983,
        ["Soaring Thought-Thief|3"] = 4790,
        ["Suffocating Fumes|1"] = 5069,
        ["Teferi, Hero of Dominaria|3"] = 4818,
        ["Terror Ballista|2"] = 5069,
        ["Thundering Broodwagon|2"] = 5069,
        ["Trade the Helm|1"] = 5069,
        ["Unsettled Mariner|2"] = 5051,
        ["Veil of Summer|1"] = 3947,
        ["Vizier of the True|2"] = 5066,
        ["Wishclaw Talisman|2"] = 4412,
        ["Zealous Persecution|1"] = 4405,
    };

    /// <summary>The wordings that keep a list, with the list.</summary>
    public static readonly IReadOnlyDictionary<OpponentWordings, IReadOnlyDictionary<string, int>> Listed =
        new Dictionary<OpponentWordings, IReadOnlyDictionary<string, int>>
        {
            [OpponentWordings.EachOpponent] = EachOpponent,
            [OpponentWordings.TargetOpponent] = TargetOpponent,
            [OpponentWordings.EachPlayer] = EachPlayer,
            [OpponentWordings.AnOpponent] = AnOpponent,
        };
}
