using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.142 — Boast. The printed form is <c>Boast — [cost]: [effect]</c>, and
/// it means "[cost]: [effect]. Activate only if this creature attacked this turn
/// and only once each turn" (CR 702.142a). Both halves are read off the creature
/// itself, so a new object has neither attacked nor boasted (CR 400.7):
/// <list type="bullet">
///   <item>"attacked this turn" is the declaration the combat records on it;</item>
///   <item>"only once each turn" is <see cref="ActivatedAbility.OnceEachTurn"/>,
///   which Birgi, God of Storytelling raises to twice.</item>
/// </list>
/// </summary>
public static class BoastAbility
{
    public const string Keyword = "Boast";

    /// <summary>
    /// The boast ability of <paramref name="source"/>, which the caller mounts
    /// with <see cref="Permanent.AddAbility(IAbility)"/>.
    /// </summary>
    public static ActivatedAbility Build(Permanent source, string cost, IReadOnlyList<IEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrEmpty(cost))
            throw new ArgumentException("Boast cost must be non-empty.", nameof(cost));
        ArgumentNullException.ThrowIfNull(effects);

        var controller = source.Controller
            ?? source.Owner
            ?? throw new InvalidOperationException(
                "Boast source must have a controller or owner.");

        return new ActivatedAbility(
            source: source,
            controller: controller,
            costs: new ICost[] { new ManaCostCost(cost) },
            effects: effects)
        {
            KeywordName = Keyword,
        };
    }

    /// <summary>CR 702.142b. An activation event, including one whose ability was later countered.</summary>
    public static ITriggerCondition OnYouBoast() =>
        new EventTriggerCondition<AbilityActivatedEvent>((activation, trigger) =>
            activation.Ability is ActivatedAbility { IsBoast: true } ability
            && ReferenceEquals(ability.Controller, trigger.Controller));

    /// <summary>CR 118.7, 702.142b. A static reduction for each matching permanent you control.</summary>
    public sealed record CostReduction(int Amount, ObjectFilter PerPermanent) : IAbility;

    internal static int GenericDiscount(Player player)
    {
        var permanents = player.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Where(permanent => ReferenceEquals(permanent.Controller, player)).ToList();
        var discount = 0;
        foreach (var source in permanents)
            foreach (var reducer in source.Abilities.OfType<CostReduction>())
            {
                var scope = new Effects.LiveScope(source, player, source.ActiveEffects);
                discount += reducer.Amount * permanents.Count(permanent => Effects.LiveDefinition.Matches(reducer.PerPermanent, scope, permanent));
            }
        return discount;
    }

    /// <summary>
    /// Keyword marker on a permanent that lets the creatures its controller
    /// controls boast twice (Birgi, God of Storytelling).
    /// </summary>
    public const string BoastTwiceMarker = "Boast Twice";

    internal static int TimesEachTurn(Card boaster)
    {
        var controller = (boaster as Permanent)?.Controller ?? boaster.Owner;
        // "during each of your turns": on another player's turn it stays once.
        var active = controller?.Game?.Services.Effects.ActivePlayer;
        return controller is not null && ReferenceEquals(active, controller)
            && controller.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Any(p => ReferenceEquals(p.Controller, controller)
                      && p.Abilities.OfType<KeywordAbility>().Any(k => k.Keyword == BoastTwiceMarker))
            ? 2
            : 1;
    }
}
