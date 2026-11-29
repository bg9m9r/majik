namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #3538 — the spells still bound by a template that does not account for
/// all of their text. A spell is bound fully or not castable; these are the
/// exception, kept castable as before until the owner decides whether
/// template-only spells with text left over are switched off. None is an
/// implemented card or a card in a built-in deck (guards:
/// <c>PartialTemplateBindsTests</c> in Core and Api). Each is reported as a
/// partial implementation. Shrink-only: a spell leaves when it is bound
/// fully, by a template or its own definition.
/// </summary>
public static partial class PartialTemplateBinds
{
    /// <summary>Whether <paramref name="name"/> may be bound with text left over.</summary>
    public static bool Contains(string? name) => name is not null && Names.Contains(name);

    /// <summary>The listed spells.</summary>
    public static IReadOnlySet<string> Names => _names ??= new HashSet<string>(List, StringComparer.Ordinal);

    private static HashSet<string>? _names;
}
