using Majik.Core.Layers;

namespace Majik.Core.Abilities;

/// <summary>
/// The keyword abilities of CR 702, by their printed names. The engine also
/// keeps internal marker keywords on permanents ("CantBlock", "Unblockable",
/// "AttacksEachCombat", …) that are not keywords a player sees on a card;
/// <see cref="TryCanonical"/> tells them apart and gives the printed casing
/// (#3729).
/// </summary>
public static class KeywordNames
{
    private static readonly string[] Printed =
    {
        // CR 702.2 - 702.21: the evergreen and long-standing keywords.
        "Deathtouch", "Defender", "Double strike", "Enchant", "Equip", "First strike",
        "Flash", "Flying", "Haste", "Hexproof", "Indestructible", "Intimidate",
        "Landwalk", "Plainswalk", "Islandwalk", "Swampwalk", "Mountainwalk", "Forestwalk",
        "Desertwalk", "Lifelink", "Protection", "Reach", "Shroud", "Trample", "Trample over planeswalkers", "Vigilance", "Ward",
        // CR 702.22 onward.
        BandingKeywords.Ordinary, "Rampage", "Cumulative upkeep", "Flanking", "Phasing", "Buyback",
        "Shadow", "Cycling", "Echo", "Horsemanship", "Fading", "Kicker", "Multikicker",
        "Flashback", "Madness", "Fear", "Morph", "Megamorph", "Amplify", "Provoke", "Storm",
        "Affinity", "Entwine", "Modular", "Sunburst", "Bushido", "Soulshift", "Splice",
        "Offering", "Ninjutsu", "Commander ninjutsu", "Epic", "Convoke", "Dredge", "Transmute", "Bloodthirst",
        "Haunt", "Replicate", "Forecast", "Graft", "Recover", "Ripple", "Split second",
        "Suspend", "Vanishing", "Absorb", "Aura swap", "Delve", "Fortify", "Frenzy",
        "Gravestorm", "Poisonous", "Transfigure", "Champion", "Changeling", "Evoke",
        "Hideaway", "Prowl", "Reinforce", "Conspire", "Persist", "Wither", "Retrace",
        "Devour", "Exalted", "Unearth", "Cascade", "Annihilator", "Level up", "Rebound",
        "Umbra armor", "Totem armor", "Infect", "Battle cry", "Living weapon", "Undying",
        "Miracle", "Soulbond", "Overload", "Scavenge", "Unleash", "Cipher", "Evolve",
        "Extort", "Fuse", "Bestow", "Tribute", "Dethrone", "Hidden agenda", "Outlast",
        "Prowess", "Dash", "Exploit", "Menace", "Renown", "Awaken", "Devoid", "Ingest",
        "Myriad", "Surge", "Skulk", "Emerge", "Escalate", "Melee", "Crew", "Fabricate",
        "Partner", "Undaunted", "Improvise", "Aftermath", "Embalm", "Eternalize", "Afflict",
        "Ascend", "Assist", "Jump-start", "Mentor", "Afterlife", "Riot", "Spectacle",
        "Escape", "Companion", "Mutate", "Encore", "Boast", "Foretell", "Demonstrate",
        "Daybound", "Nightbound", "Disturb", "Decayed", "Cleave", "Training", "Compleated",
        "Reconfigure", "Blitz", "Casualty", "Enlist", "Read ahead", "Ravenous", "Squad",
        "Space sculptor", "Visit", "Prototype", "Living metal", "More Than Meets the Eye",
        "For Mirrodin!", "Toxic", "Backup", "Bargain", "Craft", "Disguise", "Solved",
        "Plot", "Saddle", "Spree", "Freerunning", "Gift", "Offspring", "Impending",
        "Exhaust", "Max speed", "Start your engines!", "Harmonize", "Mobilize",
        "Job select", "Tiered", "Station", "Warp", "Web-slinging", "Mayhem", "Firebending", "Sneak",
    };

    /// <summary>Every CR 702 keyword ability name, in its printed casing.</summary>
    public static IReadOnlyList<string> All => Printed;

    private static readonly Dictionary<string, string> ByName =
        Printed.ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The printed name of <paramref name="keyword"/> when it is a CR 702
    /// keyword: an exact name ("first strike" gives "First strike"), a
    /// cycling variant ("Plainscycling", "Basic landcycling", CR 702.29e), or
    /// a keyword with a quality ("Protection from red", "Hexproof from
    /// black"). False for an engine marker.
    /// </summary>
    public static bool TryCanonical(string? keyword, out string printed)
    {
        printed = "";
        var k = keyword?.Trim();
        if (string.IsNullOrEmpty(k)) return false;
        if (ByName.TryGetValue(k, out var exact))
        {
            printed = exact;
            return true;
        }
        // "Swampcycling", and with one more word of the quality: "Basic
        // landcycling", "Artifact landcycling".
        if (k.EndsWith("cycling", StringComparison.OrdinalIgnoreCase)
            && k.Count(c => c == ' ') <= 1 && !k.EndsWith(" cycling", StringComparison.OrdinalIgnoreCase)
            && k.All(c => char.IsLetter(c) || c == ' '))
        {
            printed = char.ToUpperInvariant(k[0]) + k[1..].ToLowerInvariant();
            return true;
        }
        foreach (var withQuality in new[] { "Protection from ", "Hexproof from " })
        {
            if (k.StartsWith(withQuality, StringComparison.OrdinalIgnoreCase) && k.Length > withQuality.Length)
            {
                printed = withQuality + k[withQuality.Length..];
                return true;
            }
        }
        return false;
    }
}
