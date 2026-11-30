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
    /// #3991 (which absorbed #3956) — the item of the damage spells whose
    /// factory builder deals its damage around the replacement bus, with no
    /// source. They keep the template that binds part of their text (its
    /// damage goes through the bus) instead of their adapted builder, until
    /// all noncombat damage does too.
    /// </summary>
    public const int FactoryDamageBypassesTheBus = 3991;

    /// <summary>Whether <paramref name="name"/> keeps its partial template over its factory's adapted builder (#3991).</summary>
    public static bool KeepsItsTemplate(string? name) =>
        name is not null
        && (Implemented.TryGetValue(name, out var b) || BuiltInDeck.TryGetValue(name, out b))
        && b.Issue == FactoryDamageBypassesTheBus;

    /// <summary>Why a listed spell is a partial implementation; null when it is not listed.</summary>
    public static string? Reason(string? name)
    {
        if (name is null) return null;
        // #4014 — a spell bound without its printed additional cost (#4147).
        if (UnchargedAdditionalCosts.Reason(name) is { } uncharged) return uncharged;
        if (Implemented.TryGetValue(name, out var b) || BuiltInDeck.TryGetValue(name, out b))
            return $"bound by a template that drops \"{b.DroppedText}\" (#{b.Issue})";
        return UnimplementedNames.Contains(name) ? "bound by a template that drops part of its text (#3538)" : null;
    }
}
