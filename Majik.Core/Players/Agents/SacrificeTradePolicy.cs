using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// CR 603.12 — what a "[you may] &lt;action&gt;. When you do, &lt;trigger&gt;"
/// trades, carried on its "you may" question (<see cref="ChoiceRequest.Trade"/>)
/// so a decision-maker can weigh it: the permanents the action could take
/// from <paramref name="Controller"/> (a sacrifice's choices; empty when the
/// action costs no permanent) and the targets the reflexive trigger would
/// choose when it is put on the stack. A person sees only the question.
/// </summary>
public sealed record ReflexiveTrade(
    Player Controller,
    IReadOnlyList<Permanent> GivesUp,
    IReadOnlyList<TargetRequest> TriggerTargets);

/// <summary>
/// The one bot policy for giving up a permanent of your own, shared by both
/// bot agents (the engine's <see cref="HeuristicBotAgent"/> and the client's
/// bot): which permanent to sacrifice when a prompt carries
/// <see cref="BotIntent.Sacrifice"/>, and whether to take a reflexive trade
/// (<see cref="ReflexiveTrade"/>).
/// <list type="bullet">
///   <item>The permanent given up is the least valuable one
///   (<see cref="LeastValuableFirst{T}"/>).</item>
///   <item>A reflexive trade whose trigger is hostile (removal, damage, bounce,
///   discard) is declined when no opponent's object can be its target: the
///   trigger would have to hit the bot's own permanent or would do nothing
///   (CR 603.3d), so the sacrifice buys nothing.</item>
///   <item>When it gives up a permanent, it is taken only when the best
///   opposing target is worth at least the cheapest permanent given up.</item>
/// </list>
/// </summary>
public static class SacrificeTradePolicy
{
    /// <summary>Target intents that harm what they hit: only an opponent's
    /// object is worth aiming them at.</summary>
    public const BotIntent HostileIntents =
        BotIntent.Removal | BotIntent.Burn | BotIntent.Bounce | BotIntent.Discard
        | BotIntent.HandHate | BotIntent.Wrath | BotIntent.Counter;

    /// <summary>A hit on a player (damage, a discard) is worth about a cheap
    /// creature.</summary>
    private const int PlayerTargetValue = 4;

    /// <summary>
    /// Candidates to give up, least valuable first: a creature that returns
    /// when it dies (undying, persist) first; a mana source (a land, a
    /// permanent with a mana ability) or a Saga after everything else, then
    /// noncreatures before creatures, tokens before cards, and the lower
    /// <see cref="GiveUpValue"/> first; <paramref name="source"/> (the
    /// ability's own source) last. The bot gives up the first; a person sees
    /// this order.
    /// </summary>
    public static List<T> LeastValuableFirst<T>(IEnumerable<T> eligible, object? source = null) where T : Permanent =>
        eligible
            .OrderBy(p => ReferenceEquals(p, source))
            // #4145 — a creature that comes back (undying, persist) costs
            // nothing to give up, so it goes first.
            .ThenBy(p => !CreatureSacrificeActivationPolicy.ReturnsWhenItDies(p))
            .ThenBy(IsManaSourceOrEngine)
            .ThenBy(p => CurrentTypes.HasType(p, CardType.Creature))
            .ThenBy(p => !p.IsToken)
            .ThenBy(GiveUpValue)
            .ToList();

    /// <summary>A land, a permanent with a mana ability (CR 605.1a) or a Saga
    /// (CR 714): it keeps paying, so it is given up last.</summary>
    private static bool IsManaSourceOrEngine(Permanent p) =>
        CurrentTypes.HasType(p, CardType.Land)
        || p.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Any()
        || CurrentTypes.HasSubtype(p, CardSubtype.Saga);

    /// <summary>What a mana source adds to a permanent's worth when it is
    /// given up: a land or a permanent with a mana ability pays for every
    /// later turn, which a token or a cheap card does not.</summary>
    private const int ManaSourceValue = 6;

    /// <summary>What an engine adds: a Saga's chapters (Urza's Saga) are still
    /// to come.</summary>
    private const int EngineValue = 4;

    /// <summary>
    /// What giving up <paramref name="permanent"/> costs its controller:
    /// <see cref="Value"/>, plus <see cref="ManaSourceValue"/> for a land or a
    /// permanent with a mana ability (CR 605.1a) and <see cref="EngineValue"/>
    /// for a Saga (CR 714). The one measure for choosing what to sacrifice
    /// and for whether a sacrifice is worth what it buys
    /// (<see cref="WorthGivingUp"/>).
    /// </summary>
    public static int GiveUpValue(Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        var value = Value(permanent);
        if (CurrentTypes.HasType(permanent, CardType.Land) || permanent.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Any())
            value += ManaSourceValue;
        if (CurrentTypes.HasSubtype(permanent, CardSubtype.Saga)) value += EngineValue;
        return value;
    }

    /// <summary>
    /// Whether an activation whose cost sacrifices a permanent the player
    /// chooses is worth activating: what it would give up (the least valuable
    /// of <paramref name="givesUp"/>) against <paramref name="gain"/>, in
    /// <see cref="Value"/> points. An activation whose only effect is gaining
    /// life (<see cref="TrivialGain"/>; 1 life is 1 point) buys less than any
    /// card (Claws of Gix: "{1}, Sacrifice a permanent: You gain 1 life"), so
    /// the bot keeps its permanents. Nothing to give up is always worth it.
    /// </summary>
    public static bool WorthGivingUp(IReadOnlyList<Permanent> givesUp, int gain)
    {
        ArgumentNullException.ThrowIfNull(givesUp);
        if (givesUp.Count == 0) return true;
        return gain > givesUp.Min(GiveUpValue);
    }

    private static readonly System.Text.RegularExpressions.Regex GainLifeOnly = new(
        @"\bgains?\s+(\d+)\s+life\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The gain, in <see cref="Value"/> points, of an activated ability whose
    /// only effect is gaining life (1 point per life); null when it does
    /// anything else, or when its effects cannot be read. Read from the
    /// ability's effect descriptions.
    /// </summary>
    public static int? TrivialGain(Majik.Core.Abilities.IActivatedAbility ability)
    {
        ArgumentNullException.ThrowIfNull(ability);
        if (ability is not Majik.Core.Abilities.ActivatedAbility concrete || concrete.Effects.Count == 0) return null;
        var total = 0;
        foreach (var effect in concrete.Effects)
        {
            var text = effect.Description ?? "";
            var m = GainLifeOnly.Match(text);
            if (!m.Success) return null;
            // Anything besides the life gain ("…: draw a card, gain 1 life")
            // is not trivial.
            var rest = GainLifeOnly.Replace(text, "");
            if (System.Text.RegularExpressions.Regex.IsMatch(rest,
                    @"\b(draw|damage|destroy|exile|create|counter|return|search|put|deal|loses?|discard|scry|surveil|untap|tap|add)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return null;
            total += int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        return total;
    }

    /// <summary>
    /// Whether a bot should activate <paramref name="ability"/> for what its
    /// costs make <paramref name="self"/> sacrifice: false when a cost
    /// sacrifices a permanent the player chooses and the activation's gain is
    /// trivial (<see cref="TrivialGain"/>) and not worth the least valuable
    /// permanent it would give up (<see cref="WorthGivingUp"/>). Other
    /// activations are weighed by the bot's own scoring.
    /// </summary>
    public static bool WorthActivating(Majik.Core.Abilities.IActivatedAbility ability, Player self)
    {
        ArgumentNullException.ThrowIfNull(ability);
        ArgumentNullException.ThrowIfNull(self);
        var choices = ability.Costs.OfType<Majik.Core.Costs.ISacrificeChoiceCost>().ToList();
        if (choices.Count == 0) return true;
        if (TrivialGain(ability) is not { } gain) return true;
        return choices.All(c => WorthGivingUp(c.EligiblePermanents(self), gain));
    }

    /// <summary>A rough worth of an object to its controller, for comparing
    /// what a trade gives up with what it removes.</summary>
    public static int Value(object o) => o switch
    {
        Player => PlayerTargetValue,
        Permanent p => ManaCost.Parse(p.ManaCost ?? "").TotalValue * 2
            + (p.IsToken ? 0 : 2)
            + (p.IsEffectivelyCreature() ? Math.Max(0, p.GetEffectivePower()) + Math.Max(0, p.GetEffectiveToughness()) : 0)
            + (p.HasSupertype(CardSupertype.Legendary) ? 2 : 0)
            + (p.GetEffectiveLoyalty() is { } loyalty ? 4 + Math.Max(0, loyalty) : 0),
        ICard card => CardValue(card),
        _ => 0,
    };

    /// <summary>A rough worth of a card as a card (in a hand, library or
    /// graveyard), from its mana value, whatever its type.</summary>
    public static int CardValue(ICard card) => ManaCost.Parse(card.ManaCost ?? "").TotalValue * 2;

    /// <summary>Whether to answer yes to a reflexive "you may" (see the class
    /// summary).</summary>
    public static bool AcceptsTrade(GameContext? ctx, ReflexiveTrade trade)
    {
        ArgumentNullException.ThrowIfNull(trade);
        if (ctx is null) return true;
        var bestHostileTarget = -1;
        foreach (var request in trade.TriggerTargets)
        {
            if (request.MinTargets <= 0) continue;
            // The trigger's own candidates (TargetEvaluator, CR 603.3d): a
            // request built from a spec holds no pool of its own to read (#4602).
            var candidates = Majik.Core.Targeting.TargetEvaluator.Candidates(
                request.Spec, ctx, new Majik.Core.Targeting.TargetChooser(trade.Controller));
            var hostile = request.Intent.HasAny(HostileIntents);
            var usable = hostile
                ? candidates.Where(c => !IsControlledBy(c, trade.Controller)).ToList()
                : candidates.ToList();
            // No legal target (CR 603.3d) or only our own for a hostile
            // trigger: the action would buy nothing, or hurt us.
            if (usable.Count == 0) return false;
            if (hostile) bestHostileTarget = Math.Max(bestHostileTarget, usable.Max(Value));
        }
        if (trade.GivesUp.Count == 0 || bestHostileTarget < 0) return true;
        return bestHostileTarget >= trade.GivesUp.Min(Value);
    }

    /// <summary>
    /// The policy's answer to <paramref name="request"/> when it applies: a
    /// yes/no carrying a <see cref="ChoiceRequest.Trade"/>, or a pick of
    /// permanents to sacrifice (<see cref="BotIntent.Sacrifice"/>). Returns
    /// false when the request is not one this policy decides.
    /// </summary>
    public static bool TryChoose(GameContext? ctx, ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        var candidates = request.Candidates ?? Array.Empty<object>();
        if (request.Kind == ChoiceKind.YesNo && request.Trade is { } trade)
        {
            answer = AcceptsTrade(ctx, trade)
                ? (candidates.Count > 0 ? new[] { candidates[0] } : new object[] { true })
                : Array.Empty<object>();
            return true;
        }
        if (request.Kind is ChoiceKind.PickOne or ChoiceKind.PickN
            && request.Intent.HasAny(BotIntent.Sacrifice)
            && candidates.Count > 0 && candidates.All(c => c is Permanent))
        {
            // The shared choice (SacrificeChoice) lists the candidates least
            // valuable first with the ability's source last, so the first ones
            // are given up.
            var count = request.Kind == ChoiceKind.PickOne ? 1 : Math.Max(1, request.Min);
            answer = candidates
                .Take(Math.Min(count, candidates.Count))
                .Cast<object>()
                .ToList();
            return true;
        }
        answer = Array.Empty<object>();
        return false;
    }

    private static bool IsControlledBy(object candidate, Player player) => candidate switch
    {
        Player p => ReferenceEquals(p, player),
        Permanent perm => ReferenceEquals(perm.Controller ?? perm.Owner, player),
        ICard card => ReferenceEquals(card.Owner, player),
        _ => false,
    };
}
