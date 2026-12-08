namespace Majik.Bot.Decks.Commander;

/// <summary>
/// Aurelia, the Warleader (red-white): cheap creatures and burn, then the
/// commander, whose extra combat phase lets her deal her damage twice a
/// turn. This is the deck that attacks with its commander, so its games
/// exercise commander damage (CR 903.10a) and, when she is removed, the
/// commander tax (CR 903.8).
/// </summary>
internal static class AureliaAggroDeck
{
    public static BotCommanderDeck Deck { get; } = new(
        "AureliaAggro",
        "Bot — Aurelia Aggro",
        "Cheap creatures and burn, then Aurelia attacks twice a turn; wins by combat and commander damage.",
        ["Aurelia, the Warleader"],
        [
            // Creatures (24)
            "Akroma, Angel of Wrath", "Baneslayer Angel", "Devourer of Destiny", "Elite Vanguard",
            "Goblin Guide", "Goblin Sledder", "Gold Myr", "Hill Giant", "Iron Myr",
            "Isamaru, Hound of Konda", "Kor Firewalker", "Matter Reshaper", "Monastery Swiftspear",
            "Novice Inspector", "Reality Smasher", "Reckless Lackey", "Rumbling Sentry", "Savannah Lions",
            "Serra Angel", "Thought-Knot Seer", "Thraben Inspector", "Voldaren Epicure", "Walking Ballista",
            "Wurmcoil Engine",

            // Instants and sorceries (25)
            "All Is Dust", "Boltwave", "Boros Charm", "Brotherhood's End", "Deflecting Palm", "Disenchant",
            "Faithless Looting", "Get Lost", "Lava Spike", "Lightning Bolt", "Lightning Helix",
            "Lightning Strike", "Path to Exile", "Searing Blaze", "Searing Spear", "Seize the Spoils",
            "Shock", "Skewer the Critics", "Skullcrack", "Smash to Smithereens", "Strike It Rich",
            "Swords to Plowshares", "Volcanic Hammer", "Warping Wail", "Wear // Tear",

            // Enchantments (6)
            "All That Glitters", "Ethereal Armor", "Lightning Rift", "Madcap Skills", "Roiling Vortex",
            "Sneak Attack",

            // Artifacts (8)
            "Arcane Signet", "Boros Signet", "Expedition Map", "Pithing Needle", "Ratchet Bomb",
            "Relic of Progenitus", "Sol Ring", "Talisman of Conviction",

            // Lands (36)
            "Arid Mesa", "Barbarian Ring", "Battlefield Forge", "Bloodstained Mire", "Boros Guildgate",
            "Cavern of Souls", "Clifftop Retreat", "Command Tower", "Drifting Meadow", "Eldrazi Temple",
            "Elegant Parlor", "Inspiring Vantage", "Sacred Foundry", "Scalding Tarn", "Smoldering Crater",
            "Sunbaked Canyon", "Temple of Triumph", "Windswept Heath", "Wooded Foothills",
            "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain",
            "Plains", "Plains", "Plains", "Plains", "Plains", "Plains", "Plains",
            "Wastes", "Wastes",
        ]);
}
