using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Scavenging Ooze ({1}{G}, Creature — Ooze 2/2).
///
/// Oracle text: "{G}: Exile target card from a graveyard. If it was a creature
/// card, put a +1/+1 counter on this creature and you gain 1 life."
///
/// The target is any card in any player's graveyard, chosen as the ability is
/// activated (CR 115.1, 602.2b) and rechecked as it resolves (CR 608.2b).
/// </summary>
[CardName("Scavenging Ooze")]
public static class ScavengingOozeFactory
{
    /// <summary>
    /// Construct Scavenging Ooze. The activated ability scans every player's
    /// graveyard for the first creature card to exile (CR 109.1 — graveyard
    /// cards are public across all players), reading the players from the LIVE
    /// resolution context (<c>ctx.Game.AllPlayers</c>) at resolution — no
    /// captured player resolver, so it is correct on the production routed
    /// build (mirrors #2551). With no live game context only the controller's
    /// graveyard is reachable (shape-only paths). This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: "Scavenging Ooze",
            manaCost: "{1}{G}",
            power: 2,
            toughness: 2,
            subtypes: new[] { CardSubtype.Ooze });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // {G}: Exile target card from a graveyard. If it was a creature
        // card, put a +1/+1 counter on this creature and you gain 1 life.
        //
        // CR 115.1 / 602.2b — any card in any player's graveyard is a legal
        // target, chosen as the ability is activated; one that left the
        // graveyard before resolution makes the ability do nothing
        // (CR 608.2b).
        //
        // RE-SOURCE-SAFE: "this creature" and "you" are read off the live
        // ResolutionContext (falling back to the authored card / owner on the
        // context-less sync path), so Agatha's Soul Cauldron can re-home the
        // real ability with ActivatedAbility.RebindTo (CR 707.2 / 613.1f).
        // ----------------------------------------------------------------
        var exileEffect = new Effect(
            "Scavenging Ooze: exile target card from a graveyard; a creature card gives +1/+1 and 1 life",
            ctx =>
            {
                var target = ctx.ChosenTargets.SelectMany(slot => slot).OfType<ICard>().FirstOrDefault();
                if (target is null || target.Zone != ZoneType.Graveyard) return ValueTask.CompletedTask;

                // "If it was a creature card" — what it was in the graveyard.
                var wasCreature = CurrentTypes.IsCreature(target);
                Fx.MoveToExile(target);
                if (!wasCreature) return ValueTask.CompletedTask;

                var subject = (ctx.Source as Permanent) ?? abilitySource;
                CountersService.Add(subject, Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
                Fx.GainLife(ctx.Controller ?? subject.Controller ?? owner, 1);
                return ValueTask.CompletedTask;
            });

        var activated = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{G}") },
            effects: new IEffect[] { exileEffect },
            targetRequests: new[] { TargetRequest.For(TargetSpec.Target("target card from a graveyard")) },
            rebindSafe: true);

        card.AddAbility(activated);

        return card;
    }
}
