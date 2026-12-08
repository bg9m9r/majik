using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Combat Celebrant (Amonkhet, {2}{R}). Creature —
/// Human Warrior 4/1. Oracle text:
///   "If this creature hasn't been exerted this turn, you may exert it as
///    it attacks. When you do, untap all other creatures you control and
///    after this phase, there is an additional combat phase. (An exerted
///    creature won't untap during your next untap step.)"
///
/// <b>Exert (CR 701.43d, 508.1g)</b> — an optional cost to attack
/// (<see cref="ExertAsItAttacksAbility"/>), offered only while the creature
/// has not been exerted this turn, so the additional combat it gives does not
/// offer it again. It is paid through <see cref="ExertAction"/>. The "When
/// you do" is its linked triggered ability (CR 607.2h): it untaps every other
/// creature its controller controls (CR 701.26) and adds a combat phase after
/// this one, with no main phase after it (CR 506.1, 500.8), on the queue
/// <see cref="TurnDriver"/> drains.
/// </summary>
[CardName("Combat Celebrant")]
public static class CombatCelebrantFactory
{
    public const string CardName = "Combat Celebrant";
    public const string PrintedManaCost = "{2}{R}";
    public const int Power = 4;
    public const int Toughness = 1;

    private const string WhenYouDo =
        "Untap all other creatures you control and after this phase, there is an additional combat phase";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            CardName, PrintedManaCost, Power, Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Warrior });
        card.SetOwner(owner);
        card.SetController(owner);

        card.AddAbility(new ExertAsItAttacksAbility(card, owner,
            "When you do, untap all other creatures you control and after this phase, there is an additional combat phase.",
            BotIntent.None,
            whenYouDo: new IEffect[]
                {
                    Effect.WithContext(WhenYouDo, static rc =>
                    {
                        var controller = rc.Controller;
                        if (controller is null) return;
                        // "Untap all OTHER creatures you control."
                        foreach (var c in controller.Zones.Battlefield.GetCards().Creatures().ToList())
                        {
                            if (ReferenceEquals(c, rc.Source)) continue;
                            Majik.Core.Primitives.Fx.Untap(c);
                        }

                        // "After this phase, there is an additional combat
                        // phase": a combat-only grant on the per-game queue.
                        AdditionalCombatRegistryProvider.Current.EnqueueAdditional(followedByMainPhase: false);
                    }),
                },
            onlyIfNotExertedThisTurn: true));

        return card;
    }
}
