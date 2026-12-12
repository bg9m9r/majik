using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

/// <summary>What an effect on the rules asks of the live game (CR 613.11).</summary>
/// <param name="Which">The permanents it reaches; null means the one it is
/// bound to, or every permanent when it is bound to none.</param>
/// <param name="Blockers">The creatures that may still block.</param>
/// <param name="OnEnd">Removes what another registry holds for as long as the effect lasts.</param>
/// <param name="UsesSelector">Read the affected set from the static effect's definition.</param>
internal sealed record RuleBinding(
    Func<Permanent, bool>? Which = null, Func<ICard, bool>? Blockers = null, Action? OnEnd = null,
    bool UsesSelector = false);

/// <summary>
/// CR 613.11 — the effects that change the rules of the game instead of an
/// object's characteristics, as data (#5160). None is in a layer: the layers
/// skip them, and the code that asks the rules question reads them from the
/// <see cref="ContinuousEffectsService"/> that holds them and ends them.
/// </summary>
public static class RuleEffects
{
    private static readonly RuleChange CantAttack = new RuleChange.CantAttack();
    private static readonly RuleChange CantBlock = new RuleChange.CantBlock();
    private static readonly RuleChange CantBeBlocked = new RuleChange.CantBeBlocked();
    private static readonly RuleBinding SelectorBinding = new(UsesSelector: true);

    /// <summary>CR 611.3 — the selected creatures can each block additional attackers.</summary>
    public static FrameDef AdditionalBlocks(Selector affects, Quantity additional)
    {
        ArgumentNullException.ThrowIfNull(additional);
        return new BlockPermission(Definition(affects, new RuleChange.BlockCapacity(additional),
            DurationDef.WhileAbilityExists));
    }

    /// <summary>CR 611.3 — the selected creatures can each block any number of attackers.</summary>
    public static FrameDef UnlimitedBlocks(Selector affects) =>
        new BlockPermission(Definition(affects, new RuleChange.BlockCapacity(null), DurationDef.WhileAbilityExists));

    /// <summary>CR 400.7, 611.2 — this battlefield object can block additional attackers this turn.</summary>
    public static DefinedEffect AdditionalBlocksThisTurn(Permanent target, int additional) =>
        BlockPermissionThisTurn(target, Quantity.Of(additional));

    /// <summary>CR 400.7, 611.2 — this battlefield object can block any number of attackers this turn.</summary>
    public static DefinedEffect UnlimitedBlocksThisTurn(Permanent target) => BlockPermissionThisTurn(target, null);

    /// <summary>CR 509.1c — this creature blocks each attacker this turn if able.</summary>
    public static DefinedEffect BlockEachAttackerThisTurn(Permanent target) =>
        Created(new RuleChange.MustBlockEachAttacker(), target, untilEndOfTurn: true, new RuleBinding(),
            fromItself: true, whileOnBattlefield: true);

    private static DefinedEffect BlockPermissionThisTurn(Permanent target, Quantity? additional)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new DefinedEffect(
            Definition(Selector.Source, new RuleChange.BlockCapacity(additional), DurationDef.UntilEndOfTurn),
            Layer.Rules, target, whileOnBattlefield: true);
    }

    private sealed record BlockPermission(ContinuousEffectDef Definition) : FrameDef
    {
        internal override void Materialize(FrameBuildContext context) =>
            context.WhileOnBattlefield(this,
                source => [new DefinedStaticEffect(Definition, Layer.Rules, source, namesSource: false)],
                requireAbility: true);
    }

    /// <summary>"[Target] can't attack/block/be blocked", of a resolving spell or
    /// ability or of the creature's own ability; a null target means every
    /// creature. "This turn" applies to that object only (CR 611.2, 400.7).</summary>
    public static DefinedEffect Cant(
        CombatRestriction restriction, Permanent? target, bool untilEndOfTurn = true) =>
        Created(ChangeFor(restriction), target, untilEndOfTurn, new RuleBinding(),
            untilEndOfTurn ? ObjectTracking.ThisObject : ObjectTracking.None);

    /// <summary>"Creatures [that match] can't ...", re-asked at each check.</summary>
    public static DefinedEffect Cant(
        CombatRestriction restriction, Func<Permanent, bool> which, bool untilEndOfTurn = false)
    {
        ArgumentNullException.ThrowIfNull(which);
        return Created(ChangeFor(restriction), null, untilEndOfTurn, new RuleBinding(which));
    }

    /// <summary>CR 611.3 — the same restriction as a static ability of
    /// <paramref name="source"/>, while it is on the battlefield.</summary>
    public static DefinedStaticEffect StaticCant(
        Permanent source, CombatRestriction restriction, Func<Permanent, bool> which)
    {
        ArgumentNullException.ThrowIfNull(which);
        return Static(source, ChangeFor(restriction), new RuleBinding(which));
    }

    /// <summary>CR 611.3 — a static combat restriction on the objects picked from the
    /// source's current attachment, controller or conditions.</summary>
    public static DefinedStaticEffect StaticCant(Permanent source, CombatRestriction restriction, Selector which)
    {
        ValidateStaticSelector(which);
        return Static(source, ChangeFor(restriction), SelectorBinding, which);
    }

    internal static void ValidateStaticSelector(Selector which)
    {
        ArgumentNullException.ThrowIfNull(which);
        var filter = which switch
        {
            SourceSelector source => source.Filter,
            AttachedToSelector attached => attached.Filter,
            ZoneSelector { Zone: Zones.ZoneType.Battlefield } battlefield => battlefield.Filter,
            _ => null,
        };
        if (!LiveDefinition.Supports(filter))
            throw new ArgumentException("A static combat restriction requires a supported battlefield selector.", nameof(which));
    }

    /// <summary>Rule 303.4c. A static prohibition can expressly preserve existing Auras.</summary>
    public static DefinedStaticEffect CantBeEnchanted(Permanent source, Func<Permanent, bool> which, bool keepsExisting = false) =>
        Static(source, new RuleChange.CantBeEnchanted(keepsExisting), new RuleBinding(which));

    /// <summary>CR 509.1b — "<paramref name="source"/> can't be blocked except by
    /// ...". "This turn" applies to the creature as it is now (CR 611.2);
    /// without a duration it is the creature's own ability.</summary>
    public static DefinedEffect BlockableOnlyBy(
        Permanent source, Func<ICard, bool> blockers, bool untilEndOfTurn = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(blockers);
        return Created(new RuleChange.BlockableOnlyBy(), source, untilEndOfTurn, new RuleBinding(Blockers: blockers),
            untilEndOfTurn ? ObjectTracking.ThisObject : ObjectTracking.None, fromItself: true);
    }

    /// <summary>CR 602.5 — "[target]'s activated abilities can't be activated";
    /// a null target means every permanent's.</summary>
    public static DefinedEffect CantActivate(
        Permanent? target, bool excludesManaAbilities = true, bool untilEndOfTurn = false) =>
        Created(new RuleChange.CantActivate(excludesManaAbilities), target, untilEndOfTurn, new RuleBinding());

    /// <summary>CR 702.171b — <paramref name="mount"/> becomes saddled until end of turn.</summary>
    public static DefinedEffect Saddle(Permanent mount)
    {
        ArgumentNullException.ThrowIfNull(mount);
        return Created(new RuleChange.Saddled(), mount, untilEndOfTurn: true, new RuleBinding(),
            fromItself: true, whileOnBattlefield: true);
    }

    /// <summary>CR 701.19 — "players can't search libraries" unless they pay, a
    /// static ability of <paramref name="source"/>. Nothing asks it yet (#586).</summary>
    public static DefinedStaticEffect SearchNeedsPayment(Permanent source) =>
        Static(source, new RuleChange.SearchNeedsPayment(), new RuleBinding(static _ => false));

    /// <summary>CR 702.11, 514.2 — "<paramref name="players"/> gain hexproof until end
    /// of turn": the grant is the player registry's, the duration this effect's.</summary>
    public static DefinedEffect PlayersHaveHexproofThisTurn(IEnumerable<Player> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        var token = new object();
        foreach (var player in players)
        {
            if (player != null) PlayerStaticAbilities.AddHexproof(token, player);
        }
        return Lasting(() => PlayerStaticAbilities.RemoveHexproof(token), DurationDef.UntilEndOfTurn);
    }

    /// <summary>CR 702.11d, 514.2 — "<paramref name="players"/> gain hexproof from
    /// <paramref name="qualities"/> until end of turn" (Veil of Summer).</summary>
    public static DefinedEffect PlayersHaveHexproofFromThisTurn(IEnumerable<Player> players, IEnumerable<ProtectionQuality> qualities)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(qualities);
        var token = new object();
        var each = qualities.ToList();
        foreach (var player in players)
        {
            if (player is null) continue;
            foreach (var quality in each) PlayerStaticAbilities.AddHexproofFrom(token, player, quality);
        }
        return Lasting(() => PlayerStaticAbilities.RemoveHexproofFrom(token), DurationDef.UntilEndOfTurn);
    }

    /// <summary>The duration of something another registry holds:
    /// <paramref name="remove"/> runs as it ends. Give it its duration with
    /// <see cref="ContinuousEffect.UntilNextTurnOf"/>.</summary>
    public static DefinedEffect WhenItEnds(Action remove)
    {
        ArgumentNullException.ThrowIfNull(remove);
        return Lasting(remove, DurationDef.Indefinite);
    }

    internal static RuleChange ChangeFor(CombatRestriction restriction) => restriction switch
    {
        CombatRestriction.CannotAttack => CantAttack,
        CombatRestriction.CannotBlock => CantBlock,
        CombatRestriction.CannotBeBlocked => CantBeBlocked,
        _ => throw new ArgumentOutOfRangeException(nameof(restriction), restriction, null),
    };

    /// <summary>CR 502.3: the permanent does not untap during its controller's untap step.</summary>
    public static DefinedEffect PreventUntapWhile(Permanent target, ICard? source, Player you,
        DurationDef.Conditional condition) =>
        new(Definition(Selector.Source, new RuleChange.CantUntapDuringStep(), condition), Layer.Rules,
            target, you, durationSource: source) { Rule = new RuleBinding() };

    private static DefinedEffect Lasting(Action remove, DurationDef duration) =>
        new(Definition(Selector.Permanents(), new RuleChange.Lasting(), duration), Layer.Rules, anchor: null)
        {
            Rule = new RuleBinding(static _ => false, OnEnd: remove),
        };

    private static DefinedEffect Created(
        RuleChange change, Permanent? anchor, bool untilEndOfTurn, RuleBinding binding,
        ObjectTracking tracking = ObjectTracking.ThisObject, bool fromItself = false, bool whileOnBattlefield = false) =>
        new(Definition(anchor is null ? Selector.Permanents() : Selector.Source, change,
                untilEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite),
            Layer.Rules, anchor, fromItself: fromItself, whileOnBattlefield: whileOnBattlefield, tracking: tracking)
        {
            Rule = binding,
        };

    private static DefinedStaticEffect Static(Permanent source, RuleChange change, RuleBinding binding, Selector? selector = null) =>
        new(Definition(selector ?? Selector.Source, change, DurationDef.WhileAbilityExists), Layer.Rules, source, namesSource: false)
        {
            Rule = binding,
        };

    private static ContinuousEffectDef Definition(Selector affects, RuleChange change, DurationDef duration) =>
        new(affects, [new LayerPart.Rule(change)], duration);
}
