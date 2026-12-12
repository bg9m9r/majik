using Majik.Core.Payments;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Decisions;

/// <summary>
/// Every prompt method of <see cref="IPlayerAgent"/>, one name each (the two
/// card-name and the two yes-or-no overloads apart): where
/// <see cref="AgentDecider"/> sends a decision. Gone with <c>IPlayerAgent</c>
/// (step 8.6).
/// </summary>
internal enum PromptMethod
{
    ChoosePriorityAction,
    ChooseMulligan,
    ChooseCardsToBottom,
    ChooseTargets,
    Choose,
    ChoosePlayer,
    ChooseX,
    ChooseDamageDivision,
    ChooseCombatDamageAssignment,
    ChooseColor,
    ChooseRevealCardFromHand,
    ChooseCardNameByRequest,
    ChooseCardNameAmongSuggested,
    ChooseReplacementOrder,
    ChooseMode,
    ChooseModeAmong,
    ChooseModes,
    ChooseModesAmong,
    OrderTriggers,
    ChoosePayment,
    DeclareAttackers,
    DeclareBlockers,
    ChooseScryDecision,
    ChooseSurveilDecision,
    ChooseExploreKeepOnTop,
    ChooseClashTopOrBottom,
    ChooseLibraryPick,
    ChooseYesNoNamed,
    ChooseYesNoByIntent,
    ChooseOptional,
    ChooseToPay,
    ChooseFromHand,
    ChooseAndOrderFromHand,
    ChooseFromBattlefield,
    ChooseSubsetToSacrifice,
    SplitIntoPiles,
    ChoosePile,
    ChooseFromPile,
    ChooseFromRevealed,
}

/// <summary>
/// An agent that puts a library pick on a person's screen, so it needs the
/// whole record: <see cref="IPlayerAgent.ChooseLibraryPickAsync"/> says what
/// may be taken, not what the player looks at (<see cref="ChooseOne{T}.Shown"/>).
/// Gone with <c>IPlayerAgent</c> (step 8.6).
/// </summary>
internal interface ILibraryPickScreen
{
    Task<ICard?> ShowLibraryPickAsync(Game.GameContext view, ChooseOne<ICard> pick, CancellationToken ct);
}

/// <summary>
/// A decision that is also a <see cref="ChoiceRequest"/>: what lets any
/// <see cref="IPlayerAgent"/> answer a choice of a kind it has no prompt
/// method for, through the one declarative method it has
/// (<see cref="IPlayerAgent.ChooseAsync"/>).
/// </summary>
internal interface IChoiceShaped
{
    /// <summary>The same question as a request.</summary>
    ChoiceRequest AsRequest();

    /// <summary>The decision's answer, from the request's.</summary>
    object? AnswerFrom(IReadOnlyList<object> chosen);
}

/// <summary>Agent policies and replay can answer an entry decision with its original typed data.</summary>
public interface IEntryDecisionAgent
{
    Task<TAnswer> DecideEntryAsync<TAnswer>(Decision<TAnswer> decision, CancellationToken ct);

    internal static Task<T> DecideWith<T>(IPlayerAgent agent, Decision<T> decision, CancellationToken ct) =>
        agent is IEntryDecisionAgent entry ? entry.DecideEntryAsync(decision, ct)
            : AgentDecisions.Of(agent).Ask(decision, ct);
}

internal interface IEntryPromptScreen
{
    Task<T> PresentEntryAsync<T>(Decision<T> decision, Func<Task<T>> ask);
}

/// <summary>
/// Makes an <see cref="IPlayerAgent"/> an <see cref="IDecider"/>: it answers a
/// decision with the agent's prompt method for it, and with nothing else. A
/// decision asked through <see cref="ChannelAgent"/> goes back to the method
/// it was asked through (<see cref="Decision.Via"/>), with the same arguments,
/// so the agent sees the call it saw before the channel existed. A decision
/// asked natively goes to the method its record and reason name
/// (<see cref="RouteOf"/>). A decision no method answers is left unanswered
/// (<see cref="UnansweredDecisionException"/>): the adapter never makes up an
/// answer.
/// </summary>
internal sealed class AgentDecider(IPlayerAgent agent) : IDecider, ICorrectionDecider
{
    /// <summary>The agent that answers.</summary>
    public IPlayerAgent Agent { get; } = agent ?? throw new ArgumentNullException(nameof(agent));

    public void NotifyRefusal(RefusedAnswer refusal) => Agent.NotifyActionReversed(refusal.Notice);

    public Task<TAnswer> Correct<TAnswer>(DecisionCorrection<TAnswer> correction, CancellationToken ct) =>
        Agent is ICorrectionDecider interactive
            ? interactive.Correct(correction, ct)
            : throw new UnsupportedCorrectionException(correction.Decision);

    public Task<TAnswer> Decide<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Context.Entering is not null && Agent is IEntryDecisionAgent entry)
            return entry.DecideEntryAsync(decision, ct);
        return decision.Context.Entering is not null && Agent is IEntryPromptScreen screen
            ? screen.PresentEntryAsync(decision, () => Route(decision, ct))
            : Route(decision, ct);
    }

    private Task<TAnswer> Route<TAnswer>(Decision<TAnswer> decision, CancellationToken ct)
    {
        Decision d = decision;
        var cx = d.Context;
        // The prompt methods take the view as given, null where the asking
        // code had none.
        var view = cx.View!;
        var asked = d.Via is not null;

        switch (d.Via ?? RouteOf(d))
        {
            case PromptMethod.ChoosePriorityAction:
                return As<TAnswer, PriorityAction>(Agent.ChoosePriorityActionAsync(view, ct));

            case PromptMethod.ChooseMulligan:
            {
                var m = (ChooseMulligan)d;
                return As<TAnswer, MulliganDecision>(Agent.ChooseMulliganAsync(view, m.Hand, m.MulligansTaken, ct));
            }

            case PromptMethod.ChooseCardsToBottom:
            {
                var s = (ChooseSome<ICard>)d;
                return As<TAnswer, IReadOnlyList<ICard>>(Agent.ChooseCardsToBottomAsync(view, s.Options, s.Min, ct));
            }

            case PromptMethod.ChooseTargets:
                return As<TAnswer, IReadOnlyList<object>>(Agent.ChooseTargetsAsync(view, ((ChooseTargets)d).Request, ct));

            case PromptMethod.Choose when d is DeclarativeChoice declarative:
                return As<TAnswer, IReadOnlyList<object>>(Agent.ChooseAsync(view, declarative.Request, ct));

            case PromptMethod.Choose:
                return ByRequest<TAnswer>((IChoiceShaped)d, view, ct);

            case PromptMethod.ChoosePlayer:
            {
                var p = (ChooseOne<Player>)d;
                return As<TAnswer, Player?>(Agent.ChoosePlayerAsync(view, p.Options, cx.Prompt, cx.Intent, ct));
            }

            case PromptMethod.ChooseX:
                return As<TAnswer, int>(Agent.ChooseXAsync(view, cx.Source!, ct));

            case PromptMethod.ChooseDamageDivision:
            {
                var x = (Distribute)d;
                return As<TAnswer, IReadOnlyList<int>>(
                    Agent.ChooseDamageDivisionAsync(view, cx.Source!, x.Total, x.Recipients, ct));
            }

            case PromptMethod.ChooseCombatDamageAssignment:
                return As<TAnswer, IReadOnlyList<int>>(
                    Agent.ChooseCombatDamageAssignmentAsync(view, ((Distribute)d).Combat!, ct));

            case PromptMethod.ChooseColor:
            {
                var c = (ChooseOne<ManaColor>)d;
                return As<TAnswer, ManaColor>(
                    Agent.ChooseColorAsync(view, cx.Prompt, c.HasSuggestion ? c.Suggested : ManaColor.White, ct));
            }

            case PromptMethod.ChooseRevealCardFromHand:
                return As<TAnswer, ICard?>(
                    Agent.ChooseRevealCardFromHandAsync(view, ((ChooseOne<ICard>)d).Options, cx.Prompt, ct));

            case PromptMethod.ChooseCardNameByRequest:
            {
                var n = (ChooseName)d;
                return As<TAnswer, string>(Agent.ChooseCardNameAsync(
                    view, new CardNameRequest(cx.Prompt, n.Suggested, n.NonlandOnly, cx.SourceName), ct));
            }

            case PromptMethod.ChooseCardNameAmongSuggested:
            {
                var n = (ChooseName)d;
                return As<TAnswer, string>(Agent.ChooseCardNameAsync(view, n.Suggested, cx.Prompt, n.Default, ct));
            }

            case PromptMethod.ChooseReplacementOrder:
                return One<TAnswer>(Agent.ChooseReplacementOrderAsync(view, ((ChooseOption)d).Options, ct));

            case PromptMethod.ChooseMode:
            {
                var o = (ChooseOption)d;
                return One<TAnswer>(Agent.ChooseModeAsync(view, o.Options, o.Intents, ct));
            }

            case PromptMethod.ChooseModeAmong:
            {
                var o = (ChooseOption)d;
                return One<TAnswer>(Agent.ChooseModeAmongAsync(view, o.Options, o.Unavailable!, o.Intents, ct));
            }

            case PromptMethod.ChooseModes:
            {
                var o = (ChooseOption)d;
                return As<TAnswer, IReadOnlyList<int>>(
                    Agent.ChooseModesAsync(view, o.Options, o.Min, o.Max, o.Intents, ct));
            }

            case PromptMethod.ChooseModesAmong:
            {
                var o = (ChooseOption)d;
                return As<TAnswer, IReadOnlyList<int>>(
                    Agent.ChooseModesAmongAsync(view, o.Options, o.Min, o.Max, o.Unavailable!, o.Intents, ct));
            }

            case PromptMethod.OrderTriggers:
                return As<TAnswer, IReadOnlyList<ITriggeredAbility>>(
                    Agent.OrderTriggersAsync(view, ((ChooseOrder<ITriggeredAbility>)d).Items, ct));

            case PromptMethod.ChoosePayment:
                return As<TAnswer, PaymentAnswer>(Agent.ChoosePaymentAsync(view, ((Pay)d).Request, ct));

            case PromptMethod.DeclareAttackers:
                {
                var a = (DeclareAttackers)d;
                return As<TAnswer, CombatPlan>(Agent.DeclareAttackersAsync(view.Declaring(a.Request), a.Eligible, ct));
            }

            case PromptMethod.DeclareBlockers:
            {
                var b = (DeclareBlockers)d;
                return As<TAnswer, BlockPlan>(
                    Agent.DeclareBlockersAsync(view.Declaring(b.Request), b.Attackers, b.Eligible, ct));
            }

            case PromptMethod.ChooseScryDecision:
                return Scry<TAnswer>(Agent.ChooseScryDecisionAsync(view, ((Separate)d).Cards, ct));

            case PromptMethod.ChooseSurveilDecision:
                return Surveil<TAnswer>(Agent.ChooseSurveilDecisionAsync(view, ((Separate)d).Cards, ct));

            case PromptMethod.ChooseExploreKeepOnTop:
                return As<TAnswer, bool>(Agent.ChooseExploreKeepOnTopAsync(view, cx.Source!, ((YesNo)d).Card!, ct));

            case PromptMethod.ChooseClashTopOrBottom:
                return As<TAnswer, bool>(Agent.ChooseClashTopOrBottomAsync(view, ((YesNo)d).Card!, ct));

            case PromptMethod.ChooseLibraryPick:
            {
                var c = (ChooseOne<ICard>)d;
                return As<TAnswer, ICard?>(Agent is ILibraryPickScreen screen
                    ? screen.ShowLibraryPickAsync(view, c, ct)
                    : Agent.ChooseLibraryPickAsync(view, c.Options, cx.Prompt, c.Optional, ct));
            }

            case PromptMethod.ChooseYesNoNamed:
                return As<TAnswer, bool>(Agent.ChooseYesNoAsync(view, cx.Prompt, cx.SourceName, ct));

            case PromptMethod.ChooseYesNoByIntent:
                return As<TAnswer, bool>(Agent.ChooseYesNoAsync(cx.Prompt, cx.Intent, ct));

            case PromptMethod.ChooseOptional:
                return As<TAnswer, bool>(Agent.ChooseOptionalAsync(cx.Prompt, cx.Intent, cx.SourceName, ct));

            case PromptMethod.ChooseToPay:
                return As<TAnswer, bool>(Agent.ChooseToPayAsync(view, ((YesNo)d).Offer!, ct));

            case PromptMethod.ChooseFromHand:
                return As<TAnswer, ICard?>(
                    Agent.ChooseFromHandAsync(Chooser(), ((ChooseOne<ICard>)d).Options, ((ChooseOne<ICard>)d).Optional, cx.Intent, ct));

            case PromptMethod.ChooseAndOrderFromHand:
            {
                var o = (ChooseOrder<ICard>)d;
                return As<TAnswer, IReadOnlyList<ICard>>(
                    Agent.ChooseAndOrderFromHandAsync(Chooser(), o.Items, o.Count ?? o.Ordered, cx.Intent, ct));
            }

            case PromptMethod.ChooseFromBattlefield:
                return As<TAnswer, ICard?>(
                    Agent.ChooseFromBattlefieldAsync(Chooser(), ((ChooseOne<ICard>)d).Options, ((ChooseOne<ICard>)d).Optional, cx.Intent, ct));

            case PromptMethod.ChooseSubsetToSacrifice:
            {
                var s = (ChooseSome<ICard>)d;
                return As<TAnswer, IReadOnlyList<ICard>>(
                    Agent.ChooseSubsetToSacrificeAsync(view, s.Options, s.Min, s.Max, cx.Intent, ct));
            }

            case PromptMethod.SplitIntoPiles:
                return Piles<TAnswer>(Agent.SplitIntoPilesAsync(view, ((Separate)d).Cards, cx.Intent, ct));

            case PromptMethod.ChoosePile:
            {
                var o = (ChooseOption)d;
                return One<TAnswer>(Agent.ChoosePileAsync(view, o.Piles!.One, o.Piles.Two, cx.Prompt, cx.Intent, ct));
            }

            case PromptMethod.ChooseFromPile:
                return As<TAnswer, ICard?>(
                    Agent.ChooseFromPileAsync(
                        Chooser(), ((ChooseOne<ICard>)d).Options, cx.Prompt, ((ChooseOne<ICard>)d).Optional, cx.Intent, ct));

            case PromptMethod.ChooseFromRevealed:
            {
                var c = (ChooseOne<ICard>)d;
                // Everything revealed is shown; only the options may be taken.
                var shown = asked ? c.Shown! : c.Shown ?? c.Options;
                return As<TAnswer, ICard?>(
                    Agent.ChooseFromRevealedAsync(view, shown, c.Options, c.Optional, cx.Prompt, ct));
            }

            default:
                throw new UnansweredDecisionException(d);
        }

        // "From chooser's hand": the player the prompt names, as given; a
        // decision asked natively names nobody else than the asked player.
        Player Chooser() => asked ? cx.Chooser! : cx.Chooser ?? d.For;
    }

    /// <summary>
    /// The prompt method that answers a decision asked natively, by its record
    /// and its reason. A choice with no prompt method of its own (a
    /// <see cref="ChooseOne{T}"/> of some new kind of thing) goes to the
    /// agent's declarative method as a <see cref="ChoiceRequest"/>.
    /// </summary>
    /// <exception cref="UnansweredDecisionException">No prompt method answers this kind of decision.</exception>
    internal static PromptMethod RouteOf(Decision decision) => decision switch
    {
        ChoosePriorityAction => PromptMethod.ChoosePriorityAction,
        ChooseMulligan => PromptMethod.ChooseMulligan,
        ChooseTargets => PromptMethod.ChooseTargets,
        Pay => PromptMethod.ChoosePayment,
        DeclareAttackers => PromptMethod.DeclareAttackers,
        DeclareBlockers => PromptMethod.DeclareBlockers,
        YesNo yesNo => yesNo.Context.Reason switch
        {
            DecisionReason.PayCost when yesNo.Offer is not null => PromptMethod.ChooseToPay,
            DecisionReason.Explore when yesNo.Card is not null => PromptMethod.ChooseExploreKeepOnTop,
            DecisionReason.Clash when yesNo.Card is not null => PromptMethod.ChooseClashTopOrBottom,
            // The yes-or-no that is shown with the game and the card it is
            // about. That method takes no intent, so one that carries an intent
            // goes to the method that does (#5179).
            DecisionReason.DeclarationCost or DecisionReason.CastOffer or DecisionReason.AsEnters
                when yesNo.Context.Intent == BotIntent.None => PromptMethod.ChooseYesNoNamed,
            // The method engine code calls for a "you may" (#4134).
            _ => PromptMethod.ChooseOptional,
        },
        ChooseOne<ICard> one => one.Context.Reason switch
        {
            DecisionReason.LibrarySearch or DecisionReason.LookedAt => PromptMethod.ChooseLibraryPick,
            DecisionReason.FromHand => PromptMethod.ChooseFromHand,
            DecisionReason.FromBattlefield => PromptMethod.ChooseFromBattlefield,
            DecisionReason.FromPile => PromptMethod.ChooseFromPile,
            DecisionReason.FromRevealed => PromptMethod.ChooseFromRevealed,
            DecisionReason.RevealFromHand => PromptMethod.ChooseRevealCardFromHand,
            _ => PromptMethod.Choose,
        },
        ChooseOne<Player> => PromptMethod.ChoosePlayer,
        ChooseOne<ManaColor> => PromptMethod.ChooseColor,
        ChooseSome<ICard> some => some.Context.Reason switch
        {
            DecisionReason.MulliganBottom => PromptMethod.ChooseCardsToBottom,
            DecisionReason.Sacrifice => PromptMethod.ChooseSubsetToSacrifice,
            _ => PromptMethod.Choose,
        },
        ChooseOrder<ITriggeredAbility> => PromptMethod.OrderTriggers,
        ChooseOrder<ICard> { Context.Reason: DecisionReason.OrderFromHand } => PromptMethod.ChooseAndOrderFromHand,
        ChooseOption option => option.Context.Reason switch
        {
            DecisionReason.ReplacementOrder => PromptMethod.ChooseReplacementOrder,
            DecisionReason.TargetPosition => PromptMethod.ChooseMode,
            DecisionReason.Pile when option.Piles is not null => PromptMethod.ChoosePile,
            DecisionReason.Modes or DecisionReason.CastWay or DecisionReason.ReadAhead or DecisionReason.TriggerOccurrence => (option is { Min: 1, Max: 1 }, option.Unavailable is not null) switch
            {
                (true, false) => PromptMethod.ChooseMode,
                (true, true) => PromptMethod.ChooseModeAmong,
                (false, false) => PromptMethod.ChooseModes,
                (false, true) => PromptMethod.ChooseModesAmong,
            },
            _ => throw new UnansweredDecisionException(decision, "no prompt method chooses options for this reason"),
        },
        Distribute { Combat: not null } => PromptMethod.ChooseCombatDamageAssignment,
        Distribute => PromptMethod.ChooseDamageDivision,
        ChooseNumber => PromptMethod.ChooseX,
        // The overload the engine calls (#3983): a seat with a person lets them name any card.
        ChooseName => PromptMethod.ChooseCardNameByRequest,
        Separate separate => separate.Context.Reason switch
        {
            DecisionReason.Scry => PromptMethod.ChooseScryDecision,
            DecisionReason.Surveil => PromptMethod.ChooseSurveilDecision,
            DecisionReason.Piles => PromptMethod.SplitIntoPiles,
            _ => throw new UnansweredDecisionException(decision, "no prompt method separates cards for this reason"),
        },
        DeclarativeChoice or IChoiceShaped => PromptMethod.Choose,
        _ => throw new UnansweredDecisionException(decision, "no IPlayerAgent prompt method answers this kind of decision"),
    };

    /// <summary>The agent's task as the decision's: they are the same type.</summary>
    private static Task<TAnswer> As<TAnswer, TResult>(Task<TResult> answer) => (Task<TAnswer>)(object)answer;

    /// <summary>A prompt that answers with one index, as the list of indices <see cref="ChooseOption"/> answers with.</summary>
    private static async Task<TAnswer> One<TAnswer>(Task<int> index) =>
        (TAnswer)(object)new[] { await index.ConfigureAwait(false) };

    private static async Task<TAnswer> Scry<TAnswer>(Task<ScryAction.ScryDecision> decision)
    {
        var scry = await decision.ConfigureAwait(false);
        return (TAnswer)(object?)(scry is null ? null : new Separation(scry.TopOrder, scry.ToBottom))!;
    }

    private static async Task<TAnswer> Surveil<TAnswer>(Task<SurveilAction.SurveilDecision> decision)
    {
        var surveil = await decision.ConfigureAwait(false);
        return (TAnswer)(object?)(surveil is null ? null : new Separation(surveil.TopOrder, surveil.ToGraveyard))!;
    }

    private static async Task<TAnswer> Piles<TAnswer>(
        Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> piles)
    {
        var (one, two) = await piles.ConfigureAwait(false);
        return (TAnswer)(object)new Separation(one, two);
    }

    private async Task<TAnswer> ByRequest<TAnswer>(IChoiceShaped shaped, Game.GameContext view, CancellationToken ct)
    {
        var chosen = await Agent.ChooseAsync(view, shaped.AsRequest(), ct).ConfigureAwait(false);
        return (TAnswer)shaped.AnswerFrom(chosen ?? Array.Empty<object>())!;
    }
}
