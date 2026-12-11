using Majik.Core.Definitions;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>The current names of an object (CR 201.2a, 709.4a, 709.5).
/// The display label for two faces is never itself a name.</summary>
internal readonly struct ObjectNames
{
    private readonly string? _first;
    private readonly string? _second;

    internal ObjectNames(string? first, string? second = null)
    {
        _first = string.IsNullOrEmpty(first) ? null : first;
        _second = string.IsNullOrEmpty(second) || string.Equals(first, second, StringComparison.Ordinal) ? null : second;
    }

    internal bool Has(string name) => Matches(_first, name) || Matches(_second, name);

    internal bool Shares(ObjectNames other) =>
        other._first is { } first && Has(first) || other._second is { } second && Has(second);

    internal bool SameAs(ObjectNames other) =>
        _first == other._first && _second == other._second || _first == other._second && _second == other._first;

    internal string Display => _first is null ? _second ?? "" : _second is null ? _first : $"{_first} // {_second}";

    internal IReadOnlyList<string> ToList() => _first is null
        ? _second is null ? [] : [_second]
        : _second is null ? [_first] : [_first, _second];

    private static bool Matches(string? one, string other) =>
        one is not null && other.Length > 0 && string.Equals(
            CardData.CardNameAliases.Resolve(one), CardData.CardNameAliases.Resolve(other),
            StringComparison.OrdinalIgnoreCase);
}

/// <summary>Rules reads of the active names, including name choices and copiable values.</summary>
public static class CardNames
{
    public static IReadOnlyList<string> Of(ICard card) => Current(card).ToList();

    public static bool Has(ICard card, string name) => Current(card).Has(name);

    public static bool Shared(Permanent one, Permanent other) => Current(one).Shares(Current(other));

    internal static ObjectNames Current(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card is Permanent { IsFaceDown: true } || card is Card { IsExiledFaceDown: true }) return default;
        if (card is Permanent { Zone: ZoneType.Battlefield } permanent)
            return permanent.ActiveEffects?.EffectiveNames(permanent) ?? Printed(permanent);
        return Printed(card);
    }

    internal static ObjectNames Printed(ICard card, SelectedFaces? selected = null)
    {
        if (card is not Card concrete) return new(card.Name);
        if (concrete is Permanent { IsFaceDown: true } || concrete.IsExiledFaceDown) return default;
        selected ??= SelectedFaces.Multi(concrete);
        if (selected is not null) return selected.ActiveNames;
        if (concrete.CastFace is not { Selection: not FaceSelection.Both }
            && (concrete.SplitSpec ?? (concrete.PrintedDefinition is null ? Game.SplitCards.For(concrete) : null)) is { } split)
            return new(split.Left.Name, split.Right.Name);
        return new(concrete.Name);
    }
}
