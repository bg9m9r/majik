using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Reflection of Kiki-Jiki — the back face of
/// Fable of the Mirror-Breaker (Kamigawa: Neon Dynasty).
///
/// Enchantment Creature — Goblin Shaman 2/2 (NOT legendary). Oracle text:
///   "{1}, {T}: Create a token that's a copy of another target
///    nonlegendary creature you control. That token has haste. Sacrifice
///    it at the beginning of the next end step."
///
/// Scryfall-confirmed: the activation cost is <c>{1}, {T}</c> — one generic
/// mana plus a tap. There is NO red pip in the activation cost.
///
/// This is the Reflection-of-Kiki-Jiki re-skin of Kiki-Jiki, Mirror
/// Breaker's printed ability — the copy mechanism is identical (CR 706.2
/// snapshot + "except it has haste" + delayed end-step removal). The only
/// printed differences are:
///   - cost <c>{1}, {T}</c> instead of bare <c>{T}</c>;
///   - the spawned token is <b>sacrificed</b> (battlefield → graveyard,
///     CR 701.16) at the next end step rather than <b>exiled</b>;
///   - the card is a nonlegendary Enchantment Creature rather than a
///     Legendary Creature.
///
/// The copy-token mechanism is reused verbatim from
/// <see cref="KikiJikiMirrorBreakerFactory"/> (same resolve-time legality
/// recheck, same lossy CR 706.2 snapshot, same Haste grant + summoning-
/// sickness clear), so the v1 gaps documented there (choose-time legality
/// filter; Layer 1 copy lossiness; Layer 6 live ability-grant replay)
/// apply here too.
///
/// ## Faces
/// The card carries an <see cref="MdfcState"/> with
/// front = "Fable of the Mirror-Breaker", back = "Reflection of
/// Kiki-Jiki", pre-flipped to the back face — Reflection of Kiki-Jiki
/// only ever exists as the transformed (back) face on the battlefield
/// (CR 712.4). <see cref="FableOfTheMirrorBreakerFactory"/>'s chapter III
/// builds this permanent when the Saga transforms.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — single-arg dispatcher path. The
///   activated ability is attached structurally; token creation falls
///   back to raw zone moves and the delayed sacrifice is NOT registered.
/// - <see cref="Create(Player, ZoneService?, TriggerManager?)"/> — fully
///   wired. Tokens publish <see cref="CardMovedEvent"/> on ETB and the
///   delayed end-step sacrifice is bus-driven via
///   <see cref="DelayedTriggeredAbility"/>.
/// </summary>
[CardName("Reflection of Kiki-Jiki")]
public static class ReflectionOfKikiJikiFactory
{
    public const string FrontName = "Fable of the Mirror-Breaker";
    public const string CardName = "Reflection of Kiki-Jiki";
    public const string PrintedManaCost = "{1}";
    public const int Power = 2;
    public const int Toughness = 2;

    /// <summary>Construct Reflection of Kiki-Jiki with no live runtime
    /// wiring. The activated ability is attached structurally for shape
    /// tests; tokens land via raw zone manipulation and the delayed
    /// end-step sacrifice is NOT registered.</summary>
    /// <para>Wired to the owner's game when the owner is seated in one
    /// (the Saga that returns transformed builds this face by name).</para>
    public static Creature Create(Player owner)
        => Create(owner, owner.Game?.Services.Zones, owner.Game?.Services.Triggers);

    /// <summary>Construct Reflection of Kiki-Jiki with optional runtime
    /// services. When <paramref name="zoneService"/> is supplied the
    /// spawned token enters via <see cref="ZoneService"/> so
    /// <see cref="CardMovedEvent"/> publishes (ETB triggers fire). When
    /// <paramref name="triggers"/> is supplied the delayed end-step
    /// sacrifice is registered as a
    /// <see cref="DelayedTriggeredAbility"/>.</summary>
    public static Creature Create(
        Player owner,
        ZoneService? zoneService,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // CR 712.4 — Reflection of Kiki-Jiki is a nonlegendary Enchantment
        // Creature — Goblin Shaman 2/2. Built as a Creature (carries P/T)
        // with the Enchantment card type added (CR 205.2a).
        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Goblin, CardSubtype.Shaman });

        card.SetOwner(owner);
        card.SetController(owner);
        card.AddCardType(CardType.Enchantment);

        // CR 712 — this face only exists as the transformed back face.
        card.MdfcState = new MdfcState(FrontName, CardName);
        if (!card.MdfcState.IsBackFace) card.MdfcState.Transform();

        AddCopyAbility(card, owner, zoneService, triggers);

        return card;
    }

    /// <summary>
    /// Attach the "{1}, {T}: create a haste token copy of another
    /// target nonlegendary creature you control; sacrifice it at the
    /// next end step" activated ability. The copy body mirrors
    /// <see cref="KikiJikiMirrorBreakerFactory"/> verbatim — the only
    /// behavioural differences vs. Kiki-Jiki are the added {1} mana
    /// cost (one generic, no red pip — Scryfall-confirmed) and the
    /// end-step removal being a <b>sacrifice</b> (battlefield →
    /// graveyard) rather than an exile.
    /// </summary>
    public static void AddCopyAbility(
        Creature card,
        Player owner,
        ZoneService? zoneService,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);

        ActivatedAbility? tapAbility = null;
        var tapEffect = new Effect(
            $"{CardName}: create a haste token copy of another target nonlegendary creature you control, sacrifice EOT",
            ctx => ResolveCopyTokenActivation(ctx, tapAbility, card, owner, ResolvingGame.Zones(ctx, zoneService), ResolvingGame.Triggers(ctx, triggers)));

        tapAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost(ManaCost.Parse(PrintedManaCost)),
                AdditionalCost.Tap(card),
            },
            effects: new IEffect[] { tapEffect },
            // Agatha's Soul Cauldron re-home soundness (CR 707.2 / 613.1f): the
            // target gather, "another"/"you control" checks, token controller,
            // and delayed-sacrifice source all read the live ResolutionContext
            // (Source / Controller / ChosenTargets), never the captured
            // Reflection. Mirrors Kiki-Jiki, Mirror Breaker.
            rebindSafe: true,
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "another target nonlegendary creature you control",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Buff),
            });

        card.AddAbility(tapAbility);
    }

    // --- Copy-token activation body (CR 706.2 / 603.7) ---------------------

    private static ValueTask ResolveCopyTokenActivation(
        ResolutionContext ctx,
        ActivatedAbility? tapAbility,
        Creature card,
        Player owner,
        ZoneService? zoneService,
        TriggerManager? triggers)
    {
        // RE-SOURCE-SAFE (agatha-kiki-jiki-token-copy-of-target-bespoke-rebind):
        // the live SOURCE (= the bearer after a RebindTo; otherwise this
        // Reflection) and CONTROLLER are read off the resolving context, so
        // Agatha's group-grant re-homes the copy onto a counter-bearer.
        var self = (ctx.Source as Permanent) ?? card;
        var controller = ctx.Controller ?? self.Controller ?? owner;

        var original = ResolveLegalTarget(ctx, tapAbility, self, controller);
        if (original == null) return ValueTask.CompletedTask;

        var token = SpawnHasteCopyToken(original, controller, zoneService);

        // CR 603.7 — delayed end-step trigger sacrifices the spawned token.
        if (triggers != null)
        {
            RegisterEndStepSacrifice(self, controller, token, zoneService, triggers);
        }

        return ValueTask.CompletedTask;
    }

    private static Creature? ResolveLegalTarget(
        ResolutionContext ctx,
        ActivatedAbility? tapAbility,
        Permanent self,
        Player controller)
    {
        // Read the chosen target off the live context (the bearer ability's
        // targets after a RebindTo); the captured `tapAbility` is the ctx-less
        // Execute() fallback only.
        var chosen = ctx.ChosenTargets.Count > 0
            ? ctx.ChosenTargets
            : (tapAbility?.ChosenTargets
                ?? (IReadOnlyList<IReadOnlyList<object>>)Array.Empty<IReadOnlyList<object>>());
        if (chosen.Count == 0 || chosen[0].Count == 0) return null;
        if (chosen[0][0] is not Creature original) return null;

        // CR 608.2b — resolve-time legality recheck (another / nonlegendary
        // / you-control / still on the battlefield), measured against the live
        // source + controller so the re-homed copy means "another than the
        // BEARER, that the BEARER's controller controls".
        if (original.Zone != ZoneType.Battlefield) return null;
        if (ReferenceEquals(original, self)) return null;                   // "another"
        if (original.HasSupertype(CardSupertype.Legendary)) return null;    // "nonlegendary"
        if (!ReferenceEquals(original.Controller, controller)) return null; // "you control"
        return original;
    }

    private static Creature SpawnHasteCopyToken(
        Creature original,
        Player controller,
        ZoneService? zoneService)
    {
        // CR 706.2 — snapshot copiable values (name, P/T, subtypes, keyword
        // names, colour). v1 lossy (see Kiki-Jiki factory).
        var keywords = new List<string>(
            original.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword));
        if (!keywords.Contains("Haste")) keywords.Add("Haste");

        var colours = CardColors.GetColors(original).ToList();

        var spec = new TokenFactory.TokenSpec(
            Name: original.Name,
            DefinedPowerToughness: original.CharacteristicPowerToughness,
            OwnModifier: original.PowerToughnessModifier,
            Power: original.BasePower,
            Toughness: original.BaseToughness,
            Subtypes: original.Subtypes.ToList(),
            Keywords: keywords,
            Colors: colours);

        var token = TokenFactory.CreateOnBattlefield(spec, controller, zoneService);

        // CR 702.10b — Haste lets the token attack immediately.
        token.HasSummoningSickness = false;
        return token;
    }

    private static void RegisterEndStepSacrifice(
        Permanent self,
        Player controller,
        Creature token,
        ZoneService? zoneService,
        TriggerManager triggers)
    {
        var resolvedAt = Majik.Core.Game.LogicalClockScope.Current.NextTimestamp();
        var sacEffect = Effect.WithContext(
            $"{CardName}: sacrifice token at next end step",
            rc => SacrificeToken(token, controller, ResolvingGame.Zones(rc, zoneService)));

        var delayed = new DelayedTriggeredAbility(
            // Anchor the delayed sacrifice to the LIVE source (= the bearer
            // after a RebindTo) rather than the captured Reflection.
            source: self,
            controller: controller,
            about: About.Objects(token),
            condition: new EventTriggerCondition<StepStartedEvent>(
                (e, _) => e.StepType == StepStateType.End && e.Timestamp > resolvedAt),
            effects: new IEffect[] { sacEffect });

        triggers.RegisterDelayed(delayed);
    }

    private static void SacrificeToken(Creature token, Player controller, ZoneService? zoneService)
    {
        if (token.Zone != ZoneType.Battlefield) return;
        if (!controller.Zones.Battlefield.GetCards().Contains(token)) return;

        if (zoneService != null)
        {
            zoneService.MoveCard(token, ZoneType.Battlefield, ZoneType.Graveyard, controller);
        }
        else
        {
            controller.Zones.Battlefield.RemoveCard(token);
            controller.Zones.Graveyard.AddCard(token);
            token.SetZone(ZoneType.Graveyard);
        }
    }
}
