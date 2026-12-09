using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;

namespace Majik.Core.CardData.Definitions;

/// <summary>What the X of "gets +X/+X until end of turn, where X is …" is.</summary>
internal enum PumpSelfX
{
    None,
    ItsPower,
    ItsToughness,
    YourLife,
    CardsInYourHand,
    CreatureCardsInYourGraveyard,
    PermanentsYouControl,
    SacrificedCreaturesPower,
}

/// <summary>
/// What a printed self-pump says beyond "gets ±N/±N until end of turn" (#5154):
/// the keyword it gains and what is added for X. Read from the text by
/// <see cref="OracleActivatedAbilityBinder"/>.
/// </summary>
internal sealed record PumpSelfRider
{
    public string? Keyword { get; init; }

    public PumpSelfX X { get; init; }

    /// <summary>1 for "+X", -1 for "-X", 0 for a printed number.</summary>
    public int PowerPerX { get; init; }

    public int ToughnessPerX { get; init; }

    /// <summary>The noun of "the number of [noun] you control".</summary>
    public PermanentNoun? Counted { get; init; }

    /// <summary>
    /// CR 608.2h — X is read once, as the ability resolves, from the game or,
    /// for the sacrificed creature, as it last existed. "You" is the ability's
    /// controller (CR 109.5). A negative result is zero (CR 107.1b): none of
    /// these lines says it doubles, so 701.10c does not apply.
    /// </summary>
    public int ReadX(ResolutionContext ctx, Permanent subject)
    {
        var you = ctx.Controller ?? subject.Controller ?? subject.Owner;
        var value = X switch
        {
            PumpSelfX.ItsPower => subject.GetEffectivePower(),
            PumpSelfX.ItsToughness => subject.GetEffectiveToughness(),
            PumpSelfX.YourLife => you!.LifeTotal,
            PumpSelfX.CardsInYourHand => you!.Zones.Hand.GetCards().Count(),
            PumpSelfX.CreatureCardsInYourGraveyard =>
                you!.Zones.Graveyard.GetCards().Count(static c => CurrentTypes.HasType(c, CardType.Creature)),
            PumpSelfX.PermanentsYouControl =>
                you!.Zones.Battlefield.GetCards().OfType<Permanent>().Count(Counted!.Matches),
            PumpSelfX.SacrificedCreaturesPower => ctx.CostSacrifice?.View.Power ?? 0,
            _ => 0,
        };
        return Math.Max(0, value);
    }
}
