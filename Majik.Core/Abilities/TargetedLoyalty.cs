using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Targeting;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// #3919 — one kind of target a loyalty ability names (CR 115.1). It builds
/// the <see cref="TargetRequest"/> the activation asks for (CR 606.3, 602.2b:
/// targets are chosen as the ability is activated) and re-checks a chosen
/// target as the ability resolves (CR 608.2b).
/// </summary>
/// <param name="Description">The printed target phrase, shown in the prompt.</param>
/// <param name="Min">0 for "up to N".</param>
/// <param name="Max">How many targets the phrase names.</param>
/// <param name="Intent">The bot's reading of the effect.</param>
/// <param name="IsLegal">Whether an object is a legal target for the
/// ability's controller: its type and zone.</param>
/// <param name="Universe">The objects to filter (default: every permanent
/// on the battlefield).</param>
public sealed record LoyaltyTarget(
    string Description,
    int Min,
    int Max,
    BotIntent Intent,
    Func<object, Player, bool> IsLegal,
    Func<GameContext, IEnumerable<object>>? Universe = null)
{
    private static IEnumerable<object> Battlefield(GameContext ctx) =>
        ctx.AllPlayers.SelectMany(p => p.Zones.Battlefield.GetCards()).Cast<object>();

    private static bool OnBattlefield(object o, Func<Permanent, bool> filter) =>
        o is Permanent p && p.Zone == ZoneType.Battlefield && filter(p);

    private static bool IsCreature(Permanent p) => CurrentTypes.HasType(p, CardType.Creature);

    /// <summary>The request the activation asks for (CR 602.2b).</summary>
    public TargetRequest ToRequest() => TargetRequest.For(
        TargetSpec.Matching(
            Description,
            this,
            static (view, target) => (target.Universe ?? Battlefield)(view.AsViewer)
                .Where(o => target.IsLegal(o, view.Viewer)).Distinct().ToList(),
            Min,
            Max),
        Intent);

    /// <summary>"[up to one] target creature".</summary>
    public static LoyaltyTarget Creature(string description, BotIntent intent, bool upToOne = false) =>
        new(description, upToOne ? 0 : 1, 1, intent, (o, _) => OnBattlefield(o, IsCreature));

    /// <summary>"target creature you control".</summary>
    public static LoyaltyTarget CreatureYouControl(string description, BotIntent intent) =>
        new(description, 1, 1, intent, (o, you) => OnBattlefield(o, p => IsCreature(p) && ReferenceEquals(p.Controller, you)));

    /// <summary>"target tapped creature".</summary>
    public static LoyaltyTarget TappedCreature(string description, BotIntent intent) =>
        new(description, 1, 1, intent, (o, _) => OnBattlefield(o, p => IsCreature(p) && p.IsTapped));

    /// <summary>"target permanent" narrowed by <paramref name="filter"/>.</summary>
    public static LoyaltyTarget Permanent(string description, BotIntent intent, Func<Permanent, Player, bool> filter, bool upToOne = false) =>
        new(description, upToOne ? 0 : 1, 1, intent, (o, you) => o is Permanent p && p.Zone == ZoneType.Battlefield && filter(p, you));

    /// <summary>"target player".</summary>
    public static LoyaltyTarget Player(string description, BotIntent intent) =>
        new(description, 1, 1, intent, (o, _) => o is Player p && !p.HasLost,
            ctx => ctx.AllPlayers.Cast<object>());

    /// <summary>"any target": a creature, a player, a planeswalker or a
    /// battle (CR 115.4).</summary>
    public static LoyaltyTarget AnyTarget(string description) =>
        new(description, 1, 1, BotIntent.Burn,
            (o, _) => o is Player { HasLost: false }
                || OnBattlefield(o, p => CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Planeswalker)),
            ctx => ctx.AllPlayers.Cast<object>().Concat(Battlefield(ctx)));

    /// <summary>"up to one target [card] from your graveyard".</summary>
    public static LoyaltyTarget CardInYourGraveyard(string description, BotIntent intent, Func<ICard, bool> filter) =>
        new(description, 0, 1, intent,
            (o, you) => o is ICard c && c.Zone == ZoneType.Graveyard && ReferenceEquals(c.Owner, you) && filter(c),
            ctx => ctx.Self.Zones.Graveyard.GetCards().Cast<object>());
}

/// <summary>
/// #3919 — the shared builder for a loyalty ability with targets. The
/// ability declares its <see cref="TargetRequest"/>, so the activating
/// player is asked (CR 606.3, 602.2b); its effect reads the chosen targets
/// from the <see cref="ResolutionContext"/>, keeping those still legal
/// (CR 608.2b). If the ability has a required target and none is still
/// legal, it does nothing (CR 608.2b). A direct activation outside a game
/// (no chosen-target slot) falls back to the factory's legacy resolver.
/// </summary>
public static class TargetedLoyalty
{
    /// <summary>A loyalty ability with one target phrase.</summary>
    public static LoyaltyAbility Create(
        Permanent source,
        int loyaltyChange,
        LoyaltyTarget target,
        Action<ResolutionContext, IReadOnlyList<object>> body,
        Func<IEnumerable<object>?>? legacyTargets = null) =>
        Create(source, loyaltyChange, new[] { target },
            (rc, slots) => body(rc, slots[0]),
            legacyTargets is null ? null : () => new[] { legacyTargets() });

    /// <summary>A loyalty ability with several target phrases, one slot
    /// each ("target artifact you control ... another target artifact or
    /// creature you control"). A phrase with <c>distinct</c> set may not
    /// name the object chosen for the slot before it (CR 115.3).</summary>
    public static LoyaltyAbility Create(
        Permanent source,
        int loyaltyChange,
        IReadOnlyList<LoyaltyTarget> targets,
        Action<ResolutionContext, IReadOnlyList<IReadOnlyList<object>>> body,
        Func<IReadOnlyList<IEnumerable<object>?>>? legacyTargets = null,
        bool distinct = false) =>
        new(source, loyaltyChange,
            new[]
            {
                Fx.Inline(string.Join("; ", targets.Select(t => t.Description)), rc =>
                {
                    Run(rc, source, targets, body, legacyTargets);
                    return ValueTask.CompletedTask;
                }),
            },
            targetRequests: targets.Select((t, i) => distinct && i > 0
                ? t.ToRequest() with { DistinctFromRequest = i - 1 }
                : t.ToRequest()).ToList());

    /// <summary>The ability's controller: the resolution context's, or the
    /// source's on a direct activation with no context controller.</summary>
    /// <summary>
    /// <see cref="Create(Permanent, int, LoyaltyTarget, Action{ResolutionContext, IReadOnlyList{object}}, Func{IEnumerable{object}?}?)"/>
    /// for a body that prompts as it resolves, or one whose damage is divided
    /// among the targets as the ability is activated (CR 601.2d). The body gets
    /// the targets still legal (CR 608.2b).
    /// </summary>
    public static LoyaltyAbility CreateAsync(
        Permanent source,
        int loyaltyChange,
        LoyaltyTarget target,
        Func<ResolutionContext, IReadOnlyList<object>, ValueTask> body,
        Game.DamageDivisionSpec? damageDivision = null,
        Func<IEnumerable<object>?>? legacyTargets = null) =>
        new(source, loyaltyChange,
            new[]
            {
                Fx.Inline(target.Description, async rc =>
                {
                    if (StillLegal(rc, source, new[] { target },
                            legacyTargets is null ? null : () => new[] { legacyTargets() }) is { } legal)
                        await body(rc, legal[0]).ConfigureAwait(false);
                }),
            },
            targetRequests: new[] { target.ToRequest() },
            damageDivision: damageDivision);

    private static Player You(ResolutionContext rc, Permanent source) =>
        rc.Controller ?? source.Controller ?? source.Owner!;

    private static void Run(ResolutionContext rc, Permanent source, IReadOnlyList<LoyaltyTarget> targets,
        Action<ResolutionContext, IReadOnlyList<IReadOnlyList<object>>> body,
        Func<IReadOnlyList<IEnumerable<object>?>>? legacyTargets)
    {
        if (StillLegal(rc, source, targets, legacyTargets) is { } legal) body(rc, legal);
    }

    // The legal targets per slot, or null when the ability does not resolve.
    private static List<IReadOnlyList<object>>? StillLegal(ResolutionContext rc, Permanent source,
        IReadOnlyList<LoyaltyTarget> targets, Func<IReadOnlyList<IEnumerable<object>?>>? legacyTargets)
    {
        var you = You(rc, source);
        var legacy = rc.ChosenTargets is { Count: > 0 } ? null : legacyTargets?.Invoke();
        var chosenAny = false;
        var legal = new List<IReadOnlyList<object>>(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            IEnumerable<object> chosen = rc.ChosenTargets is { Count: > 0 } slots
                ? (i < slots.Count ? slots[i] : Array.Empty<object>())
                // A direct activation: the legacy resolver's candidates, the
                // legal ones up to the phrase's count.
                : (legacy is not null && i < legacy.Count ? legacy[i] ?? Enumerable.Empty<object>() : Enumerable.Empty<object>())
                    .Where(o => o != null && target.IsLegal(o, you)).Take(target.Max).ToList();
            var list = chosen.ToList();
            chosenAny |= list.Count > 0;
            // CR 608.2b — keep the targets still legal as the ability resolves:
            // of the kind the phrase names, and still targetable by this
            // ability (hexproof, shroud, protection gained in response; the
            // one check every target prompt uses, CR 115.4).
            // #4601: by the requirement's spec, the one evaluation
            // (TargetEvaluator) the activation offered it from.
            var spec = target.ToRequest().Spec;
            var who = new Majik.Core.Targeting.TargetChooser(you, source);
            legal.Add(list.Where(o => o != null && target.IsLegal(o, you)
                && Majik.Core.Targeting.TargetEvaluator.StillLegal(spec, o, rc.Game, who)).Take(target.Max).ToList());
        }
        // Every target illegal: the ability does nothing. An "up to" ability
        // with no target chosen still resolves.
        var anyLegal = legal.Any(l => l.Count > 0);
        if (!anyLegal && (targets.Any(t => t.Min > 0) || chosenAny)) return null;
        return legal;
    }
}