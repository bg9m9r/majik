using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Plaguecrafter (Guilds of Ravnica, {2}{B}).
/// Creature — Human Shaman 3/2.
///
/// ## Card text (Scryfall verified)
/// "When this creature enters, each player sacrifices a creature or
///  planeswalker of their choice. Each player who can't discards a card."
///
/// ## Base shape
/// Name / Creature / Human Shaman / {2}{B} / 3/2 are materialised from the
/// embedded JSON definition (<c>plaguecrafter.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> — same JSON-backed posture as
/// <see cref="KroxaTitanFactory"/>. The ETB behaviour is layered on here
/// because the JSON ability schema doesn't yet express the edict-with-discard
/// rider.
///
/// ## Implemented (v1)
/// - <b>ETB triggered ability (CR 603.1)</b>: wired via
///   <see cref="Triggers.OnEnterBattlefieldSelf"/> — same trigger shape as
///   <see cref="RavenousChupacabraFactory"/>.
/// - <b>"Each player sacrifices a creature or planeswalker of their choice"</b>
///   (CR 701.16). Unlike <see cref="DiabolicEdictFactory"/> /
///   <see cref="SheoldredsEdictFactory"/> (which iterate "each opponent"),
///   Plaguecrafter affects EACH player — the controller included
///   (CR 109.5 / 800.4). The affected player picks the permanent "of their
///   choice": their agent drives the pick (intent
///   <see cref="BotIntent.Removal"/>), with a deterministic first-eligible
///   fallback (mirrors <see cref="SheoldredsEdictFactory"/>). Eligible
///   permanents = creatures OR planeswalkers that player controls. Sacrifice
///   bypasses Indestructible / regeneration (<see cref="Fx.Sacrifice"/>).
/// - <b>"Each player who can't discards a card"</b> (CR 701.8). A player who
///   controls neither a creature nor a planeswalker "can't" sacrifice — they
///   discard a card instead. The discarding player chooses (agent-driven,
///   deterministic first-card fallback). An empty-handed player who also
///   can't sacrifice does nothing (CR 701.8c — discard nothing if no cards).
///
/// ## Sequencing (CR 608.2 / APNAP 101.4)
/// Each player resolves their own sacrifice-or-discard as the iteration
/// reaches them. The "can't" check is evaluated per player against the board
/// state at the moment that player acts, which matches a single-instruction
/// resolution where each player makes the choice in APNAP order; no observable
/// difference arises because the sacrifices are independent across players
/// (no shared targets). The <paramref name="playerResolver"/> is expected to
/// yield players in APNAP order (CR 101.4) when supplied by the runtime.
///
/// ## Deferred (v1 gaps)
/// - <b>Sacrifice / discard prompt UI</b>: the affected player's agent
///   receives the full eligible list / hand. Surfacing the choice to the
///   portal decision panel is deferred — same queue as
///   <see cref="DiabolicEdictFactory"/> / <see cref="KroxaTitanFactory"/>.
/// </summary>
[CardName("Plaguecrafter")]
public static class PlaguecrafterFactory
{
    public const string CardName = "Plaguecrafter";
    public const string Slug = "plaguecrafter";

    /// <summary>
    /// Construct Plaguecrafter with no live wiring. The ETB trigger is
    /// attached for shape inspection (not registered with a
    /// <see cref="TriggerManager"/>); its body no-ops cleanly without a
    /// player resolver. This is the overload <see cref="NamedCardFactory"/>
    /// dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, agent: null, eventBus: null);

    /// <summary>
    /// Construct Plaguecrafter with optional runtime services. The ETB "each
    /// player sacrifices … / discards" body reads every player from the LIVE
    /// resolution context (<c>ctx.Game.AllPlayers</c>) at resolution — no
    /// captured player resolver, so it is correct on the production routed
    /// build (mirrors #2551 / Priest of Forgotten Gods #2543). With no live
    /// game context the body no-ops (shape-only paths). Each affected player's
    /// "of their choice" pick reads THAT player's agent from
    /// <see cref="AgentRegistry"/> (the optional <paramref name="agent"/>
    /// overrides it for tests).
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">TriggerManager — when supplied the ETB trigger
    /// is registered so the enter-battlefield event lands it on the stack
    /// automatically.</param>
    /// <param name="agent">Optional agent override driving each affected
    /// player's "of their choice" sacrifice / discard pick. Null reads each
    /// affected player's live agent from <see cref="AgentRegistry"/>, then
    /// falls back to a deterministic first-eligible / first-card pick.</param>
    /// <param name="eventBus">Optional event bus. When supplied, each forced
    /// sacrifice publishes a <see cref="PermanentSacrificedEvent"/> (CR 701.16a)
    /// so "whenever a/an [player] sacrifices …" aristocrat payoffs (Mayhem
    /// Devil, It That Betrays) observe it; null → the legacy publish-nothing
    /// posture.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        IPlayerAgent? agent,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Human Shaman, {2}{B}, 3/2). No abilities in the JSON — the ETB
        // behaviour is layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // ----------------------------------------------------------------
        // ETB triggered ability — CR 603.1.
        //   "When this creature enters, each player sacrifices a creature or
        //    planeswalker of their choice. Each player who can't discards a
        //    card."
        // ----------------------------------------------------------------
        var etbEffect = new Effect(
            $"{CardName}: each player sacrifices a creature or planeswalker of their choice; each who can't discards a card",
            async ctx =>
            {
                await ResolveAsync(ctx.Game?.AllPlayers, agent, ResolvingGame.EventBus(ctx, eventBus)).ConfigureAwait(false);
            });

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        return card;
    }

    // -----------------------------------------------------------------------
    // Resolution body — CR 701.16 (sacrifice) + CR 701.8 (discard rider).
    // For each player: sacrifice a creature/planeswalker of their choice; if
    // they control none ("can't"), discard a card instead.
    // -----------------------------------------------------------------------
    private static async ValueTask ResolveAsync(
        IReadOnlyList<Player>? players,
        IPlayerAgent? agentOverride,
        IEventBus? eventBus)
    {
        if (players == null) return; // shape path — no live game.

        foreach (var pl in players)
        {
            if (pl == null) continue;

            // The affected player's own agent drives "of their choice": the
            // explicit test override first, otherwise the live per-seat agent
            // registered in AgentRegistry (mirrors Priest of Forgotten Gods).
            var agent = agentOverride ?? AgentRegistry.Get(pl);

            // Eligible permanents = creatures OR planeswalkers this player
            // controls on the battlefield (CR 701.16 — "of their choice").
            // CR 701.21a — whoever owns them.
            var eligible = SacrificeChoice.Eligible(pl,
                    SacrificeChoice.IsCreatureOrPlaneswalker)
                .Cast<ICard>()
                .ToList();

            if (eligible.Count > 0)
            {
                await SacrificeOfTheirChoiceAsync(pl, eligible, agent, eventBus).ConfigureAwait(false);
            }
            else
            {
                // CR 701.8 — "Each player who can't discards a card."
                await DiscardOfTheirChoiceAsync(pl, agent).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// CR 701.16 — <paramref name="player"/> sacrifices a creature or
    /// planeswalker of their choice from <paramref name="eligible"/>. The
    /// affected player's agent drives the pick; an invalid / absent pick
    /// falls back deterministically to the first eligible permanent in
    /// battlefield order.
    /// </summary>
    private static async ValueTask SacrificeOfTheirChoiceAsync(
        Player player,
        IReadOnlyList<ICard> eligible,
        IPlayerAgent? agent,
        IEventBus? eventBus)
    {
        ICard pick;
        if (agent != null)
        {
            var chosen = await agent
                .ChooseFromBattlefieldAsync(player, eligible, BotIntent.Sacrifice)
                .ConfigureAwait(false);

            // Validate: must still be on this player's battlefield and be a
            // creature/planeswalker. Invalid → deterministic fallback.
            pick = (chosen != null
                    && chosen.Zone == ZoneType.Battlefield
                    && ReferenceEquals(chosen.Controller, player)
                    && (CurrentTypes.IsCreature(chosen)
                        || CurrentTypes.IsPlaneswalkerOnBattlefield(chosen)))
                ? chosen
                : eligible[0];
        }
        else
        {
            pick = eligible[0];
        }

        // CR 701.16 — sacrifice bypasses Indestructible / regeneration.
        // CR 701.16a — the affected player (the permanent's controller) is the
        // sacrificing player. Publish a PermanentSacrificedEvent when a bus is
        // supplied so aristocrat payoffs (Mayhem Devil, It That Betrays) fire;
        // else the bare publish-nothing overload (legacy posture).
        if (eventBus != null)
        {
            Fx.Sacrifice(pick, player, eventBus);
        }
        else
        {
            Fx.Sacrifice(pick);
        }
    }

    /// <summary>
    /// CR 701.8 — <paramref name="player"/> discards a card of their choice.
    /// An empty hand → no discard (CR 701.8c). The discarding player chooses
    /// (agent-driven, deterministic first-card fallback).
    /// </summary>
    private static async ValueTask DiscardOfTheirChoiceAsync(Player player, IPlayerAgent? agent)
    {
        var hand = player.Zones.Hand.GetCards().ToList();
        if (hand.Count == 0) return; // can't sacrifice AND can't discard.

        ICard pick;
        if (agent != null)
        {
            var chosen = await agent
                .ChooseFromHandAsync(player, hand.Cast<ICard>().ToList(), BotIntent.Discard)
                .ConfigureAwait(false);
            pick = (chosen != null && chosen.Zone == ZoneType.Hand) ? chosen : hand[0];
        }
        else
        {
            pick = hand[0];
        }

        player.Zones.Hand.RemoveCard(pick);
        player.Zones.Graveyard.AddCard(pick);
        pick.SetZone(ZoneType.Graveyard);
    }
}
