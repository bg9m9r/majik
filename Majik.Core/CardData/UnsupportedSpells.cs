using System.Collections.Immutable;

namespace Majik.Core.CardData;

/// <summary>
/// Instants and sorceries that have a <c>[CardName]</c> factory but that the
/// live cast path cannot resolve: no oracle template binds their text and the
/// cast resolver does not consult the factory's own definition, so a cast of
/// one would do nothing (CR 608.2 — an instant or sorcery resolves by
/// following its instructions; here there are none).
///
/// <para>
/// These cards are reported as not implemented (<see cref="EmbeddedCardRepository"/>
/// derives <c>IsImplemented</c> without them), so deck lists and deck
/// validation show they will not work, and the engine does not offer them as
/// casts. The list is checked against the live resolver by
/// <c>UnsupportedSpellsTests</c>, which fails when a card joins the set
/// and when a listed card starts resolving: the list may only shrink.
/// </para>
/// </summary>
public static class UnsupportedSpells
{
    /// <summary>The checked-in set (ordinal).</summary>
    public static readonly ImmutableHashSet<string> Names = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        new[]
        {
            "Abundant Harvest",
            "Aether Gust",
            "All Is Dust",
            "Apostle's Blessing",
            "Archive Trap",
            "Avacyn's Judgment",
            "Beastie Beatdown",
            "Blasphemous Edict",
            "Bonfire of the Damned",
            "Brave the Elements",
            "Bring to Light",
            "Buried Alive",
            "By Force",
            "Call to the Netherworld",
            "Collected Company",
            "Consign to Memory",
            "Consult the Star Charts",
            "Dead of Winter",
            "Desperate Ritual",
            "Doppelgang",
            "Echoing Truth",
            "Eerie Interlude",
            "Engulf the Shore",
            "Extirpate",
            "Fact or Fiction",
            "Faith's Reward",
            "Farseek",
            "Finale of Devastation",
            "Flashback",
            "Galvanic Discharge",
            "Galvanic Relay",
            "Ghostly Flicker",
            "Gifts Ungiven",
            "Glimpse of Tomorrow",
            "Glittering Wish",
            "Goryo's Vengeance",
            "Harnessed Lightning",
            "Hidetsugu's Second Rite",
            "Hurkyl's Recall",
            "Indomitable Creativity",
            "Irencrag Feat",
            "Lead the Stampede",
            "Light Up the Stage",
            "Living End",
            "March of Reckless Joy",
            "Meltdown",
            "Memory Deluge",
            "Nahiri's Wrath",
            "Nameless Inversion",
            "Nourishing Shoal",
            "Noxious Revival",
            "Orim's Chant",
            "Painful Truths",
            "Past in Flames",
            "Persist",
            "Pieces of the Puzzle",
            "Reckless Impulse",
            "Reforge the Soul",
            "Reshape",
            "Scapeshift",
            "Semester's End",
            "Settle the Wreckage",
            "Skred",
            "Sleep",
            "Smallpox",
            "Strix Serenade",
            "Surgical Extraction",
            "Swan Song",
            "Tale's End",
            "Terminus",
            "Terror Tide",
            "This Town Ain't Big Enough",
            "Through the Breach",
            "Torch the Witness",
            "Toxic Deluge",
            "Vines of Vastwood",
            "Whir of Invention",
            "Wish",
            "Wit's End",
            "Wrath of the Skies",
            "Wrenn's Resolve",
            "Zealous Persecution"
        });

    /// <summary>True when <paramref name="name"/> is a listed unsupported spell.</summary>
    public static bool Contains(string name) => !string.IsNullOrEmpty(name) && Names.Contains(name);
}