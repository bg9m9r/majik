using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Esika's Chariot (Kaldheim, {3}{G}).
///
/// Legendary Artifact — Vehicle 4/4. Oracle text:
///   "When Esika's Chariot enters, create two 2/2 green Cat creature tokens."
///   "Whenever Esika's Chariot attacks, create a token that's a copy of
///    target token you control."
///   "Crew 4."
///
/// ## Implemented (v1)
/// - An artifact that is not a creature until crewed (CR 301.7); its printed
///   4/4 applies while it is one.
///   Legendary supertype + Vehicle subtype attached.
/// - <b>ETB trigger</b> (CR 603.1 / 603.6a): "When Esika's Chariot enters,
///   create two 2/2 green Cat creature tokens." Wired via
///   <see cref="Triggers.OnEnterBattlefieldSelf"/>. Each token is built via
///   <see cref="TokenFactory.CreateOnBattlefield"/> with <see cref="CardSubtype.Cat"/>
///   and routes through <see cref="ZoneService"/> when supplied so
///   <see cref="CardMovedEvent"/> fires for downstream ETB listeners.
/// - <b>Attack trigger</b> (CR 508.1f / 706 — copy effects):
///   "Whenever Esika's Chariot attacks, create a token that's a copy of
///    target token you control." Wired via <see cref="Triggers.OnAttackSelf"/>.
///   The token copies the chosen permanent through the shared token factory.
/// - <b>Crew 4</b> (CR 702.122): <see cref="CrewCost"/>, paid through the
///   activated ability <see cref="Majik.Core.Keywords.CrewAndSaddle"/> adds
///   from the printed keyword line (<c>KeywordBinder</c>).
///
/// ## Targeting (CR 115.1)
/// - <b>"copy of TARGET token you control"</b>: the attack trigger declares
///   a 1..1 <see cref="Majik.Core.Players.Agents.TargetRequest"/> with a live
///   target filter scoping to the controller's token permanents, so the
///   choice routes through the shared prod targeting seam
///   (<see cref="TriggerManager.PutPendingTriggersOnStackAsync"/> →
///   <see cref="Majik.Core.Targeting.TargetCollection.CollectAsync"/> →
///   <c>agent.ChooseTargetsAsync</c>). The ACTIVATING PLAYER picks the copy
///   target; resolution re-checks legality (CR 608.2b) and falls back to the
///   deterministic-first picker only when no agent recorded a choice
///   (shape/dispatcher tests).
///
/// </summary>
[CardName("Esika's Chariot")]
public static class EsikasChariotFactory
{
    public const string CardName = "Esika's Chariot";
    public const string PrintedManaCost = "{3}{G}";
    public const int CrewCost = 4;
    public const int VehiclePower = 4;
    public const int VehicleToughness = 4;

    /// <summary>
    /// Construct Esika's Chariot with no live ZoneService / TriggerManager
    /// wiring. ETB + attack triggers are attached for shape inspection;
    /// tests fire them by invoking the effects directly. Token-copy
    /// targeting falls back to a deterministic first-token-creature pick
    /// scoped to the chariot's controller. Suitable for dispatcher / shape
    /// tests.
    /// </summary>
    public static Artifact Create(Player owner) =>
        Create(owner, zoneService: null, eventBus: null, triggers: null, copyTargetPicker: null);

    /// <summary>
    /// Construct Esika's Chariot with optional runtime services. When
    /// <paramref name="zoneService"/> is supplied, spawned tokens route
    /// through <see cref="TokenFactory.CreateOnBattlefield"/> using the
    /// service so each token publishes <see cref="CardMovedEvent"/> on
    /// battlefield entry (downstream ETB listeners — Soul Warden, etc. —
    /// fire). When <paramref name="triggers"/> is supplied, both ETB and
    /// attack triggers are registered for bus-driven firing. When
    /// <paramref name="copyTargetPicker"/> is supplied, it is invoked at
    /// attack-trigger resolution to choose which token-creature the
    /// chariot's controller controls becomes the copy target.
    /// </summary>
    public static Artifact Create(
        Player owner,
        ZoneService? zoneService,
        IEventBus? eventBus,
        TriggerManager? triggers,
        Func<Player, Permanent?>? copyTargetPicker)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // CR 301.7 — a Vehicle is an artifact, not a creature. Its printed power
        // and toughness apply while something makes it one (crew, CR 702.122a).
        var card = new Artifact(
            name: CardName,
            manaCost: PrintedManaCost,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Vehicle });
        Permanent abilitySource = card;
        card.SetPrintedPowerToughness(VehiclePower, VehicleToughness);

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // ETB trigger — CR 603.1.
        //   "When Esika's Chariot enters, create two 2/2 green Cat creature
        //    tokens."
        // ----------------------------------------------------------------
        var etbEffect = Effect.WithContext(
            $"{CardName}: create two 2/2 Cat creature tokens",
            rc => CreateTwoCatTokens(rc.You(abilitySource), ResolvingGame.Zones(rc, zoneService)));

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        // ----------------------------------------------------------------
        // Attack trigger — CR 508.1f / 706 (copy effects).
        //   "Whenever Esika's Chariot attacks, create a token that's a
        //    copy of target token you control."
        //
        // CR 115.1 — "target token you control" is a true TARGET. Declaring
        // a 1..1 <see cref="TargetRequest"/> (with a live target filter
        // enumerating the controller's token creatures) routes the choice
        // through the shared prod targeting seam
        // (TriggerManager.PutPendingTriggersOnStackAsync →
        // TargetCollection.CollectAsync → agent.ChooseTargetsAsync), so the
        // ACTIVATING PLAYER picks the copy target instead of the engine
        // auto-picking the first token. Resolution re-checks legality and
        // falls back to the deterministic-first picker only when no agent
        // recorded a choice (CR 608.2b) — preserving shape/dispatcher tests.
        // ----------------------------------------------------------------
        TriggeredAbility? attackTrigger = null;

        var attackEffect = new Effect(
            $"{CardName}: create a token that's a copy of target token you control",
            async ctx => await CreateCopyOfTargetToken(
                controller: ctx.You(abilitySource),
                trigger: attackTrigger,
                picker: copyTargetPicker,
                zones: ResolvingGame.Zones(ctx, zoneService), ctx: ctx).ConfigureAwait(false));

        var copyTargetRequest = TargetRequest.For(TargetSpec.Target("target token you control"));

        attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { attackEffect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[] { copyTargetRequest });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        return card;
    }

    /// <summary>
    /// CR 603.1 ETB effect — create two 2/2 green Cat creature tokens under
    /// <paramref name="controller"/>'s control. CR 105 / CR 111.4 — green is
    /// stamped on each token via <see cref="TokenFactory.TokenSpec.Colors"/>.
    /// </summary>
    private static IReadOnlyList<Creature> CreateTwoCatTokens(
        Player controller, ZoneService? zones)
    {
        var spec = new TokenFactory.TokenSpec(
            Name: "Cat",
            Power: 2,
            Toughness: 2,
            Subtypes: new[] { CardSubtype.Cat },
            Colors: new[] { Majik.Core.ValueObjects.ManaColor.Green });

        var first = TokenFactory.CreateOnBattlefield(spec, controller, zones);
        var second = TokenFactory.CreateOnBattlefield(spec, controller, zones);
        return new[] { first, second };
    }

    /// <summary>
    /// CR 508.1f attack-trigger effect — create a token that's a copy of
    /// the chosen token <paramref name="controller"/> controls.
    ///
    /// <para>
    /// Target resolution order (CR 608.2b — re-check legality at resolution):
    /// </para>
    /// <list type="number">
    ///   <item><description>The agent-chosen target recorded on
    ///   <paramref name="trigger"/> (<see cref="TriggeredAbility.ChosenTargets"/>),
    ///   stamped by the prod TriggerManager seam after prompting the
    ///   activating player — the real "target token you control" choice.</description></item>
    ///   <item><description>The explicit <paramref name="picker"/> closure
    ///   (used by shape/dispatcher tests that call <c>effect.Execute()</c>
    ///   directly without an agent loop).</description></item>
    ///   <item><description>The deterministic-first token fallback
    ///   (no agent, no picker — keeps the single-arg dispatcher path
    ///   behaviour-preserving).</description></item>
    /// </list>
    ///
    /// V1 copies are lossy snapshots (CR 706.2 copiable values approximated
    /// to name + base P/T + subtypes + keyword names), mirroring
    /// <see cref="Majik.Core.Effects.CopyEffects"/>.
    ///
    /// <para><c>internal</c> so other "copy of target token you control"
    /// factories reuse the identical mechanic verbatim — e.g.
    /// <see cref="CaretakersTalentFactory"/>'s becomes-level-2 trigger.</para>
    /// </summary>
    internal static async ValueTask<Permanent?> CreateCopyOfTargetToken(
        Player controller,
        TriggeredAbility? trigger,
        Func<Player, Permanent?>? picker,
        ZoneService? zones, ResolutionContext ctx)
    {
        var target = trigger?.ChosenTargets.FirstOrDefault() is { Count: > 0 } chosen
            ? chosen[0] as Permanent
            : picker?.Invoke(controller) ?? controller.Zones.Battlefield.CardsView.OfType<Permanent>().FirstOrDefault(p => p.IsToken);
        if (target is not { IsToken: true, Zone: ZoneType.Battlefield } || target.Controller != controller) return null;

        // CR 707.2 — a token with every copiable value of the target token.
        return (await TokenFactory.CreateCopiesAsync(target, controller, ctx, zones: zones).ConfigureAwait(false)).FirstOrDefault();
    }
}
