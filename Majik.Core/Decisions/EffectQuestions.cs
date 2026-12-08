using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Decisions;

/// <summary>
/// The questions many effects ask in the same words, each as its decision
/// record, put through the channel to the agent the effect holds for the asked
/// player (<see cref="AgentDecisions.Of"/>). The channel judges the answer; no
/// caller checks it.
/// </summary>
internal static class EffectQuestions
{
    /// <summary>A "you may".</summary>
    public static Task<bool> MayAsync(
        IPlayerAgent agent, Player player, GameContext? view, string question, BotIntent intent,
        string? sourceName, CancellationToken ct) =>
        AgentDecisions.Of(agent).Ask(
            new YesNo(player, new DecisionContext(DecisionReason.May, question)
            {
                View = view,
                Intent = intent,
                SourceName = sourceName,
            }),
            ct);

    /// <summary>CR 614.12 — a yes or no answered as a permanent enters, shown with the card.</summary>
    public static Task<bool> AsEntersAsync(
        IPlayerAgent agent, Player player, GameContext? view, string question, string sourceName,
        CancellationToken ct) =>
        AgentDecisions.Of(agent).Ask(
            new YesNo(player, new DecisionContext(DecisionReason.AsEnters, question)
            {
                View = view,
                SourceName = sourceName,
            }),
            ct);

    /// <summary>CR 701.22 — scry.</summary>
    public static async Task<ScryAction.ScryDecision> ScryAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> peeked, CancellationToken ct)
    {
        var separated = await AgentDecisions.Of(agent).Ask(
            new Separate(player, new DecisionContext(DecisionReason.Scry) { View = view }, peeked),
            ct).ConfigureAwait(false);
        return new ScryAction.ScryDecision(ToBottom: separated.Rest, TopOrder: separated.Kept);
    }

    /// <summary>CR 701.25 — surveil.</summary>
    public static async Task<SurveilAction.SurveilDecision> SurveilAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> peeked, CancellationToken ct)
    {
        var separated = await AgentDecisions.Of(agent).Ask(
            new Separate(player, new DecisionContext(DecisionReason.Surveil) { View = view }, peeked),
            ct).ConfigureAwait(false);
        return new SurveilAction.SurveilDecision(ToGraveyard: separated.Rest, TopOrder: separated.Kept);
    }

    /// <summary>A card found by a search. A search of a library may find
    /// nothing (CR 701.23b); <paramref name="mayDecline"/> is false where a
    /// card must be taken.</summary>
    public static Task<ICard?> LibraryPickAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> candidates, string label,
        CancellationToken ct, bool mayDecline = true) =>
        AgentDecisions.Of(agent).Ask(
            new ChooseOne<ICard>(
                player,
                new DecisionContext(DecisionReason.LibrarySearch, label) { View = view, Intent = BotIntent.Tutor },
                candidates,
                mayDecline),
            ct);

    /// <summary>One of <paramref name="eligible"/> among the cards revealed.</summary>
    public static Task<ICard?> FromRevealedAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct) =>
        AgentDecisions.Of(agent).Ask(
            new ChooseOne<ICard>(
                player, new DecisionContext(DecisionReason.FromRevealed, label) { View = view }, eligible, optional)
            {
                Shown = revealed,
            },
            ct);

    /// <summary>A card of a pile (a graveyard, the cards outside the game).</summary>
    public static Task<ICard?> FromPileAsync(
        IPlayerAgent agent, Player player, IReadOnlyList<ICard> candidates, string label, BotIntent intent,
        bool optional, CancellationToken ct) =>
        AgentDecisions.Of(agent).Ask(
            new ChooseOne<ICard>(
                player,
                new DecisionContext(DecisionReason.FromPile, label) { Intent = intent, Chooser = player },
                candidates,
                optional),
            ct);

    /// <summary>A permanent; <paramref name="optional"/> only for a "you may".
    /// Otherwise one must be chosen and the answer is never null.</summary>
    public static Task<ICard?> FromBattlefieldAsync(
        IPlayerAgent agent, Player player, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct,
        bool optional = false) =>
        AgentDecisions.Of(agent).Ask(
            new ChooseOne<ICard>(
                player,
                new DecisionContext(DecisionReason.FromBattlefield) { Intent = intent, Chooser = player },
                candidates,
                optional),
            ct);
}
