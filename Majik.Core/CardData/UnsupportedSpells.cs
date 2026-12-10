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
    /// <summary>
    /// Modal double-faced cards whose front face (an instant or sorcery) has
    /// no live definition yet. The front face is not offered as a cast; the
    /// back face can still be played. Checked by <c>UnsupportedSpellsTests</c>
    /// the same way as <see cref="Names"/>: the list may only shrink.
    /// </summary>
    public static readonly ImmutableHashSet<string> ModalDoubleFacedFrontFaces = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        new[]
        {
            "Kazuul's Fury",
            "Pelakka Predation",
            "Sejiri Shelter",
            "Silundi Vision",
        });

    /// <summary>
    /// Issue 3640 — split-card halves (CR 709) with no live definition yet:
    /// the half is not offered as a cast option and a remote cast of it is
    /// refused. A test checks this list both ways against the cast path.
    /// </summary>
    public static readonly ImmutableHashSet<string> SplitHalves = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        new[]
        {
            "Boom",
            "Bust",
            "Crime",
            "Dead",
            "Gone",
            "Punishment",
        });

    /// <summary>The checked-in set (ordinal).</summary>
    public static readonly ImmutableHashSet<string> Names = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        new[]
        {
            "Cabal Ritual",
            "Cabal Therapy",
            "Call to the Netherworld",
            "Consult the Star Charts",
            "Dead of Winter",
            "Decree of Pain",
            "Desperate Ritual",
            "Dig Through Time",
            // #4916 — the template's target phrase is not the printed one (#4908): refused, not offered wider or narrower.
            "Distress",
            "Divest",
            "Engulf the Shore",
            "Exhume",
            "Galvanic Relay",
            "Irencrag Feat",
            "Lead the Stampede",
            "Light Up the Stage",
            "Meltdown",
            "Memory Deluge",
            "Past in Flames",
            "Ponder",
            "Reanimate",
            "Reckless Impulse",
            "Reforge the Soul",
            "Rite of Flame",
            "Scapeshift",
            "Show and Tell",
            "Terminus",
            "Terror Tide",
            "Through the Breach",
            "Wheel of Fortune",
            "Wrenn's Resolve",
            "Yawgmoth's Will",
            "Zealous Persecution"
        });

    /// <summary>True when <paramref name="name"/> is a listed unsupported spell.</summary>
    public static bool Contains(string name) => !string.IsNullOrEmpty(name) && Names.Contains(name);
}
