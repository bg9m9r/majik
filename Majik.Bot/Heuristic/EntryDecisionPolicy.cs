using Majik.Core.Rules;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Bot.Heuristic;

internal static class EntryDecisionPolicy
{
    public static async Task<T> AnswerAsync<T>(IPlayerAgent agent, Decision<T> decision, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var view = decision.Context.View;
        object? answer = (Decision)decision switch
        {
            ChooseName name => name.Suggested.FirstOrDefault() ?? name.Default,
            ChooseNumber number => number.Max ?? number.Min,
            ChooseOne<ManaColor> color => await ChooseColor(agent, color, ct).ConfigureAwait(false),
            ChooseOne<ICard> { Context.Reason: DecisionReason.RevealFromHand } reveal =>
                reveal.Options.OrderBy(SpellManaValue.Of).FirstOrDefault(),
            ChooseOne<ICard> card => ChooseCard(card),
            ChooseOne<Player> player => ChoosePlayer(player),
            YesNo { Offer: { } offer } => await agent.ChooseToPayAsync(view, offer, ct).ConfigureAwait(false),
            YesNo yes => YesNoPolicy.Accepts(yes.For, view, yes.Context.Prompt, yes.Context.Intent, yes.Context.SourceName),
            ChooseOption { Context.Reason: DecisionReason.ReadAhead } chapter => new[] { chapter.Options.Count - 1 },
            ChooseOption { Context.Reason: DecisionReason.ReplacementOrder } order => OrderReplacements(order),
            DeclarativeChoice choice => ChooseDeclared(choice.Request),
            _ => throw new InvalidOperationException($"No bot policy for entry decision {decision.Context.Reason} ({decision.GetType().Name})."),
        };
        return (T)answer!;
    }

    private static async Task<ManaColor> ChooseColor(IPlayerAgent agent, ChooseOne<ManaColor> color, CancellationToken ct)
    {
        var defaultColor = color.HasSuggestion && color.Options.Contains(color.Suggested) ? color.Suggested : color.Options[0];
        var answer = await agent.ChooseColorAsync(color.Context.View, color.Context.Prompt, defaultColor, ct).ConfigureAwait(false);
        return color.Options.Contains(answer) ? answer : defaultColor;
    }

    private static Player? ChoosePlayer(ChooseOne<Player> choice)
    {
        Player? best = null;
        var highest = double.NegativeInfinity;
        foreach (var candidate in choice.Options)
        {
            var score = candidate == choice.For ? 0 : OpponentThreat.Score(choice.For, candidate);
            if (score <= highest) continue;
            best = candidate;
            highest = score;
        }
        return best;
    }

    private static ICard? ChooseCard(ChooseOne<ICard> choice)
    {
        var best = choice.Options.OrderByDescending(SpellManaValue.Of).FirstOrDefault();
        // A mandatory Aura still attaches to a legal host. For a copy, prefer a
        // useful permanent to a zero-value body unless every offered card is free.
        return choice.Optional && best is Permanent { IsToken: true } && SpellManaValue.Of(best) == 0 ? null : best;
    }

    private static IReadOnlyList<int> OrderReplacements(ChooseOption order) =>
        Enumerable.Range(0, order.Options.Count)
            .OrderBy(i => order.Options[i], StringComparer.Ordinal).Take(order.Min).ToArray();

    private static IReadOnlyList<object> ChooseDeclared(ChoiceRequest request)
    {
        if (request.Candidates is { Count: > 0 } candidates)
        {
            // The replacement ranks types by the controller's or opponents' board.
            if (candidates.All(candidate => candidate is CreatureTypeOption)) return [candidates[0]];
            if (candidates.All(candidate => candidate is int)) return [candidates.Cast<int>().Max()];
        }
        throw new InvalidOperationException($"No bot policy for entry choice {request.Kind}.");
    }
}
