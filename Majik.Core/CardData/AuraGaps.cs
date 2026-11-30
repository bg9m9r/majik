namespace Majik.Core.CardData;

/// <summary>
/// Auras that attach in a real game (#4191) but have a printed line the
/// engine does not run there, with the item that fixes it. The playability
/// predicate (#4202, <c>CardImplementation.IsPlayable</c>) refuses these by
/// name; every other implemented Aura is playable, and each of those has a
/// real-game test of every printed line (LiveAuraDefinitionsGuardTests). Shrink-only: an entry
/// leaves when its item is fixed and proved in a real game.
/// </summary>
public static class AuraGaps
{
    /// <summary>A printed line not run in a real game, and the item that fixes it.</summary>
    public sealed record Gap(int Issue, string Text);

    /// <summary>
    /// #4206: the live build creates these factories with <c>Create(owner)</c>,
    /// so the lifecycle that applies the Aura's effect once attached never
    /// subscribes. #4207: an Aura that enchants a player has no live cast.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Gap> Lines = new Dictionary<string, Gap>(StringComparer.Ordinal)
    {
        ["Bound in Gold"] = new(4206, "Enchanted permanent can't attack, block, or crew Vehicles, and its activated abilities can't be activated unless they're mana abilities."),
        ["Cartouche of Solidarity"] = new(4206, "Enchanted creature gets +1/+1 and has first strike."),
        ["Crippling Blight"] = new(4206, "Enchanted creature gets -1/-1 and can't block."),
        ["Fertile Ground"] = new(4206, "Whenever enchanted land is tapped for mana, its controller adds an additional one mana of any color."),
        ["Overgrowth"] = new(4206, "Whenever enchanted land is tapped for mana, its controller adds an additional {G}{G}."),
        ["Pacifism"] = new(4206, "Enchanted creature can't attack or block."),
        ["Rancor"] = new(4206, "Enchanted creature gets +2/+0 and has trample."),
        ["Sea's Claim"] = new(4206, "Enchanted land is an Island."),
        ["Sheltered by Ghosts"] = new(4206, "Enchanted creature gets +1/+0 and has lifelink and ward {2}."),
        ["Splinter Twin"] = new(4206, "Enchanted creature has \"{T}: Create a token that's a copy of this creature, except it has haste. Exile that token at the beginning of the next end step.\""),
        ["Spreading Seas"] = new(4206, "Enchanted land is an Island."),
        ["Sticky Fingers"] = new(4206, "Enchanted creature has menace and \"Whenever this creature deals combat damage to a player, create a Treasure token.\""),
        ["Sunbond"] = new(4206, "Enchanted creature has \"Whenever you gain life, put that many +1/+1 counters on this creature.\""),
        ["Tezzeret's Touch"] = new(4206, "Enchanted artifact is a creature with base power and toughness 5/5 in addition to its other types."),
        ["Utopia Sprawl"] = new(4206, "Whenever enchanted Forest is tapped for mana, its controller adds an additional one mana of the chosen color."),
        // #4206 — not yet proved in a real game (each printed line).
        ["Combat Research"] = new(4206, "As long as enchanted creature is legendary, it gets +1/+1 and has ward {1}."),
        ["Daybreak Coronet"] = new(4206, "Enchanted creature gets +3/+3 and has first strike, vigilance, and lifelink."),
        ["Ensoul Artifact"] = new(4206, "Enchanted artifact is a creature with base power and toughness 5/5 in addition to its other types."),
        ["Frantic Strength"] = new(4206, "Enchanted creature gets +2/+2 and has trample."),
        ["Lure"] = new(4206, "All creatures able to block enchanted creature do so."),
        ["Senseless Rage"] = new(4206, "Madness {1}{R}"),
        ["Sentinel's Eyes"] = new(4206, "Escape"),
        ["Spirit Mantle"] = new(4206, "Enchanted creature gets +1/+1 and has protection from creatures."),
        ["Steel of the Godhead"] = new(4206, "As long as enchanted creature is white, it gets +1/+1 and has lifelink."),
        ["Trespasser's Curse"] = new(4207, "Enchant player"),
    };
}
