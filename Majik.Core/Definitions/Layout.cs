namespace Majik.Core.Definitions;

/// <summary>
/// How a card's faces are laid out (CR 700.2 for a modal double-faced card; the layouts
/// of the card pool). It is data, so a definition says what it is. One value for every
/// layout the pool has; only <see cref="Normal"/> is built, and
/// <see cref="DefinitionBuild.Build"/> refuses any other, with the reason, until a slice
/// brings its frame.
/// </summary>
public enum Layout
{
    Normal,
    Split,
    Adventure,
    Transform,
    ModalDfc,
    Flip,
    Meld,
    Leveler,
    Class,
    Saga,
    Case,
    Prepare,
    ReversibleCard,
    Mutate,
    Prototype,
}

/// <summary>The pool's layout strings (the card seed's <c>layout</c>), each mapped to a
/// <see cref="Layout"/>. An unknown string fails: a new layout is added here and to the
/// design of its faces, never guessed.</summary>
public static class Layouts
{
    public static Layout FromSeed(string? layout) => layout?.ToLowerInvariant() switch
    {
        null or "" or "normal" => Layout.Normal,
        "split" => Layout.Split,
        "adventure" => Layout.Adventure,
        "transform" => Layout.Transform,
        "modal_dfc" => Layout.ModalDfc,
        "flip" => Layout.Flip,
        "meld" => Layout.Meld,
        "leveler" => Layout.Leveler,
        "class" => Layout.Class,
        "saga" => Layout.Saga,
        "case" => Layout.Case,
        "prepare" => Layout.Prepare,
        "reversible_card" => Layout.ReversibleCard,
        "mutate" => Layout.Mutate,
        "prototype" => Layout.Prototype,
        _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, "A layout with no mapping to a definition layout."),
    };
}
