using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates.Templates.Bespoke;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Psychotic Episode (Shadowmoor, {1}{B}{B}).
///
/// Sorcery. Oracle text (verified against Scryfall):
///   "Target player reveals their hand and the top card of their library. You
///    choose a card revealed this way. That player puts the chosen card on the
///    bottom of their library."
///   "Madness {1}{B}"
///
/// ## Shape — reveal hand + top-of-library, the OPPONENT chooses, bottom the pick
///
/// A <see cref="DespiseFactory"/>-style reveal-and-choose, but with three twists
/// that no existing primitive composed:
///
/// <list type="number">
///   <item><b>Target is a PLAYER</b> (CR 115 — "target player", not "target
///   opponent"). It can be any player, including the caster — though in
///   practice it's pointed at an opponent.</item>
///   <item><b>Reveal pile = hand + the top card of the target's library</b>
///   (CR 701.16). Both zones become public and BOTH are eligible picks; the
///   pick can be ANY card (no type filter).</item>
///   <item><b>The CHOOSER is the spell's controller</b> — i.e. the TARGET
///   player's opponent (CR 608.2g — "you" on a spell is its controller). This
///   is the cross-player choice the deferral called out: we resolve the pick
///   through the CONTROLLER's agent (<see cref="IPlayerAgent.ChooseFromHandAsync"/>,
///   reused as a general "pick one from a candidate list" prompt over the
///   combined reveal pile), not the target player's. The chosen card then
///   moves to the BOTTOM of the target player's library
///   (<see cref="IZone.AddCard"/> appends = bottom; CR 701.21).</item>
/// </list>
///
/// Reuses <see cref="RevealHelper.RevealHand"/> for the hand reveal +
/// <see cref="CardRevealedEvent"/> for the top-of-library reveal, then a single
/// agent pick over hand ∪ {top} and a hand-or-library → library-bottom move.
///
/// Madness {1}{B} is intrinsic via
/// <see cref="Majik.Core.Keywords.MadnessCatalog"/> (the discard funnel routes
/// the card to exile + offers the madness cast) — no per-card wiring needed.
///
/// ## Prod resolution path
///
/// As with the rest of the Duress family, the LIVE cast resolves this card
/// through the matching oracle-text template
/// (<see cref="RevealHandTopBottomChosenTemplate"/>), reached by
/// <c>OracleSpellBinder</c> at cast time. This factory supplies the card's
/// IDENTITY (so <c>IsImplemented</c> flips on) and a full-fidelity,
/// agent-driven <see cref="BuildSpellDefinition"/> used by unit tests.
/// </summary>
[CardName("Psychotic Episode")]
public static class PsychoticEpisodeFactory
{
    public const string CardName = "Psychotic Episode";
    public const string PrintedManaCost = "{1}{B}{B}";

    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the reveal-hand-and-top → CONTROLLER picks → bottom-of-library
    /// <see cref="SpellDefinition"/>. Single 1..1 "target player" request.
    /// </summary>
    /// <param name="resolver">Target resolver (chosen target → live game
    /// object).</param>
    /// <param name="chooserAgent">The CONTROLLER's agent — the player who makes
    /// the choice (the target player's opponent, per CR 608.2g). When null the
    /// pick falls back deterministically to the first revealed card (hand-order,
    /// then the library top).</param>
    /// <param name="eventBus">Optional event bus for the hand +
    /// top-of-library <see cref="CardRevealedEvent"/>s. No-op when null.</param>
    public static SpellDefinition BuildSpellDefinition(
        Func<object, object> resolver,
        IPlayerAgent? chooserAgent,
        IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Player()),
            },
            EffectFactory: chosen =>
            {
                var raw = resolver(chosen.Targets[0][0]);
                return new IEffect[]
                {
                    new Effect(
                        "Psychotic Episode: reveal hand + top of library → controller picks → bottom of library",
                        ctx => ResolveAsync(raw, chooserAgent is { } supplied && ctx.Agent is null ? ctx with { Agent = supplied } : ctx, null, eventBus)),
                };
            });
    }

    /// <summary>
    /// Shared resolution body (used by both the factory
    /// <see cref="BuildSpellDefinition"/> and the prod
    /// <see cref="RevealHandTopBottomChosenTemplate"/>). The
    /// chooser is the SPELL CONTROLLER (<see cref="ResolutionContext.Controller"/>):
    /// the cross-player choice over the target player's revealed cards, asked
    /// of the controller's seat (#3795).
    /// </summary>
    internal static ValueTask ResolveAsync(object? target, ResolutionContext ctx, Player? chooser, IEventBus? eventBus) =>
        RevealHandTopBottomChosenTemplate.ResolveAsync(target, ctx, chooser, eventBus, CardName);
}
