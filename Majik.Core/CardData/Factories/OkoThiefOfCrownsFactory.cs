using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Oko, Thief of Crowns (Throne of Eldraine, {1}{G}{U}).
///
/// Legendary Planeswalker — Oko, starting loyalty 4.
/// Oracle text (Scryfall, verified):
///   "+2: Create a Food token.
///    +1: Target artifact or creature loses all abilities and becomes a green
///         Elk creature with base power and toughness 3/3.
///    -5: Exchange control of target artifact or creature you control and
///         target creature an opponent controls with power 3 or less. Then
///         those creatures' controllers each remove all counters from the
///         creature they control."
///
/// ## Implemented (v1)
/// - Legendary Planeswalker with loyalty 4, Oko subtype, mana cost {1}{G}{U}.
/// - <b>+2</b>: spawns a Food token via <see cref="TokenFactory.CreateFood"/>
///   on the controller's battlefield. Same token shape used by the
///   <see cref="Majik.Core.CardData.SpellTemplates.Templates.Tokens.CreateFoodTokensTemplate"/>
///   pipeline — {2}, {T}, Sacrifice: gain 3 life (CR 111.10).
/// - <b>+1</b>: deterministic auto-pick — first artifact OR creature on the
///   battlefield via <paramref name="battlefieldResolver"/>. Registers three
///   continuous effects on <paramref name="effects"/>:
///   <list type="bullet">
///     <item>A Layer 4 <see cref="OkoBecomesElkTypeEffect"/> that adds
///           <see cref="CardType.Creature"/> + sets subtype to
///           <see cref="CardSubtype.Elk"/> (printed subtypes within the
///           creature-subtype category are dropped per CR 613.1d, mirroring
///           <see cref="TypeEffects.SetLandTypes"/> on creature subtypes).</item>
///     <item>A Layer 6 <see cref="LoseAllAbilitiesEffect"/> scoped to the
///           target — strips all keyword abilities (CR 613.6). Non-keyword
///           abilities on the underlying card are NOT removed in v1; the
///           engine's only in-characteristics ability surface is
///           <c>chars.Keywords</c>. The structural strip is registered for
///           layer-correctness regardless.</item>
///     <item>A Layer 7b <see cref="Majik.Core.Effects.PtEffects.BecomesPt"/> (or the
///           <see cref="KarnAnimatedShimPTEffect"/> shim when the target is
///           not a <see cref="Creature"/> C# instance) carrying 3/3.</item>
///   </list>
///   Effects do not auto-expire — Oko's +1 is "for as long as Oko is on the
///   battlefield" (no duration printed). The effects' <c>IsActive()</c>
///   gating on the target's battlefield zone naturally lifts the rider when
///   the affected permanent leaves.
/// - <b>-5</b>: exchange control (CR 701.12) of the two targets chosen as the
///   ability is activated: an artifact or creature Oko's controller controls,
///   and a creature with power 3 or less of any opponent (CR 602.2b). The two
///   control effects end like any other (CR 800.4a).
///
/// ## Deferred (v1 gaps)
/// - <b>Colour-set to green</b>: no <c>ColorEffects.SetColors</c> exists in the
///   engine yet — Layer 5 colour-changing is absent. The +1 stamps Elk +
///   Creature + 3/3 but the target's printed colours pass through
///   unchanged. Documented gap; same shape as the
///   <see cref="TypeEffects.AddType"/> "stamp Creature without
///   colour" v1 simplification.
/// - <b>+1 target</b>: the +1 declares no target (#4797), so the card is
///   refused (<see cref="UnimplementedCards"/>).
/// </summary>
[CardName("Oko, Thief of Crowns")]
public static class OkoThiefOfCrownsFactory
{
    public const string CardName = "Oko, Thief of Crowns";
    public const string Cost = "{1}{G}{U}";

    /// <summary>
    /// Construct an Oko with no live continuous-effects service or board
    /// resolvers. The +2 still spawns a Food token (the
    /// <see cref="TokenFactory"/> uses the controller's zones directly).
    /// The +1 and -5 ability bodies are attached so loyalty changes still
    /// apply (CR 606.3); their effect bodies are gated on the resolvers /
    /// services being non-null, so they no-op here.
    /// </summary>
    public static Planeswalker Create(Player owner) =>
        Create(owner, effects: null, battlefieldResolver: null);

    /// <summary>
    /// Construct a fully-wired Oko.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="effects">Continuous-effects service for the +1's Layer
    /// 4 / 6 / 7b registration. May be null — the +1 still picks a target
    /// and the loyalty change applies, but no continuous effect is
    /// registered.</param>
    /// <param name="battlefieldResolver">Returns the live battlefield
    /// snapshot at activation time. Used by the +1 (to find a valid target)
    /// and indirectly by the -5 via <paramref name="allPlayersResolver"/>.
    /// May be null — the +1 no-ops (legal — target picker).</param>
    /// <remarks>The -5 exchange reads the player list off the live resolution
    /// context (<c>rc.Game.AllPlayers</c>) at resolution — no captured resolver
    /// needed. On the shape-only path (no live game) the -5 no-ops while
    /// loyalty still decrements per CR 606.3.</remarks>
    public static Planeswalker Create(
        Player owner,
        ContinuousEffectsService? effects,
        Func<IReadOnlyList<Permanent>>? battlefieldResolver)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var oko = new Planeswalker(
            name: CardName,
            manaCost: Cost,
            startingLoyalty: 4,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Oko });

        oko.SetOwner(owner);
        oko.SetController(owner);

        // -- +2: Create a Food token. ---------------------------------------
        oko.AddAbility(new LoyaltyAbility(oko, +2, () =>
        {
            // CR 111.10 — Food token (colourless artifact with the printed
            // gain-3-life activated ability). TokenFactory.CreateFood
            // handles ETB zone routing. Use the current controller (falling
            // back to owner if controller has been cleared post-LTB).
            var controller = oko.Controller ?? owner;
            TokenFactory.CreateFood(controller);
        }));

        // -- +1: Target artifact/creature loses abilities + becomes 3/3 Elk
        oko.AddAbility(new LoyaltyAbility(oko, +1, ctx =>
        {
            var effectsInPlay = ResolvingGame.Effects(ctx, effects);
            var target = PickElkTarget(battlefieldResolver);
            if (target == null) return; // no resolver / no valid pick — no-op
            if (effectsInPlay == null) return; // shape-only path

            // Layer 4 — add Creature type + set creature subtype to Elk.
            effectsInPlay.Register(new OkoBecomesElkTypeEffect(source: oko, target: target));

            // Layer 6 — strip all abilities (CR 613.6). Scoped to the
            // single target. Pool is supplied as a single-element list
            // for predicate matching; the underlying effect filters by
            // battlefield zone + predicate.
            if (target is Creature targetCreature)
            {
                effectsInPlay.Register(new LoseAllAbilitiesEffect(
                    source: oko,
                    pool: new[] { targetCreature },
                    predicate: c => ReferenceEquals(c, targetCreature)));

                // Layer 7b — set base P/T to 3/3.
                effectsInPlay.Register(PtEffects.BecomesPt(targetCreature, 3, 3));
            }
            else
            {
                // Non-creature target (e.g. an artifact). The Layer 6
                // strip's pool only accepts Creature; the layer system
                // already gates ability-strip on creature characteristics.
                // We still register the Layer 7b shim so future Compute
                // upgrades (Permanent-to-Creature row promotion under
                // Layer 4) can surface the 3/3.
                effectsInPlay.Register(new KarnAnimatedShimPTEffect(target, 3, 3));
            }
        }));

        // -- -5: Exchange control of target artifact or creature you control
        //        and target creature an opponent controls with power 3 or
        //        less. ---------------------------------------------------
        // CR 602.2b / 115.1 — both targets are chosen as the ability is
        // activated, the second from every opponent's creatures, and
        // rechecked as it resolves (CR 608.2b).
        oko.AddAbility(new LoyaltyAbility(oko, -5, new[]
        {
            new Effect(
                $"{CardName}: -5 — exchange control of target artifact or creature you control and target creature an opponent controls.",
                rc =>
                {
                    // CR 701.12a — with either target gone or illegal, no part
                    // of the exchange happens.
                    var mine = Chosen(rc, 0);
                    var theirs = Chosen(rc, 1);
                    if (mine?.Controller is not { } myController || theirs?.Controller is not { } theirController)
                        return ValueTask.CompletedTask;

                    // CR 701.12b — two control effects with no duration, which
                    // end like any other (CR 800.4a).
                    var effectsInPlay = ResolvingGame.Effects(rc, effects);
                    if (effectsInPlay == null) return ValueTask.CompletedTask; // shape-only path

                    effectsInPlay.Register(new ControlChangeEffect(mine, theirController));
                    effectsInPlay.Register(new ControlChangeEffect(theirs, myController));
                    return ValueTask.CompletedTask;
                }),
        },
        targetRequests: new[]
        {
            TargetRequest.For(TargetSpec.Target("target artifact or creature you control")),
            TargetRequest.For(TargetSpec.Target("target creature an opponent controls with power 3 or less")),
        }));

        static Permanent? Chosen(ResolutionContext rc, int slot) =>
            rc.ChosenTargets.Count > slot && rc.ChosenTargets[slot].Count > 0
                ? rc.ChosenTargets[slot][0] as Permanent
                : null;

        return oko;
    }

    /// <summary>
    /// Deterministic v1 target picker for the +1 ability: first
    /// artifact-or-creature permanent on the supplied battlefield
    /// snapshot. Matches the same shape as
    /// <see cref="KarnTheGreatCreatorFactory"/>'s +1 picker.
    /// </summary>
    private static Permanent? PickElkTarget(
        Func<IReadOnlyList<Permanent>>? resolver)
    {
        if (resolver == null) return null;
        var board = resolver.Invoke();
        if (board == null) return null;
        foreach (var perm in board)
        {
            // CR 109.1 — "artifact or creature".
            if (perm.HasType(CardType.Artifact) || perm.HasType(CardType.Creature))
            {
                return perm;
            }
        }
        return null;
    }
}

/// <summary>
/// Layer 4 type/subtype effect for Oko's +1 — "becomes a green Elk creature".
/// Adds <see cref="CardType.Creature"/> and rewrites the target's creature-
/// subtype set to <c>{ Elk }</c>. Operates at the
/// <see cref="PermanentCharacteristics"/> level so non-Creature artifact
/// targets also see the type-add (mirroring
/// <see cref="TypeEffects.AddType"/>); when the target is a Creature
/// the same effect overrides subtypes on the
/// <see cref="CreatureCharacteristics"/> row.
///
/// Colour-set to green is NOT modelled in v1 — no Layer 5 colour-changing
/// primitive exists yet (see <see cref="OkoThiefOfCrownsFactory"/> xmldoc).
/// </summary>
public sealed class OkoBecomesElkTypeEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly Permanent _source;

    /// <param name="source">Oko himself — the planeswalker generating the
    /// continuous effect. CR 613.1g; the layer service uses Source to
    /// suppress effects whose source has had its abilities stripped (CR
    /// 613.8). Sourcing on the target rather than Oko would let a same-
    /// turn Humility / Dress Down on the now-Elk creature silently kill
    /// Oko's own +1 rider via the Layer 6 dependency filter — Oko keeps
    /// his abilities, so anchoring Source on the planeswalker is the
    /// correct attribution.</param>
    public OkoBecomesElkTypeEffect(Permanent source, Permanent target)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
    }

    public Permanent Target => _target;

    public override Layer Layer => Layer.Type;
    public override Permanent? Source => _source;
    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield
        && _source.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);
    public override bool AppliesTo(Permanent permanent) =>
        ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        // Creature row — set creature subtype to Elk (replace any
        // existing creature subtypes; CR 613.1d "becomes a green Elk
        // creature" overwrites the subtype slot rather than appending).
        // Non-creature subtypes (Land subtypes, Artifact subtypes like
        // Equipment) are untouched — Oko's +1 strips creature identity,
        // not all subtyping.
        chars.Subtypes.RemoveWhere(IsCreatureSubtype);
        chars.Subtypes.Add(CardSubtype.Elk);
        // Also stamp Creature on the type set so a Compute pass over the
        // creature row continues to report Creature.
        if (!chars.Types.Contains(CardType.Creature))
        {
            chars.Types.Add(CardType.Creature);
        }
    }

    public override void Apply(PermanentCharacteristics chars)
    {
        // Permanent row (non-creature target) — stamp Creature type so the
        // layer system would, in a future Compute-promotion world, route
        // the permanent through the Creature pipeline. Subtype rewrite
        // happens on the Creature row (Apply(CreatureCharacteristics));
        // for non-Creature permanents we still drop the Elk marker on the
        // subtypes set so consumers reading Subtypes-only see the rider.
        if (!chars.Types.Contains(CardType.Creature))
        {
            chars.Types.Add(CardType.Creature);
        }
        chars.Subtypes.RemoveWhere(IsCreatureSubtype);
        chars.Subtypes.Add(CardSubtype.Elk);
    }

    // Creature types only; the category comes from CreatureTypes, the one classification.
    private static bool IsCreatureSubtype(CardSubtype st) => CreatureTypes.IsCreatureType(st);
}
