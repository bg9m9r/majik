namespace Majik.Bot.Decks;

/// <summary>
/// Looks up an archetype's deck list by name.
/// </summary>
public static class BotDeckCatalog
{
    private static readonly Dictionary<string, IReadOnlyList<string>> _decks = new()
    {
        ["Burn"]              = BurnDeck.Cards,
        ["Prowess"]           = ProwessDeck.Cards,
        ["BorosEnergy"]       = BorosEnergyDeck.Cards,
        ["Yawg"]              = YawgDeck.Cards,
        ["Affinity"]          = AffinityDeck.Cards,
        ["RubyStorm"]         = RubyStormDeck.Cards,
        ["Belcher"]           = BelcherDeck.Cards,
        ["GoryoVengeance"]    = GoryoVengeanceDeck.Cards,
        ["LivingEnd"]         = LivingEndDeck.Cards,
        ["EldraziTron"]       = EldraziTronDeck.Cards,
        ["GrixisReanimator"]  = GrixisReanimatorDeck.Cards,
        ["DimirMidrange"]     = DimirMidrangeDeck.Cards,
        ["EldraziRamp"]       = EldraziRampDeck.Cards,
        ["Neobrand"]          = NeobrandDeck.Cards,
        ["EsperBlink"]        = EsperBlinkDeck.Cards,
        ["SultaiMidrange"]    = SultaiMidrangeDeck.Cards,
        ["MonoBlackMidrange"] = MonoBlackMidrangeDeck.Cards,
        ["AzoriusBlink"]        = AzoriusBlinkDeck.Cards,
        ["AzoriusControl"]      = AzoriusControlDeck.Cards,
        ["BorosLandDestruction"] = BorosLandDestructionDeck.Cards,
        ["Rhinos"]              = RhinosDeck.Cards,
        ["DomainZoo"]           = DomainZooDeck.Cards,
        ["AzoriusLotusBelcher"] = AzoriusLotusBelcherDeck.Cards,
    };

    /// <summary>Every deck list of the catalog, playable in full or not: what
    /// the bot's own models, the full-game gate and the audits read.</summary>
    public static IReadOnlyCollection<string> AllArchetypes => _decks.Keys;

    /// <summary>
    /// The decks a player can be offered (#4886; owner decision #4884): the
    /// ones whose main deck a game plays in full
    /// (<see cref="BotDeckAvailability.IsAvailable"/>). A deck with a card
    /// that is refused, for one because a printed line is not proved in a
    /// real game yet, is left out until its cards are proved, so a client
    /// that lists these never offers a deck that cannot be played. Computed
    /// once, against the embedded card pool. <see cref="Get"/> still answers
    /// for every deck of <see cref="AllArchetypes"/>.
    /// </summary>
    public static IReadOnlyCollection<string> Archetypes => Available.Value;

    private static readonly Lazy<IReadOnlyCollection<string>> Available = new(
        () => _decks.Keys.Where(a => BotDeckAvailability.Of(a).IsAvailable).ToList(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static IReadOnlyList<string> Get(string archetype)
        => _decks.TryGetValue(archetype, out var list)
            ? list
            : throw new ArgumentException($"Unknown bot archetype: {archetype}", nameof(archetype));

    /// <summary>
    /// CR 100.4 / CR 408 — the archetype's 15-card sideboard (a.k.a. the
    /// wishboard). Defined per archetype in <see cref="BotDeckSideboards"/>;
    /// every card name resolves in the embedded seed (audited by
    /// <c>DeckBindingAuditTests</c>). Wish-tutor effects and nominated
    /// companions read this pile via <see cref="Majik.Core.Players.Player.Wishboard"/>
    /// once it is populated at match start.
    ///
    /// <para>Returns <see cref="System.Array.Empty{T}"/> for any
    /// <em>known</em> archetype that does not (yet) declare a sideboard, so
    /// the caller always gets a usable list and never a crash. Throws
    /// <see cref="ArgumentException"/> only for an <em>unknown</em> archetype,
    /// mirroring <see cref="Get"/>.</para>
    /// </summary>
    public static IReadOnlyList<string> GetSideboard(string archetype)
    {
        if (!_decks.ContainsKey(archetype))
            throw new ArgumentException($"Unknown bot archetype: {archetype}", nameof(archetype));

        return BotDeckSideboards.ByArchetype.TryGetValue(archetype, out var sb)
            ? sb
            : Array.Empty<string>();
    }

    public static string DisplayName(string archetype) => archetype switch
    {
        "Burn"              => "Bot — Burn",
        "Prowess"           => "Bot — Prowess",
        "BorosEnergy"       => "Bot — Boros Energy",
        "Yawg"              => "Bot — Yawgmoth",
        "Affinity"          => "Bot — Affinity",
        "RubyStorm"         => "Bot — Ruby Storm",
        "Belcher"           => "Bot — Belcher",
        "GoryoVengeance"    => "Bot — Goryo's Vengeance",
        "LivingEnd"         => "Bot — Living End",
        "EldraziTron"       => "Bot — Eldrazi Tron",
        "GrixisReanimator"  => "Bot — Grixis Reanimator",
        "DimirMidrange"     => "Bot — Dimir Midrange",
        "EldraziRamp"       => "Bot — Eldrazi Ramp",
        "Neobrand"          => "Bot — Neobrand",
        "EsperBlink"        => "Bot — Esper Blink",
        "SultaiMidrange"    => "Bot — Sultai Midrange",
        "MonoBlackMidrange" => "Bot — Mono-Black Midrange",
        "AzoriusBlink"        => "Bot — Azorius Blink",
        "AzoriusControl"      => "Bot — Azorius Control",
        "BorosLandDestruction" => "Bot — Boros Land Destruction",
        "Rhinos"              => "Bot — Rhinos",
        "DomainZoo"           => "Bot — Domain Zoo",
        "AzoriusLotusBelcher" => "Bot — Azorius Lotus Belcher",
        _ => $"Bot — {archetype}",
    };

    /// <summary>Human-friendly archetype name with spaces, WITHOUT the
    /// "Bot — " prefix — for client dropdowns where the field is already
    /// labelled "Bot Archetype". Derived from <see cref="DisplayName"/>.</summary>
    public static string Label(string archetype)
    {
        const string prefix = "Bot — ";
        var name = DisplayName(archetype);
        return name.StartsWith(prefix, StringComparison.Ordinal)
            ? name[prefix.Length..]
            : name;
    }
}
