namespace Majik.Core.CardData;

/// <summary>
/// #3981 — the lands a real game builds through their card definition (their
/// <c>[CardName]</c> factory) instead of by binding their text.
/// <para>
/// A land is built one way, and that way binds every printed line. Most lands
/// are built from their text by the oracle binders (mana, enters tapped, shock,
/// fetch, utility and creature-land abilities); their factories omit what the
/// binders add as the card enters. The lands listed here print a line no binder
/// reads (Spymaster's Vault's connive, the surveil lands' activated surveil), or a
/// mana line whose rider the mana binder drops (the pain lands' "This land
/// deals 1 damage to you.", the Tron lands' "add {C}{C} instead", Cabal
/// Coffers' "Add {B} for each Swamp you control", #4126), so their text alone would leave it dead or
/// partial: they are built by their factory, with the
/// same additive overlay a non-land factory gets (types, keywords, enters
/// tapped and the other "as it enters" replacements).
/// </para>
/// <para>
/// <c>LandRouteClassTests</c> keeps the list exact: every implemented land's
/// printed lines exist on the permanent in a real game, a listed land's text
/// alone leaves a line unbound, and a land leaves the list when a binder learns
/// its line.
/// </para>
/// </summary>
public static class LandsBuiltByDefinition
{
    /// <summary>The land names, ordinal.</summary>
    public static readonly IReadOnlySet<string> Names = new HashSet<string>(StringComparer.Ordinal)
    {
        "Academy Ruins",
        "Adarkar Wastes",
        "Barbarian Ring",
        "Battlefield Forge",
        "Blast Zone",
        "Blinkmoth Nexus",
        "Blinkmoth Well",
        "Brushland",
        "Cabal Coffers",
        "Cabal Stronghold",
        "Castle Embereth",
        "Caves of Koilos",
        "Cephalid Coliseum",
        "Cori Mountain Monastery",
        "Desert",
        "Dwarven Mine",
        "Eiganjo Castle",
        "Emeria, the Sky Ruin",
        "Escape Tunnel",
        "Eye of Ugin",
        "Field of the Dead",
        "Fields of Strife",
        "Flagstones of Trokair",
        "Forum of Amity",
        "Fountainport",
        "Geier Reach Sanitarium",
        "Gingerbread Cabin",
        "Grasping Dunes",
        "Hall of Heliod's Generosity",
        "Hanweir Battlements",
        "Holdout Settlement",
        "Idyllic Grange",
        "Ifnir Deadlands",
        "Karakas",
        "Karn's Bastion",
        "Karplusan Forest",
        "Kessig Wolf Run",
        "Llanowar Wastes",
        "Lupinflower Village",
        "Maestros Theater",
        "Mikokoro, Center of the Sea",
        "Minamo, School at Water's Edge",
        "Mirrodin's Core",
        "Mirrorpool",
        "Mishra's Factory",
        "Mishra's Foundry",
        "Monumental Henge",
        "Murmuring Bosk",
        "Mystic Sanctuary",
        "Nephalia Drownyard",
        "Obscura Storefront",
        "Okina, Temple to the Grandfathers",
        "Ominous Asylum",
        "Paradox Gardens",
        "Pendelhaven",
        "Plaza of Heroes",
        "Quicksand",
        "Riverglide Pathway // Lavaglide Pathway",
        "Riveteers Overlook",
        "Rogue's Passage",
        "Sandstorm Verge",
        "Savage Mansion",
        "Scavenger Grounds",
        "Scrying Sheets",
        "Shefet Dunes",
        "Shifting Woodland",
        "Shivan Reef",
        "Shizo, Death's Storehouse",
        "Sinister Hideout",
        "Slayers' Stronghold",
        "Spectacle Summit",
        "Spymaster's Vault",
        "Suburban Sanctuary",
        "Sulfurous Springs",
        "Sunhome, Fortress of the Legion",
        "Survivors' Encampment",
        "The Mycosynth Gardens",
        "Thespian's Stage",
        "Titan's Grave",
        "Ugin's Labyrinth",
        "Underground River",
        "University Campus",
        "Urza's Mine",
        "Urza's Power Plant",
        "Urza's Tower",
        "Yavimaya Coast",
    };

    /// <summary>Whether <paramref name="name"/> is a land built through its definition.</summary>
    public static bool Contains(string? name) => Contains(name, BuiltFromTextOnThisFlow);

    /// <summary><see cref="Contains(string?)"/> for a build whose lands from
    /// text are <paramref name="builtFromText"/>.</summary>
    internal static bool Contains(string? name, IReadOnlySet<string> builtFromText) =>
        name is not null && Names.Contains(name) && !builtFromText.Contains(name);

    private static readonly AsyncLocal<IReadOnlySet<string>?> BuiltFromText = new();
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    /// <summary>The lands a test is building from their text right now
    /// (<see cref="BuildFromTextFor"/>), bypassing every definition route, the
    /// <c>Create(CardBuildContext)</c> one included. A game reads it once, into
    /// its <see cref="Majik.Core.Game.GameOptions"/>.</summary>
    internal static IReadOnlySet<string> BuiltFromTextOnThisFlow => BuiltFromText.Value ?? None;

    /// <summary>Test seam: until disposed, the named listed lands are built
    /// from their text on this flow, so a test can show what a real game
    /// would lack without their definition (the list's membership proof).</summary>
    internal static IDisposable BuildFromTextFor(params string[] names)
    {
        var previous = BuiltFromText.Value;
        BuiltFromText.Value = new HashSet<string>(names, StringComparer.Ordinal);
        return new Restore(previous);
    }

    private sealed class Restore(IReadOnlySet<string>? previous) : IDisposable
    {
        public void Dispose() => BuiltFromText.Value = previous;
    }
}
