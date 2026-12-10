using System.Runtime.CompilerServices;
using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game;

/// <summary>One half of a split card (CR 709.1): its name, mana cost and
/// whether it is a sorcery (else an instant).</summary>
public sealed record SplitHalfSpec(string Name, string ManaCost, bool IsSorcery)
{
    public ManaCost Cost => ValueObjects.ManaCost.Parse(ManaCost);

    public Cards.Types.CardType Type => IsSorcery ? Cards.Types.CardType.Sorcery : Cards.Types.CardType.Instant;

    /// <summary>CR 709.3a — this half as a spell on the stack: its own name,
    /// mana cost and type only.</summary>
    public SpellFace Face => SpellFace.Spell(Name, Cost, Type);
}

/// <summary>A split card (CR 709): its two halves, and whether it has fuse
/// (CR 702.102).</summary>
public sealed record SplitCardSpec(string Name, SplitHalfSpec Left, SplitHalfSpec Right, bool Fuse)
{
    /// <summary>Whether <paramref name="card"/> is this split card (by its
    /// combined name or, when built as its left half, that half's name). The
    /// printed name is read, so a half being cast still counts.</summary>
    public bool Is(ICard card) => card is not null
        && (string.Equals(SplitCards.PrintedName(card), Name, StringComparison.Ordinal)
            || string.Equals(SplitCards.PrintedName(card), Left.Name, StringComparison.Ordinal));

    public SplitHalfSpec this[SplitCardCast.Half half] => half == SplitCardCast.Half.Left ? Left : Right;

    /// <summary>CR 702.102c — a fused split spell's mana cost is the total of
    /// both halves' mana costs.</summary>
    public ManaCost FusedCost => SplitCardCast.FuseCost(Left.ManaCost, Right.ManaCost);

    /// <summary>CR 709.4d / 702.102c — a fused split spell has both halves'
    /// characteristics combined: both names, the total mana cost, both types.</summary>
    public SpellFace RightFace => Right.Face with { Selection = Definitions.FaceSelection.Back };

    public SpellFace FusedFace => new(
        Name, FusedCost,
        Left.Type == Right.Type ? new[] { Left.Type } : new[] { Left.Type, Right.Type },
        Array.Empty<Cards.Types.CardSubtype>(), Definitions.FaceSelection.Both);
}

/// <summary>
/// CR 709 — the split cards the engine implements. The card object built for
/// a split card carries the left half's characteristics; this table names
/// both halves, so a player can choose which half to cast (CR 709.3) and, for
/// a card with fuse, cast both (CR 702.102). A test checks the table against
/// the card data.
///
/// Each half's spell is the stage-2 definition of the factory named after the
/// half (<c>[CardName("Ice")]</c>, <c>Definition(SpellBindContext)</c>). The
/// cast dispatcher resolves a definition per card object, so a half is looked
/// up through <see cref="HalfReference"/>: a stand-in object named after the
/// half, never put in a zone, that the definition lookup maps back to the
/// card (<see cref="TryGetHalf"/>).
/// </summary>
public static class SplitCards
{
    private static readonly IReadOnlyDictionary<string, SplitCardSpec> Table =
        new[]
        {
            new SplitCardSpec("Fire // Ice", new("Fire", "{1}{R}", false), new("Ice", "{1}{U}", false), Fuse: false),
            new SplitCardSpec("Wear // Tear", new("Wear", "{1}{R}", false), new("Tear", "{W}", false), Fuse: true),
            new SplitCardSpec("Beck // Call", new("Beck", "{G}{U}", true), new("Call", "{4}{W}{U}", true), Fuse: true),
            new SplitCardSpec("Push // Pull", new("Push", "{1}{W/B}", true), new("Pull", "{4}{B/R}{B/R}", true), Fuse: false),
            new SplitCardSpec("Boom // Bust", new("Boom", "{1}{R}", true), new("Bust", "{5}{R}", true), Fuse: false),
            new SplitCardSpec("Crime // Punishment", new("Crime", "{3}{W}{B}", true), new("Punishment", "{X}{B}{G}", true), Fuse: false),
            new SplitCardSpec("Dead // Gone", new("Dead", "{R}", false), new("Gone", "{2}{R}", false), Fuse: false),
        }.ToDictionary(s => s.Name, StringComparer.Ordinal);

    /// <summary>Every split card in the table.</summary>
    public static IEnumerable<SplitCardSpec> All => Table.Values;

    private static readonly IReadOnlyDictionary<string, SplitCardSpec> ByLeftName =
        Table.Values.ToDictionary(s => s.Left.Name, StringComparer.Ordinal);

    /// <summary>
    /// The split card <paramref name="card"/> is, or null. A deck-built split
    /// card whose left half has a factory of its own is built by that factory
    /// and carries the left half's name ("Fire" for Fire // Ice); the others
    /// carry the combined name.
    /// </summary>
    public static SplitCardSpec? For(ICard card)
    {
        if (card is null || TryGetHalf(card, out _, out _)) return null;
        if (card is Card { SplitSpec: { } stamped }) return stamped;
        var name = PrintedName(card);
        return Table.TryGetValue(name, out var spec) || ByLeftName.TryGetValue(name, out spec) ? spec : null;
    }

    /// <summary>The name <paramref name="card"/> was built with, not the face
    /// it may be being cast as (<see cref="Card.PrintedName"/>).</summary>
    public static string PrintedName(ICard card) => card is Card c ? c.PrintedName : card.Name;

    /// <summary>The split card named <paramref name="name"/>, or null.</summary>
    public static SplitCardSpec? Named(string name) =>
        !string.IsNullOrEmpty(name) && Table.TryGetValue(name, out var spec) ? spec : null;

    private sealed record HalfOf(ICard Whole, SplitCardCast.Half Half);

    private static readonly ConditionalWeakTable<ICard, HalfOf> Halves = new();
    private static readonly ConditionalWeakTable<ICard, ICard[]> References = new();

    /// <summary>
    /// The stand-in for <paramref name="half"/> of <paramref name="whole"/>:
    /// the key under which that half's definition is resolved. One object per
    /// card and half, so a memoized lookup is reused.
    /// </summary>
    public static ICard HalfReference(ICard whole, SplitCardCast.Half half)
    {
        ArgumentNullException.ThrowIfNull(whole);
        var spec = For(whole) ?? throw new ArgumentException($"{whole.Name} is not a split card", nameof(whole));
        var pair = References.GetValue(whole, w => new[] { Build(w, spec, SplitCardCast.Half.Left), Build(w, spec, SplitCardCast.Half.Right) });
        return pair[(int)half];
    }

    private static ICard Build(ICard whole, SplitCardSpec spec, SplitCardCast.Half half)
    {
        var h = spec[half];
        Card card = h.IsSorcery ? new Sorcery(h.Name, h.ManaCost) : new Instant(h.Name, h.ManaCost);
        if (whole.Owner is { } owner) card.SetOwner(owner);
        Halves.Add(card, new HalfOf(whole, half));
        return card;
    }

    /// <summary>When <paramref name="reference"/> is a <see cref="HalfReference"/>:
    /// the card it stands for and which half.</summary>
    public static bool TryGetHalf(ICard reference, out ICard whole, out SplitCardCast.Half half)
    {
        if (reference is not null && Halves.TryGetValue(reference, out var of))
        {
            whole = of.Whole;
            half = of.Half;
            return true;
        }
        whole = null!;
        half = default;
        return false;
    }
}
