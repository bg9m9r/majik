using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.Core.Decisions;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Vexing Devil (Avacyn Restored, {R}).
///
/// Creature — Devil 4/3. Oracle text (Scryfall errata, verified against the
/// task brief):
///   "When this creature enters, any opponent may have it deal 4 damage to
///    them. If a player does, sacrifice this creature."
///
/// The base shape (name, Creature, Devil subtype, {R}, 4/3) is materialised
/// from the embedded JSON definition (<c>vexing-devil.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The printed ETB triggered
/// ability is layered on top here — the JSON <c>AbilityDefinition</c>
/// schema doesn't yet express a "each opponent may → damage + sacrifice"
/// trigger (same posture as the other JSON-backed cards whose behaviour
/// outgrows the schema, e.g. <see cref="StormscaleScionFactory"/>).
///
/// ## Implemented (v1)
/// - 4/3 Creature — Devil, mana cost {R}, owner / controller stamped.
/// - <b>ETB triggered ability (CR 603.6a)</b>: <see cref="TriggeredAbility"/>
///   wired via <see cref="Triggers.OnEnterBattlefieldSelf"/>. On resolution
///   the effect walks "each opponent" (supplied by the optional
///   <c>opponentResolver</c> — the Player aggregate doesn't expose an
///   opponents list at v1, so the caller threads it through, mirroring
///   <see cref="VoldarenEpicureFactory"/> / <see cref="CreepingChillFactory"/>):
///   <list type="number">
///     <item>Each opponent is asked, in turn order, "may have it deal 4
///       damage to them" via <see cref="IPlayerAgent.ChooseYesNoAsync"/>
///       (CR 603.3c / CR 601-style "may" choice; the prompt is classified
///       <see cref="BotIntent.LoseLife"/> | <see cref="BotIntent.CostToDecline"/>
///       so the default heuristic agent declines — keeping the 4/3 alive is
///       the controller-favourable, opponent-neutral default).</item>
///     <item>If a player says yes, Vexing Devil (the source — "it deals 4
///       damage") deals 4 damage to that player via <see cref="Fx.DealDamage"/>
///       (CR 119), and then "If a player does, sacrifice this creature":
///       the Devil is sacrificed via <see cref="Fx.Sacrifice"/>
///       (CR 701.16 — battlefield → graveyard, Sacrifice reason so
///       Indestructible / regeneration gates don't apply).</item>
///   </list>
///   "If a player does" fires once — the first opponent to accept resolves
///   the damage and the sacrifice; once the Devil is sacrificed the loop
///   stops (it has already left the battlefield, and the printed clause is a
///   single sacrifice regardless of how many opponents accept). 
///
/// ## Bot intent
/// For the Devil's controller this is a "free" aggressive 4/3 that the
/// opponent can trade 4 life to remove on the spot — a classic aggro
/// tempo gamble. The opponent's prompt is downside (lose 4 life), so the
/// default agent declines and the controller keeps a 4/3 for {R}.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — shape only. The ETB trigger is attached
///   structurally but not registered with any <see cref="TriggerManager"/>,
///   and the resolve body no-ops (no opponent resolver). Suitable for
///   dispatcher / structural tests. This is the overload
///   <see cref="NamedCardFactory"/> dispatches to.
/// - <see cref="Create(Player, TriggerManager?, ZoneService?, Func{IReadOnlyList{Player}}?)"/>
///   — fully wired. The ETB trigger registers with <paramref name="triggers"/>;
///   the opponent walk uses <paramref name="opponentResolver"/>; the
///   sacrifice routes through <paramref name="zoneService"/> when supplied so
///   LTB / zone-change events fire (CR 603.6a).
///
/// ## Deferred (v1 gaps)
/// - <b>Live "each opponent" enumeration</b>: no <c>Player.Opponents</c>
///   accessor exists at v1; the resolver-injection pattern is shared with
///   <see cref="VoldarenEpicureFactory"/> / <see cref="CreepingChillFactory"/>.
///   Without a resolver the whole ETB body no-ops.
/// - <b>Damage-source tracking</b>: <see cref="Fx.DealDamage"/> doesn't
///   thread the Devil through as the damage source, matching the rest of the
///   "it deals N damage to each opponent" family (Voldaren Epicure /
///   Creeping Chill). No source-watching trigger observes the Devil yet.
/// </summary>
[CardName("Vexing Devil")]
public static class VexingDevilFactory
{
    public const string CardName = "Vexing Devil";
    public const string Slug = "vexing-devil";
    public const int Power = 4;
    public const int Toughness = 3;

    /// <summary>Damage dealt to (and life lost by) an accepting opponent.</summary>
    public const int EtbDamageAmount = 4;

    /// <summary>
    /// Construct Vexing Devil with no runtime service wiring. The card has
    /// the correct shape (name, Creature, Devil, {R}, 4/3) and the ETB
    /// trigger is attached for structural / dispatcher inspection, but the
    /// trigger is not registered with a <see cref="TriggerManager"/> and the
    /// resolve body no-ops (no opponent resolver).
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, zoneService: null);

    /// <summary>
    /// Effects-aware overload the source generator recognises and the
    /// <b>production</b> <c>GameFacade</c> routed build dispatches to (via
    /// <see cref="NamedCardFactory.Create(string, Player, Effects.ContinuousEffectsService?)"/>).
    /// Vexing Devil registers no continuous effect, but its "if a player does,
    /// sacrifice this creature" self-sacrifice (CR 701.16) must publish a
    /// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) so aristocrat
    /// sacrifice payoffs see it — so this forwards the bus from
    /// <c>effects.EventBus</c> into the ETB sac closure. Without this overload
    /// the routed build falls through to single-arg dispatch and the
    /// self-sacrifice publishes nothing (the class-(b) sac-bus pay-down).
    /// </summary>
    public static Creature Create(Player owner, Effects.ContinuousEffectsService? effects) =>
        Create(owner, triggers: null, zoneService: null, eventBus: effects?.EventBus);

    /// <summary>
    /// Construct Vexing Devil with full runtime wiring. The ETB "any opponent
    /// may have it deal 4 damage to them" reads "each opponent" from the live
    /// resolution context at resolution (<see cref="ContextOpponents"/>), so it
    /// is correct on the production routed build.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">Trigger manager for ETB registration. May be
    /// null — the trigger is attached structurally but not enrolled.</param>
    /// <param name="zoneService">Zone service the sacrifice routes through so
    /// LTB / zone-change events fire. May be null — raw-zone sacrifice path.</param>
    /// <param name="eventBus">Bus the self-sacrifice publishes
    /// <see cref="PermanentSacrificedEvent"/> on (CR 701.16a). When supplied the
    /// sac routes through <see cref="Fx.Sacrifice(ICard)"/>;
    /// null falls back to the publish-nothing path.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        ZoneService? zoneService,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Devil subtype, {R}, 4/3). The JSON carries no abilities — the ETB
        // trigger is layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // ETB trigger — CR 603.6a.
        //   "When this creature enters, any opponent may have it deal 4
        //    damage to them. If a player does, sacrifice this creature."
        // ----------------------------------------------------------------
        var etbEffect = new Effect(
            $"{CardName}: any opponent may take {EtbDamageAmount} damage; if one does, sacrifice this creature",
            async ctx =>
            {
                var eventBusInPlay = ResolvingGame.EventBus(ctx, eventBus);
                var zoneServiceInPlay = ResolvingGame.Zones(ctx, zoneService);
                // "Each opponent" is read from the LIVE resolution context —
                // NOT a captured resolver, which was null on the routed prod
                // build and made the ETB body INERT in real games (resolver-null
                // bug class; mirrors Stormbreath #2540 / Grist #2549).
                var controller = ctx.You(abilitySource);
                // "any opponent may have it deal 4 damage to them" — each
                // opponent says in APNAP order (CR 101.4), knowing what the
                // opponents before said; once one does, the others have
                // nothing left to choose. Downside for the chooser (lose 4
                // life), so the default heuristic agent declines
                // (BotIntent.LoseLife | CostToDecline). No seat → decline
                // (keep the 4/3).
                var answers = await EachPlayer.ChooseAsync<bool>(
                    ctx,
                    ContextOpponents.Of(ctx, controller),
                    (opponent, earlier) => earlier.Any(static said => said.Answer)
                        ? null
                        : new YesNo(
                            opponent,
                            new DecisionContext(
                                DecisionReason.May, $"Have {CardName} deal {EtbDamageAmount} damage to you?")
                            {
                                View = ctx.Game?.AsSeenBy(opponent),
                                Intent = BotIntent.LoseLife | BotIntent.CostToDecline,
                                SourceName = CardName,
                            })).ConfigureAwait(false);

                foreach (var (opp, accepts) in answers)
                {
                    if (!accepts) continue;

                    // CR 119 — "it deals 4 damage to them".
                    Fx.DealDamage(opp, EtbDamageAmount);

                    // "If a player does, sacrifice this creature." CR 701.16
                    // — sacrifice (battlefield → graveyard, Sacrifice reason).
                    // A single acceptance triggers a single sacrifice; once
                    // sacrificed the Devil has left the battlefield, so stop
                    // walking the remaining opponents. When a bus is supplied
                    // (the prod effects-aware build) route through Fx.Sacrifice(
                    // perm, player, bus) so a PermanentSacrificedEvent fires
                    // (CR 701.16a) crediting the controller as the sacrificing
                    // player.
                    // CR 400.7 — a Devil that has left is not sacrificed, also if it is back.
                    if (!ctx.SourceIsStillThatPermanent(abilitySource)) return;

                    if (eventBusInPlay != null)
                    {
                        await Fx.SacrificeAsync(abilitySource, ctx).ConfigureAwait(false);
                    }
                    else if (zoneServiceInPlay != null)
                    {
                        await zoneServiceInPlay.MoveCardAsync(
                            abilitySource, ZoneType.Battlefield, ZoneType.Graveyard, ctx, owner).ConfigureAwait(false);
                    }
                    else
                    {
                        await Fx.SacrificeAsync(abilitySource, ctx).ConfigureAwait(false);
                    }
                    return;
                }
            });

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        return card;
    }
}
