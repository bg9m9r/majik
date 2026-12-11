namespace Majik.Core.Game;

/// <summary>
/// CR 608.2g — a cast an effect makes while it resolves, and what the effect
/// says about it. Everything else about the cast is as for any other: the steps
/// of CR 601.2 and their judges. The card's timing does not apply.
/// </summary>
public sealed record EffectCast
{
    private EffectCast() { }

    /// <summary>"You may cast the copy" (CR 707.12): the card's costs are paid.</summary>
    public static EffectCast PayingItsCosts => new();

    /// <summary>Cast without paying its mana cost (CR 118.9), for a spell with
    /// a mana value below <paramref name="manaValueBelow"/> if given (cascade,
    /// CR 702.85a).</summary>
    public static EffectCast WithoutPaying(int? manaValueBelow = null) =>
        new() { WithoutPayingManaCost = true, ManaValueBelow = manaValueBelow };

    /// <summary>The cast suspend gives (CR 702.62a).</summary>
    public static EffectCast FromSuspend => new() { WithoutPayingManaCost = true, Suspend = true };

    /// <summary>"You may cast it transformed without paying its mana cost" (CR 310.11b,
    /// 712.11a): only the back face is offered.</summary>
    public static EffectCast TransformedWithoutPaying => new() { WithoutPayingManaCost = true, Transformed = true };

    public bool WithoutPayingManaCost { get; private init; }

    public bool Transformed { get; private init; }

    public int? ManaValueBelow { get; private init; }

    public bool Suspend { get; private init; }
}
