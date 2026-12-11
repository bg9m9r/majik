using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

public readonly record struct SacrificeCause(ICard? Source, bool IsCost);
public readonly record struct SacrificePayment(Player Payer, SacrificeCause Cause);

/// <summary>
/// CR 701.21a â€” "sacrifice a [kind]", as a cost or an instruction: the player
/// chooses which permanent of that kind they control to sacrifice, whoever
/// owns it. It is a choice, not a target. The one shared choice for every
/// sacrifice cost and effect:
/// <list type="bullet">
/// <item><see cref="Controlled"/> and <see cref="Eligible"/> gather the
/// candidates from what the player controls, so a permanent the player controls
/// but does not own is offered and one they own but do not control is not
/// (CR 108.4, 110.2).</item>
/// <item><see cref="ChooseAsync"/> asks during resolution (an effect).</item>
/// <item><see cref="ChooseForCostAsync"/> asks while a cost is paid, with
/// Cancel (CR 601.2h, 602.2b).</item>
/// </list>
/// Both prompts carry <see cref="BotIntent.Sacrifice"/> and list the
/// candidates least valuable first (<see cref="SacrificeTradePolicy"/>).
/// </summary>
public static class SacrificeChoice
{
    /// <summary>CR 701.21a — the eligibility rule shared by costs and effects.
    /// The cause is available for rules that prohibit only particular sacrifices (#5561).</summary>
    public static bool CanSacrifice(Player? player, ICard permanent, SacrificeCause cause) =>
        player is not null && permanent.Zone == ZoneType.Battlefield
        && ReferenceEquals(permanent.Controller ?? permanent.Owner, player);

    internal static bool CanSacrifice(SacrificePayment payment, ICard permanent) =>
        CanSacrifice(payment.Payer, permanent, payment.Cause);

    /// <summary>
    /// Every permanent on the battlefield that <paramref name="player"/>
    /// controls, whoever owns it: their battlefield list (CR 403.1, 110.2).
    /// </summary>
    public static IEnumerable<Permanent> Controlled(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Where(p => p.Zone == ZoneType.Battlefield && ReferenceEquals(p.Controller ?? player, player));
    }

    /// <summary>
    /// "A creature" (CR 701.21a) as it is right now: the card types after the
    /// layers (<see cref="Permanent.IsEffectivelyCreature"/>, CR 613.8), not the
    /// C# class or the printed types. A land animated by earthbend (CR 701.59a)
    /// or by its own ability, and Dryad Arbor, are creatures to sacrifice; a
    /// creature that lost the type is not. The one predicate for every
    /// "sacrifice a creature" cost and effect (#4363).
    /// </summary>
    public static bool IsCreature(Permanent p) => p.IsEffectivelyCreature();

    /// <summary>"A creature or planeswalker" (Archon of Cruelty, Plaguecrafter)
    /// as it is right now (CR 613.8).</summary>
    public static bool IsCreatureOrPlaneswalker(Permanent p) => p.IsEffectivelyCreature() || p.IsEffectivePlaneswalker();

    /// <summary>The permanents of the kind <paramref name="player"/> could
    /// sacrifice: every one they control (<see cref="Controlled"/>), least
    /// valuable first, so a bot answering a sacrifice prompt built from them
    /// gives up the first (<see cref="SacrificeTradePolicy"/>).</summary>
    public static IReadOnlyList<Permanent> Eligible(Player player, Func<Permanent, bool> kind,
        SacrificeCause cause = default) =>
        Eligible(new(player, cause), kind);

    internal static IReadOnlyList<Permanent> Eligible(SacrificePayment payment, Func<Permanent, bool> kind) =>
        SacrificeTradePolicy.LeastValuableFirst(Controlled(payment.Payer).Where(p => CanSacrifice(payment, p) && kind(p)));

    /// <summary>
    /// CR 601.2h / 602.2b â€” ask which <paramref name="count"/> permanents to
    /// sacrifice while a cost is paid. When there are no more candidates than
    /// the cost needs, they are used without asking. The prompt is
    /// cancellable (<see cref="ChoiceRequest.Cancellable"/>): a person may
    /// Cancel (CancelCastCommand), which backs out of the cast or activation
    /// before anything is paid (CR 732.1). A bot answers through the same prompt
    /// (<see cref="BotIntent.Sacrifice"/>), giving up the first candidates:
    /// least valuable first, the source last.
    /// </summary>
    public static async Task<IReadOnlyList<Permanent>> ChooseForCostAsync(
        Majik.Core.Decisions.IDecisions decisions,
        Majik.Core.Game.GameContext ctx,
        Player payer,
        IReadOnlyList<Permanent> eligible,
        int count,
        string description,
        object? source,
        CancellationToken ct = default,
        bool mayFinish = false)
    {
        var ordered = SacrificeTradePolicy.LeastValuableFirst(eligible, source);
        if (!mayFinish && ordered.Count <= count) return ordered;
        var chosen = await decisions.Ask(Majik.Core.Decisions.DeclarativeChoice.Of(payer, ctx, new ChoiceRequest(
            Kind: count == 1 ? ChoiceKind.PickOne : ChoiceKind.PickN,
            Description: description,
            Min: mayFinish ? 0 : count,
            Max: count,
            Candidates: ordered.Cast<object>().ToList(),
            Intent: BotIntent.Sacrifice,
            Optional: mayFinish)
        { Cancellable = true }), ct).ConfigureAwait(false);
        return chosen.Cast<Permanent>().ToList();
    }

    /// <summary>
    /// The question <see cref="ChooseAsync"/> asks, as a decision: which
    /// permanent of the kind <paramref name="player"/> sacrifices (CR
    /// 701.21a), candidates least valuable first. For several players who
    /// choose before any of them sacrifices (CR 101.4,
    /// <see cref="EachPlayer.ChooseAsync"/>). Null when the player controls
    /// none of the kind. <paramref name="optional"/>: "may sacrifice".
    /// </summary>
    public static Majik.Core.Decisions.ChooseOne<ICard>? Decision(
        ResolutionContext rc,
        Player player,
        Func<Permanent, bool> kind,
        string description,
        bool optional = false)
    {
        ArgumentNullException.ThrowIfNull(rc);
        var eligible = Eligible(player, kind, new(rc.SourceCard ?? rc.Source, IsCost: false));
        if (eligible.Count == 0) return null;
        return new Majik.Core.Decisions.ChooseOne<ICard>(
            player,
            new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.Sacrifice, description)
            {
                View = rc.Game?.AsSeenBy(player),
                Intent = BotIntent.Sacrifice,
            },
            eligible.Cast<ICard>().ToList(),
            optional);
    }

    /// <summary>
    /// Ask <paramref name="player"/> which permanent of the kind to sacrifice.
    /// Returns null when none is eligible or the resolver declines. The
    /// prompt carries <see cref="BotIntent.Sacrifice"/> and lists the
    /// candidates least valuable first (<see cref="SacrificeTradePolicy"/>),
    /// so a bot gives up its least valuable permanent.
    /// <paramref name="optional"/>: "you may sacrifice" â€” the player may choose
    /// none (Min 0), which returns null. <paramref name="decisions"/> is how to
    /// ask, where the caller says (its context's channel, a test seat), and is
    /// then asked even outside a live game.
    /// </summary>
    public static async ValueTask<Permanent?> ChooseAsync(
        ResolutionContext rc,
        Player player,
        Func<Permanent, bool> kind,
        string description,
        BotIntent intent = BotIntent.Sacrifice,
        Func<Permanent?>? resolver = null,
        bool optional = false,
        Majik.Core.Decisions.IDecisions? decisions = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        var eligible = Eligible(player, kind, new(rc.SourceCard ?? rc.Source, IsCost: false));
        if (eligible.Count == 0) return null;
        // The sacrificing player chooses (an opponent of the resolving
        // ability's controller answers on their own seat).
        var asked = decisions ?? Majik.Core.Decisions.PlayerDecisions.Of(
            player, ReferenceEquals(player, rc.Controller) ? rc.Agent : null);
        if (!asked.IsSeated(player) || (rc.Game is null && decisions is null))
        {
            // A supplied resolver decides, and null from it declines; with
            // none, the first eligible permanent.
            if (resolver is null) return eligible[0];
            var resolved = resolver();
            return resolved is not null && eligible.Contains(resolved) ? resolved : null;
        }
        var request = new ChoiceRequest(
            Kind: ChoiceKind.PickOne,
            Description: description,
            Min: optional ? 0 : 1,
            Max: 1,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: intent | BotIntent.Sacrifice,
            Optional: optional);
        var chosen = await asked.Ask(new Majik.Core.Decisions.DeclarativeChoice(
            player,
            new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.Declarative, description)
            {
                View = rc.Game,
                Intent = request.Intent,
            },
            request), rc.Ct).ConfigureAwait(false);
        // A mandatory sacrifice with no usable answer is refused by the
        // channel, which takes the first (CR 701.21a: one must be sacrificed).
        return chosen.OfType<Permanent>().FirstOrDefault();
    }
}
