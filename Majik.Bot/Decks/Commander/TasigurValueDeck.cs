namespace Majik.Bot.Decks.Commander;

/// <summary>
/// Tasigur, the Golden Fang (black-green-blue): ramp and card selection fill
/// the graveyard, removal and counterspells hold the table, and the deck wins
/// with its large creatures (Wurmcoil Engine, Generous Ent, Field of the Dead
/// Zombies) while Tasigur's ability buys cards back. The commander is cast
/// for little with delve and does not have to attack: this is the deck that
/// does not win by commander damage.
/// </summary>
internal static class TasigurValueDeck
{
    public static BotCommanderDeck Deck { get; } = new(
        "TasigurValue",
        "Bot — Tasigur Value",
        "Ramp, removal and card selection; wins with large creatures and Field of the Dead, not with its commander.",
        ["Tasigur, the Golden Fang"],
        [
            // Creatures (23)
            "Badgermole Cub", "Cenote Scout", "Delighted Halfling", "Elvish Mystic", "Endurance",
            "Eternal Witness", "Generous Ent", "Gilded Goose", "Llanowar Elves", "Merfolk Branchwalker",
            "Orcish Bowmasters", "Plague Engineer", "Satyr Wayfinder", "Seekers' Squire",
            "Sentinel of the Nameless City", "Spellseeker", "Stitcher's Supplier", "Thought-Knot Seer",
            "Walking Ballista", "Wary Watchdog", "Wurmcoil Engine", "Yawgmoth, Thran Physician",
            "Young Wolf",

            // Planeswalkers (1)
            "Grist, the Hunger Tide",

            // Instants and sorceries (26)
            "Bake into a Pie", "Beast Within", "Brainstorm", "Consider", "Counterspell", "Cultivate",
            "Deadly Dispute", "Deduce", "Dismember", "Fatal Push", "Green Sun's Zenith", "Harmonize",
            "Kodama's Reach", "Mystical Tutor", "Nature's Claim", "Negate", "Opt",
            "Putrefy", "Rampant Growth", "Sheoldred's Edict", "Sign in Blood", "Thought Scour", "Toxic Deluge",
            "Treasure Cruise", "Vampiric Tutor", "Worldly Tutor",

            // Enchantments (2)
            "Dredger's Insight", "Up the Beanstalk",

            // Artifacts (10)
            "Arcane Signet", "Dimir Signet", "Expedition Map", "Golgari Signet", "Relic of Progenitus",
            "Simic Signet", "Sol Ring", "Talisman of Curiosity", "Talisman of Dominance",
            "Talisman of Resilience",

            // Lands (37)
            "Bloodstained Mire", "Boseiju, Who Endures", "Breeding Pool", "Cavern of Souls", "Command Tower",
            "Dryad Arbor", "Eldrazi Temple", "Field of the Dead", "Gingerbread Cabin", "Hedge Maze",
            "Misty Rainforest", "Opulent Palace", "Overgrown Tomb", "Polluted Delta", "Remote Isle",
            "Scalding Tarn", "Slippery Karst", "Spymaster's Vault", "Temple of Deceit", "Temple of Malady",
            "Temple of Mystery", "Undercity Sewers", "Underground Mortuary", "Verdant Catacombs",
            "Wastewood Verge", "Watery Grave", "Windswept Heath", "Wooded Foothills",
            "Forest", "Forest", "Forest",
            "Island", "Island", "Island",
            "Swamp", "Swamp",
            "Wastes",
        ]);
}
