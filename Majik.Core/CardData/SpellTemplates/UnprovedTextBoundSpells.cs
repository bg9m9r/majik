namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #3936 — the spells with no card definition that a template came to bind
/// whole when a sentence of instructions was first followed in order (CR
/// 608.2c), and the convoke spells that came off the not-castable list with
/// them. A spell with no definition has no done record (#4884 judges cards
/// with a definition), so nothing would have refused them, and no printed
/// line of theirs is proved in a real game. They are refused as not proved,
/// like a card whose record leaves a line open: in a player's game, and not
/// in a game built to prove cards.
/// <para>Only shrinks. #4937 is the rule for the class (every spell bound
/// from its text with no definition); this list goes when it is built.</para>
/// </summary>
public static class UnprovedTextBoundSpells
{
    /// <summary>The item for the class: a text-bound spell has no done record.</summary>
    public const int Issue = 4937;

    /// <summary>The listed spells, by the name in the card data.</summary>
    public static IReadOnlySet<string> Names { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Ancestral Reminiscence",
        "Artistic Refusal",
        "Calamitous Tide",
        "Catalog",
        "Cruel Truths",
        "Dead Revels",
        "Demon's Due",
        "Diresight",
        "Dreams of Laguna",
        "Dutiful Return",
        "Enhanced Awareness",
        "Failed Inspection",
        "Fight On!",
        "Foresee",
        "Ghoulcaller's Chant",
        "Macabre Waltz",
        "March of the Drowned",
        "March of the Returned",
        "Morbid Plunder",
        "Prying Eyes",
        "Pull from the Grave",
        "Rain of Revelation",
        "Rapturous Moment",
        "Regenesis",
        "Risky Research",
        "Romantic Rendezvous",
        "Rydia's Return",
        "Scour All Possibilities",
        "Sift",
        "Soul Salvage",
        "Spellgyre",
        "Sultai Charm",
        "Tamiyo's Epiphany",
        "Thoughtflare",
        "Traumatic Critique",
        "True Ancestry",
        "Unexpected Assistance",
        "Unmake the Graves",
    };

    /// <summary>Why the spell of this name is refused as not proved; null when it is not listed.</summary>
    public static UnprovedCard? Of(string? name) =>
        name is not null && Names.Contains(name)
            ? new(name, [], $"it is bound from its text, with no definition and no record of proofs (#{Issue})")
            : null;
}
