using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates.Templates.Bespoke;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Despise (various sets, {B}).
///
/// Sorcery. Oracle text:
///   "Target opponent reveals their hand. You choose a creature or planeswalker
///    card from it. That player discards that card."
///
/// <see cref="DuressFactory"/>-shape targeted discard with a
/// creature-or-planeswalker filter and no life cost. Reveal (CR 701.16) → caster
/// picks via <see cref="IPlayerAgent.ChooseFromHandAsync"/> (intent HandHate;
/// deterministic first-legal fallback) → discard Hand → Graveyard.
/// </summary>
[CardName("Despise")]
public static class DespiseFactory
{
    public const string CardName = "Despise";
    public const string PrintedManaCost = "{B}";

    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the reveal → pick (creature or planeswalker) → discard
    /// SpellDefinition. Single 1..1 "target opponent" request.
    /// </summary>
    public static SpellDefinition BuildSpellDefinition(
        Func<object, object> resolver,
        IPlayerAgent? agent,
        IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Opponent()),
            },
            EffectFactory: chosen =>
            {
                var raw = resolver(chosen.Targets[0][0]);
                return new IEffect[]
                {
                    new Effect("Despise: reveal → caster picks creature or planeswalker → discard", async rc =>
                    {
                        if (raw is not Player victim) return;

                        // CR 701.16 — reveal the hand.
                        using var revealedHand = RevealHelper.RevealHand(eventBus, victim, CardName);

                        // CR 700.2 — "You choose a creature or planeswalker card."
                        var legal = victim.Zones.Hand.GetCards()
                            .Where(c => c.HasType(CardType.Creature) || c.HasType(CardType.Planeswalker))
                            .ToList();

                        // Agent pick (intent HandHate) with deterministic
                        // first-legal fallback — same posture as Duress.
                        ICard? pick = null;
                        if (legal.Count > 0)
                        {
                            // "You choose": the resolution's controller. An effect run by
                            // hand has none, and the handed agent answers either way.
                            var chooser = rc.Controller ?? victim;
                            pick = agent != null
                                ? await AgentDecisions.Of(agent)
                                    .FromHandAsync(chooser, legal, BotIntent.HandHate, handOf: victim)
                                    .ConfigureAwait(false)
                                : legal[0];
                        }

                        // CR 701.16 — "That player discards that card."
                        if (pick != null)
                        {
                            victim.Zones.Hand.RemoveCard(pick);
                            victim.Zones.Graveyard.AddCard(pick);
                            pick.SetZone(ZoneType.Graveyard);
                        }
                    }),
                };
            });
    }
}
