using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Yawgmoth's Will (Urza's Saga, {2}{B}).
///
/// Sorcery. Oracle text (current Comp Rules):
///   "Until end of turn, you may play cards from your graveyard.
///    If a card would be put into your graveyard from anywhere this turn,
///    exile it instead."
///
/// ## Implemented (v1)
/// - Sorcery shape, mana cost {2}{B}.
/// - Resolve effect (via <see cref="BuildResolveEffect"/>) does two things:
///     a) Lets the caster play every card then in their graveyard until end
///        of turn, lands included, each for its own costs
///        (<see cref="ZonePlayPermissions.CardFromGraveyardUntilEndOfTurn"/>,
///        CR 601.3 / 305.1 / 514.2). The priority offer lists them.
///     b) Registers a <see cref="YawgmothsWillGraveToExileReplacement"/>
///        on the supplied <see cref="ReplacementBus"/>, intercepting
///        every <see cref="ZoneMoveIntent"/> whose destination is
///        <see cref="ZoneType.Graveyard"/> and whose card's owner is
///        Yawgmoth's-Will's controller, rewriting the destination to
///        <see cref="ZoneType.Exile"/>. The replacement is flagged
///        <see cref="IEndOfTurnExpirable"/> so it self-removes on the
///        cleanup-step <see cref="ReplacementBus.ExpireEndOfTurn"/>
///        sweep (CR 514.2).
/// - Source-self exile: because the replacement is registered DURING the
///   sorcery's resolution, the sorcery's own routine post-resolve trip
///   from the stack to the graveyard funnels through the same
///   <see cref="ZoneMoveIntent"/> path and is exiled — matching the
///   classic Yawgmoth's-Will "exiles itself" behaviour.
///
/// ## Deferred (v1 gaps)
/// - <b>Cards entering the graveyard AFTER Yawgmoth's Will resolves</b>:
///   the replacement-effect side of the oracle ("from anywhere this turn,
///   exile it instead") catches them, so they never settle into the
///   graveyard at all. Therefore the cast-from-grave grant naturally
///   does not need to be re-stamped on each new entrant — there are no
///   new entrants. This is correct behaviour, not a gap.
/// - <b>"During each of your turns" timing</b>: Yawgmoth's Will only
///   functions on its controller's turn (oracle: "Until end of turn,
///   you may play cards from your graveyard"). Since the sorcery itself
///   can only be cast on the controller's main phase, "until end of
///   turn" already constrains the grant to the controller's turn.
/// - <b>Sorcery-speed restriction on grave-cast instants</b>: Yawgmoth's
///   Will lets you play instants from the graveyard at instant speed and
///   sorceries at sorcery speed (CR 117). The shared
///   <see cref="Majik.Core.Costs.GraveyardCastAlternativeCost"/> defers
///   timing-restriction checks to the engine's normal cast-speed
///   machinery; nothing extra is required here.
/// </summary>
[CardName("Yawgmoth's Will")]
public static class YawgmothsWillFactory
{
    public const string CardName = "Yawgmoth's Will";
    public const string PrintedManaCost = "{2}{B}";

    /// <summary>
    /// Build a Yawgmoth's Will sorcery owned by <paramref name="owner"/>.
    /// Card shape only — the resolve effect (graveyard-cast grants +
    /// grave-to-exile replacement) is built on demand via
    /// <see cref="BuildResolveEffect"/> so tests / integrations can
    /// splice it into a <see cref="Majik.Core.Game.SpellDefinition"/> or
    /// pass it directly to a <see cref="Majik.Core.Spells.Spell"/>.
    /// </summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build Yawgmoth's Will's resolve effect. Two halves:
    ///   1. <paramref name="caster"/> may play the cards in their graveyard until
    ///      end of turn.
    ///   2. Register a <see cref="YawgmothsWillGraveToExileReplacement"/>
    ///      on the supplied <paramref name="replacements"/> bus. When
    ///      null, the grave-to-exile half is skipped (suitable for the
    ///      simplest shape tests). The replacement is EOT-expirable
    ///      and will be dropped by the bus's
    ///      <see cref="ReplacementBus.ExpireEndOfTurn"/> sweep.
    /// </summary>
    public static IReadOnlyList<IEffect> BuildResolveEffect(
        Player caster, ReplacementBus? replacements = null)
    {
        ArgumentNullException.ThrowIfNull(caster);

        return new IEffect[]
        {
            Effect.WithContext("Yawgmoth's Will: grant grave-cast + grave→exile replacement until EOT.", rc =>
            {
                var replacementsInPlay = ResolvingGame.Replacements(rc, replacements);
                // -----------------------------------------------------------
                // CR 601.3 / 305.1 — "until end of turn, you may play cards
                // from your graveyard": lands are played, other cards cast
                // for their own costs. No card arrives there later this turn
                // (the replacement below), so the cards there now are all.
                // -----------------------------------------------------------
                foreach (var c in caster.Zones.Graveyard.GetCards().ToList())
                {
                    if (c is Card concrete)
                    {
                        ZonePlayPermissions.CardFromGraveyardUntilEndOfTurn(
                            concrete, caster, ResolvingGame.EventBus(rc, null));
                    }
                }
                // -----------------------------------------------------------
                // CR 614 — "If a card would be put into your graveyard from
                // anywhere this turn, exile it instead." Funnel through the
                // ReplacementBus on the ZoneMoveIntent stream. The
                // replacement is EOT-expirable; the bus's cleanup-step
                // sweep removes it automatically.
                // -----------------------------------------------------------
                if (replacementsInPlay != null)
                {
                    replacementsInPlay.Register<ZoneMoveIntent>(
                        new YawgmothsWillGraveToExileReplacement(caster));
                }
            }),
        };
    }
}

/// <summary>
/// Replacement effect: when a card owned by Yawgmoth's-Will's controller
/// would be put into a graveyard from anywhere, rewrite the destination
/// to <see cref="ZoneType.Exile"/>. EOT-expirable — the bus's cleanup-
/// step sweep drops it at the end of the turn Yawgmoth's Will resolved.
/// </summary>
public sealed class YawgmothsWillGraveToExileReplacement
    : IReplacementEffect<ZoneMoveIntent>, IEndOfTurnExpirable, IReplacementSource
{
    string? IReplacementSource.SourceName => "Yawgmoth's Will";

    private readonly Player _controller;

    public YawgmothsWillGraveToExileReplacement(Player controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    public bool OneShot => false;
    public object? Tag => this;
    public bool ExpiresAtEndOfTurn => true;

    /// <summary>The player whose cards are rewritten by this replacement.</summary>
    public Player Controller => _controller;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        if (intent.ToZone != ZoneType.Graveyard) return false;
        var cardOwner = intent.Card.Owner;
        if (cardOwner == null) return false;
        return ReferenceEquals(cardOwner, _controller);
    }

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { ToZone = ZoneType.Exile };
}
