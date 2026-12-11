using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 606 — a loyalty ability. The number printed in the cost box is
/// added to / subtracted from the planeswalker's loyalty as part of
/// activation cost. Only one loyalty ability may be activated per
/// planeswalker per turn (CR 606.5), tracked by
/// <see cref="Permanent.LoyaltyAbilityActivatedThisTurn"/>.
///
/// <para>
/// CR 606.3 — a loyalty ability may be activated only at sorcery speed
/// (the controller's main phase, with an empty stack, while they hold
/// priority). The loyalty cost is paid as the ability is put on the stack
/// (CR 606.3/606.5); the EFFECT then resolves later off the stack — so a
/// loyalty ability is a normal targetable, respondable activated ability.
/// </para>
///
/// <para>
/// This type holds the ability's <see cref="Effects"/> + optional
/// <see cref="TargetRequests"/> and serves as a template: the activation
/// stages (<c>ActivationPipeline</c>, CR 602.2) pay the loyalty cost at 601.2h
/// and build an <see cref="ActivatedAbility"/> stack object from this
/// template (source = the planeswalker, controller, chosen targets,
/// <c>costs:</c> empty since the loyalty cost is already paid, <c>effects:</c> the
/// loyalty effects). That stack object resolves via the existing resolver +
/// <see cref="ResolutionContext"/>, so targeted loyalty effects read
/// <see cref="ResolutionContext"/> chosen targets / <c>rc.Source</c>.
/// </para>
///
/// <see cref="LoyaltyChange"/>: positive = "+N" (add counters),
/// negative = "-N" (remove counters; activation illegal if not enough
/// loyalty), zero = "0:" abilities.
/// </summary>
public sealed class LoyaltyAbility : IAbility
{
    private readonly List<IEffect> _effects = new();

    /// <summary>
    /// CR 606 — the permanent this loyalty ability belongs to. Typed
    /// <see cref="Permanent"/> (not <see cref="Planeswalker"/>) so a
    /// creature-front DFC flipped to its planeswalker back — built as a
    /// <see cref="Creature"/> C# instance carrying a transient loyalty body
    /// (CR 711) — can host loyalty abilities too. A real
    /// <see cref="Planeswalker"/> reads/writes its own authoritative loyalty
    /// field through the same <see cref="Permanent"/>-level surface
    /// (<see cref="Permanent.GetEffectiveLoyalty"/> /
    /// <see cref="Permanent.AddTransientLoyalty"/> /
    /// <see cref="Permanent.RemoveTransientLoyalty"/>), so both shapes behave
    /// identically.
    /// </summary>
    public Permanent Source { get; }
    public int LoyaltyChange { get; }
    internal bool RemovesVariableLoyalty { get; init; }

    /// <summary>
    /// Stable identity for this loyalty ability, assigned at construction.
    /// A loyalty ability is not an <see cref="IStackObject"/> (its cost is
    /// pre-paid and the dispatch path builds a fresh
    /// <see cref="ActivatedAbility"/> stack object from this template), so it
    /// carries its own id purely so the wire layer can address ONE specific
    /// loyalty ability on a planeswalker (a card has several: +1 / −2 / −5).
    /// Surfaced on the snapshot ability DTO and echoed back by
    /// <c>ActivateLoyaltyAbilityCommand.LoyaltyAbilityId</c>.
    /// </summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// The effects this loyalty ability resolves off the stack (CR 608).
    /// Read by the dispatch path when it builds the stack object.
    /// </summary>
    public IReadOnlyList<IEffect> Effects => _effects.AsReadOnly();

    /// <summary>
    /// CR 602.2b — the targets the activating player's agent must choose when
    /// this loyalty ability is put on the stack. Empty for non-targeted
    /// loyalty abilities (most of them).
    /// </summary>
    public IReadOnlyList<TargetRequest> TargetRequests { get; }

    /// <summary>
    /// CR 606.3 — loyalty abilities are always sorcery-speed. Always true.
    /// </summary>
    public bool IsSorcerySpeed => true;

    /// <summary>
    /// CR 601.2d / CR 119.4 — the "deals N damage divided as you choose among …"
    /// announcement spec for a loyalty ability that divides damage among its
    /// chosen targets (e.g. Chandra-style "deal N damage divided as you choose").
    /// Carried as a template field (parallel to <see cref="TargetRequests"/>) and
    /// copied onto the <see cref="ActivatedAbility"/> stack object the dispatch
    /// path builds, so the live driver prompts the activating player's agent for
    /// the per-target split. Null ⇒ the loyalty ability deals no divided damage.
    /// </summary>
    public Game.DamageDivisionSpec? DamageDivision { get; }

    /// <summary>
    /// Stack-resolved constructor (preferred). The effects resolve off the
    /// stack; targeted effects read chosen targets / source from the live
    /// <see cref="ResolutionContext"/>.
    /// </summary>
    public LoyaltyAbility(
        Permanent source,
        int loyaltyChange,
        IEnumerable<IEffect> effects,
        IEnumerable<TargetRequest>? targetRequests = null,
        Game.DamageDivisionSpec? damageDivision = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        LoyaltyChange = loyaltyChange;
        if (effects != null) _effects.AddRange(effects);
        TargetRequests = targetRequests is null
            ? Array.Empty<TargetRequest>()
            : targetRequests.ToList().AsReadOnly();
        DamageDivision = damageDivision;
    }

    /// <summary>
    /// Back-compat constructor — wraps a synchronous, non-targeted
    /// <paramref name="effect"/> as a single inline <see cref="IEffect"/>.
    /// The body runs at resolution off the stack (CR 608). Existing factories
    /// that capture their controller / resolvers in a closure keep working
    /// unchanged; only the timing shifts from "immediate" to "on resolution".
    /// </summary>
    public LoyaltyAbility(Permanent source, int loyaltyChange, Action effect)
        : this(
            source,
            loyaltyChange,
            new[] { Fx.Inline($"Loyalty {SignedDescription(loyaltyChange)}", effect ?? throw new ArgumentNullException(nameof(effect))) })
    {
    }

    /// <summary>As the <see cref="Action"/> constructor, for a body that can
    /// wait for a player's choice.</summary>
    public LoyaltyAbility(Permanent source, int loyaltyChange, Func<ResolutionContext, ValueTask> effect)
        : this(
            source,
            loyaltyChange,
            new[] { Fx.Inline($"Loyalty {SignedDescription(loyaltyChange)}", effect ?? throw new ArgumentNullException(nameof(effect))) })
    {
    }

    /// <summary>
    /// A non-targeted <paramref name="effect"/> that reads the resolution
    /// context: the game it resolves in (#4001, <see cref="ResolvingGame"/>).
    /// </summary>
    public LoyaltyAbility(Permanent source, int loyaltyChange, Action<ResolutionContext> effect)
        : this(
            source,
            loyaltyChange,
            new IEffect[] { Effect.WithContext($"Loyalty {SignedDescription(loyaltyChange)}", effect ?? throw new ArgumentNullException(nameof(effect))) })
    {
    }

    /// <summary>
    /// #3898 — for an ability printed "You may &lt;action&gt;. When you do, &lt;trigger&gt;"
    /// (Grist, the Hunger Tide's −2): the trade the "you may" offers right now
    /// (CR 603.12), or null when it offers none. Declining it leaves only the
    /// loyalty cost, which is no progress for a −N or 0 ability, so the bot
    /// activates it only when it would take the trade
    /// (<see cref="WouldChangeAnythingNow"/>). Not a rule: activating stays
    /// legal.
    /// </summary>
    public Func<Game.GameContext, ReflexiveTrade?>? OptionalTrade { get; init; }

    /// <summary>
    /// False when the ability's only effect would be its cost: it is an
    /// optional trade (<see cref="OptionalTrade"/>) with nothing to give up, or
    /// one the bot's policy declines (<see cref="SacrificeTradePolicy.AcceptsTrade"/>),
    /// and the cost does not raise loyalty (CR 606.4: a "+N" cost is a change
    /// in itself). Not a rule: activating stays legal.
    /// </summary>
    public bool WouldChangeAnythingNow(Game.GameContext ctx)
    {
        if (LoyaltyChange > 0 || OptionalTrade is null) return true;
        if (OptionalTrade(ctx) is not { } trade) return true;
        return trade.GivesUp.Count > 0 && SacrificeTradePolicy.AcceptsTrade(ctx, trade);
    }

    public string Description => RemovesVariableLoyalty ? "-X" : SignedDescription(LoyaltyChange);

    private static string SignedDescription(int change) => change switch
    {
        > 0 => $"+{change}",
        < 0 => change.ToString(),
        _ => "0",
    };

    /// <summary>
    /// CR 606.3/606.5 — true when this loyalty ability may currently be
    /// activated: its planeswalker hasn't already activated a loyalty ability
    /// this turn, and (for a minus ability) it has enough loyalty to pay the
    /// cost. The sorcery-speed timing window is enforced separately by the
    /// enumerator / dispatcher.
    /// </summary>
    public bool CanActivate() => CanActivate(0);

    internal bool CanActivate(int x)
    {
        if (Source.LoyaltyAbilityActivatedThisTurn) return false;
        // CR 606.3, 602.5 — a loyalty ability is an activated ability: a static
        // that says its planeswalker's activated abilities can't be activated
        // (Pithing Needle, Karn, Cursed Totem) stops it.
        if (Majik.Core.Rules.ActivatedAbilityRestrictions.IsLoyaltyAbilityRestricted(this)) return false;
        // CR 606.3 — read the EFFECTIVE loyalty (Planeswalker.Loyalty for a
        // real planeswalker; the transient body for a flipped creature-front
        // DFC). No loyalty body at all → cannot activate a loyalty ability.
        if (Source.GetEffectiveLoyalty() is not { } loyalty) return false;
        var change = RemovesVariableLoyalty ? -x : LoyaltyChange;
        if (change < 0 && loyalty + change < 0) return false;
        // A "+N" cost can't be paid where counters can't be put (Solemnity on
        // a planeswalker that is also a creature).
        if (LoyaltyChange > 0 && !Majik.Core.Services.CountersService.CanPut(Source, Majik.Core.Counters.CounterType.Loyalty))
            return false;
        return true;
    }

    /// <summary>
    /// CR 606.3/606.5 — pay the loyalty cost (add/remove loyalty + mark the
    /// once-per-turn flag). Called by the dispatch path as the ability is put
    /// on the stack, BEFORE the stack object's effects resolve. Throws if the
    /// ability cannot currently be activated.
    /// </summary>
    public void PayLoyaltyCost() => PayLoyaltyCost(0);

    internal void PayLoyaltyCost(int x)
    {
        if (!CanActivate(x))
            throw new InvalidOperationException("Loyalty ability cannot be activated");

        // CR 606.3/606.5 — pay through the Permanent-level loyalty surface.
        // For a real Planeswalker these route to its authoritative Loyalty
        // field (overrides); for a flipped creature-front DFC they mutate the
        // transient loyalty body.
        var change = RemovesVariableLoyalty ? -x : LoyaltyChange;
        if (change > 0) Source.AddTransientLoyalty(change);
        else if (change < 0) Source.RemoveTransientLoyalty(-change);

        Source.LoyaltyAbilityActivatedThisTurn = true;
    }
}
