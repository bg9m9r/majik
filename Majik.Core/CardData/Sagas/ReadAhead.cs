using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.CardData.Sagas;

/// <summary>CR 702.155. The entry choice and entry-turn restriction share the same ability check.</summary>
internal sealed class ReadAhead : IAbility
{
    private sealed class Grant : IAbility;

    internal static void BindGrant(Permanent source, string? text, int ordinal = 0)
    {
        if (text?.Contains("Sagas you control have read ahead.", StringComparison.Ordinal) == true
            && CardText.LineSplitter.Paragraphs(text).Any(line =>
                line.EndsWith("Sagas you control have read ahead.", StringComparison.Ordinal))
            && !source.PrintedAbilitiesOnFace(ordinal).OfType<Grant>().Any())
            new Majik.Core.Definitions.FrameBuildContext(source, ordinal).Add(new Grant());
    }

    private static bool IsGranted(Player? controller) => controller?.Zones.Battlefield.GetCards()
        .OfType<Permanent>().Any(p => p.ActiveEffects?.HasLostPrintedAbilities(p) != true
            && p.EffectiveAbilities.OfType<Grant>().Any()) == true;

    internal static bool IsRestricted(Permanent saga) =>
        saga.Controller?.Game?.Services.TurnState.PermanentsEnteredThisTurn.Contains(saga) == true
        && (saga.ActiveEffects?.HasLostPrintedAbilities(saga) != true && saga.EffectiveAbilities.OfType<ReadAhead>().Any()
            || IsGranted(saga.Controller));

    internal static int FinalChapter(ZoneMoveIntent intent, Permanent saga, Player? controller)
    {
        var abilities = EntryCounters.EnteringCopy(saga)?.Abilities
            ?? saga.PrintedAbilitiesOnFace(intent.EnteringFaceOrdinal).ToArray();
        return abilities.OfType<ReadAhead>().Any() || IsGranted(controller)
            ? Math.Max(SagaState.FinalChapterOf(abilities),
                abilities.OfType<UnreadSagaChapter>().Select(c => c.Number).DefaultIfEmpty().Max())
            : 0;
    }

    internal static async ValueTask<int> ChooseAsync(Permanent saga, int final, Player player, ResolutionContext ctx)
    {
        var options = Enumerable.Range(1, final).Select(n => $"Start at chapter {n}").ToArray();
        var answer = await ctx.Decisions.Ask(new ChooseOption(player,
            new DecisionContext(DecisionReason.ReadAhead, "Read ahead") { View = ctx.Game, Source = saga }, options),
            ctx.Ct).ConfigureAwait(false);
        if (answer.Count != 1 || answer[0] < 0 || answer[0] >= final)
            throw new InvalidOperationException("Read ahead requires a chapter choice.");
        return answer[0] + 1;
    }
}

internal sealed record UnreadSagaChapter(int Number, string Text) : IAbility;
