namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #3538 — the spells still bound by a template that does not account for
/// all of their text. A spell binds, in order, by its factory's declared
/// definition, then a template that accounts for its whole text, then its
/// factory's adapted builder. Only a spell listed here may then fall back to
/// a template that drops part of its text, as it did before; every other
/// spell with no full binding is not castable. Whether listed spells are
/// switched off is an owner decision.
/// <para>Three groups: (a) template-only spells in no built-in deck,
/// (b) implemented cards with no spell definition of their own, and
/// (c) cards in a built-in deck, each with the item that fixes it. Each
/// listed spell is reported as a partial implementation
/// (<see cref="Reason"/>). Shrink-only, guarded in Core and Api tests: a
/// spell leaves when it is bound fully.</para>
/// </summary>
public static partial class PartialTemplateBinds
{
    /// <summary>A listed spell's item and the text its template drops.</summary>
    public sealed record PartialBind(int Issue, string DroppedText);

    /// <summary>Whether <paramref name="name"/> may be bound with text left over.</summary>
    public static bool Contains(string? name) =>
        name is not null && (UnimplementedNames.Contains(name) || Implemented.ContainsKey(name) || BuiltInDeck.ContainsKey(name));

    /// <summary>(a) Template-only spells in no built-in deck.</summary>
    public static IReadOnlySet<string> UnimplementedNames => _unimplemented ??= new HashSet<string>(Unimplemented, StringComparer.Ordinal);

    private static HashSet<string>? _unimplemented;

    /// <summary>(b) Implemented cards in no built-in deck.</summary>
    public static IReadOnlyDictionary<string, PartialBind> ImplementedCards => Implemented;

    /// <summary>(c) Cards in a built-in deck.</summary>
    public static IReadOnlyDictionary<string, PartialBind> BuiltInDeckCards => BuiltInDeck;

    /// <summary>
    /// #3991 (closed; it absorbed #3956) — the damage spells whose factory
    /// builder dealt its damage around the replacement bus, with no source.
    /// They keep the template that binds part of their text (its damage goes
    /// through the bus) instead of their adapted builder. Listed by name: each
    /// entry's item is the open class its dropped text belongs to (#4156).
    /// </summary>
    private static readonly HashSet<string> KeepTemplate = new(StringComparer.Ordinal)
    {
        @"Atarka's Command",
        @"Brimstone Volley",
        @"Burst Lightning",
        @"Cathartic Pyre",
        @"Char",
        @"Collective Defiance",
        @"Defibrillating Current",
        @"Electrickery",
        @"Fiery Impulse",
        @"Galvanize",
        @"Heated Debate",
        @"Igneous Inspiration",
        @"Incinerate",
        @"Jeskai Charm",
        @"Lava Axe",
        @"Magmatic Sinkhole",
        @"Mizzium Mortars",
        @"Needle Drop",
        @"Play with Fire",
        @"Reckless Rage",
        @"Rending Volley",
        @"Rift Bolt",
        @"Rip Apart",
        @"Roast",
        @"Roil Eruption",
        @"Searing Blood",
        @"Slick Sequence",
        @"Sunlance",
        @"Surge of Salvation",
        @"Unholy Heat",
        @"Voltage Surge",
        @"Wildfire Howl",
        @"Witchstalker Frenzy",
        @"Galvanic Blast",
        @"Lava Dart",
        @"March of Wretched Sorrow",
        @"Molten Rain",
        @"Soul Spike",
        @"Thraben Charm",
    };

    /// <summary>The spells that keep their partial template over their factory's adapted builder (#3991).</summary>
    public static IReadOnlySet<string> KeepingTheirTemplate => KeepTemplate;

    /// <summary>Whether <paramref name="name"/> keeps its partial template over its factory's adapted builder (#3991).</summary>
    public static bool KeepsItsTemplate(string? name) =>
        name is not null && KeepTemplate.Contains(name)
        && (Implemented.ContainsKey(name) || BuiltInDeck.ContainsKey(name));

    /// <summary>The open item a group (a) spell's refusal cites: template-only
    /// spells bound in part (successor of the closed #3538 for its list).</summary>
    public const int TemplateOnlyBoundInPart = 4229;

    /// <summary>Why a listed spell is a partial implementation; null when it is not listed.</summary>
    public static string? Reason(string? name)
    {
        if (name is null) return null;
        // #4014 — a spell bound without its printed additional cost (#4147).
        if (UnchargedAdditionalCosts.Reason(name) is { } uncharged) return uncharged;
        if (Implemented.TryGetValue(name, out var b) || BuiltInDeck.TryGetValue(name, out b))
            return $"bound by a template that drops \"{b.DroppedText}\" (#{b.Issue})";
        return UnimplementedNames.Contains(name) ? $"bound by a template that drops part of its text (#{TemplateOnlyBoundInPart})" : null;
    }

    /// <summary>
    /// What a listed spell is missing, in plain words for a player
    /// (<see cref="CardRefusal.Summary"/>): the same cases as <see cref="Reason"/>.
    /// </summary>
    public static string Summary(string name)
    {
        if (UnchargedAdditionalCosts.Summary(name) is { } uncharged) return uncharged;
        return CardRefusal.TextNotSupported(
            Implemented.TryGetValue(name, out var b) || BuiltInDeck.TryGetValue(name, out b)
                ? NamedAsThisSpell(b.DroppedText)
                : null);
    }

    /// <summary>The lists write the card's own name as "~"; a player reads
    /// "this spell", capitalised where it opens the text, a sentence or a
    /// bulleted mode.</summary>
    private static string NamedAsThisSpell(string text)
    {
        if (!text.Contains('~', StringComparison.Ordinal)) return text;
        var result = new System.Text.StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '~') { result.Append(text[i]); continue; }
            var before = i - 1;
            while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
            result.Append(before < 0 || text[before] is '.' or '•' ? "This spell" : "this spell");
        }
        return result.ToString();
    }
}
