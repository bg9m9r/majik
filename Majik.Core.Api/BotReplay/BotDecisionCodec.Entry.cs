using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Api.BotReplay;

/// <summary>Ordered prompt and answer for an entry, stored in the server's private bot log.</summary>
public sealed record EntryPayload(IReadOnlyList<RefTag> Prompt, IReadOnlyList<RefTag> Answer) : BotDecisionPayload;

public static partial class BotDecisionCodec
{
    internal static IReadOnlyList<RefTag> EntryPrompt(Decision decision)
    {
        var context = decision.Context;
        var entrant = context.Entering ?? throw new InvalidOperationException("Entry decision has no entrant.");
        var reason = EncodeRef((int)context.Reason);
        RefTag[] origin =
        [
            reason, EncodeRef(decision.For), EntryRef(entrant),
            EncodeRef(context.SourceName ?? ""), EncodeRef(context.Prompt),
        ];
        return [..origin, ..(decision switch
        {
            ChooseOne<ICard> cards => Bounds(cards.Optional ? 0 : 1, 1, cards.Options),
            ChooseOne<Player> players => Bounds(players.Optional ? 0 : 1, 1, players.Options),
            ChooseOne<ManaColor> colors => Bounds(1, 1, colors.Options.Cast<object>()),
            ChooseOption options => Bounds(options.Min, options.Max, options.Options),
            ChooseNumber number => Bounds(number.Min, number.Max, []),
            ChooseName name => Bounds(name.NonlandOnly ? 1 : 0, null, name.Suggested.Prepend(name.Default)),
            DeclarativeChoice declared => Bounds(declared.Request.Min, declared.Request.Max, declared.Request.Candidates ?? []),
            YesNo => [EncodeRef(true), EncodeRef(false)],
            _ => throw new UnsupportedBotDecisionException($"No entry prompt codec for {decision.GetType().Name}."),
        })];

        static RefTag[] Bounds(int min, int? max, IEnumerable<object> options) =>
            [EncodeRef(min), EncodeRef(max ?? -1), ..options.Select(EntryRef)];
    }

    internal static IReadOnlyList<RefTag> EncodeEntryAnswer<T>(T answer) => answer switch
    {
        null => [],
        IReadOnlyList<object> choices => choices.Select(EntryRef).ToArray(),
        IReadOnlyList<int> indexes => indexes.Select(index => EncodeRef(index)).ToArray(),
        _ => [EntryRef(answer)],
    };

    internal static T DecodeEntryAnswer<T>(BotDecisionPayload encoded, Decision<T> decision)
    {
        var payload = Expect<EntryPayload>(encoded);
        if (!EntryPrompt(decision).SequenceEqual(payload.Prompt))
            throw new InvalidOperationException("Bot replay entry chooser, source or legal choices changed.");
        object? answer = (Decision)decision switch
        {
            ChooseOne<ICard> cards => Pick(cards.Options, payload.Answer),
            ChooseOne<Player> players => Pick(players.Options, payload.Answer),
            ChooseOne<ManaColor> colors => Pick(colors.Options, payload.Answer),
            ChooseOption => payload.Answer.Select(tag => tag.IntValue).ToArray(),
            ChooseNumber => payload.Answer.Single().IntValue,
            ChooseName => payload.Answer.Single().StringValue,
            YesNo => payload.Answer.Single().BoolValue,
            DeclarativeChoice choice => payload.Answer.Select(tag =>
                Pick(choice.Request.Candidates ?? [], [tag]) ?? throw MissingEntryChoice()).ToArray(),
            _ => throw new UnsupportedBotDecisionException($"No entry answer codec for {decision.GetType().Name}."),
        };
        var typed = (T)answer!;
        if (!decision.Check(typed).IsLegal || !EncodeEntryAnswer(typed).SequenceEqual(payload.Answer))
            throw MissingEntryChoice();
        return typed;
    }

    private static T? Pick<T>(IReadOnlyList<T> options, IReadOnlyList<RefTag> answer)
    {
        if (answer.Count == 0) return default;
        var wanted = answer.Single();
        foreach (var option in options)
            if (EntryRef(option!) == wanted) return option;
        throw MissingEntryChoice();
    }

    private static InvalidOperationException MissingEntryChoice() =>
        new("Bot replay entry answer is unavailable.");

    private static RefTag EntryRef(object value) => value switch
    {
        Card card => new(RefKind.Card, card.InstanceId, IntValue: card.Ref.Incarnation),
        CreatureTypeOption type => EncodeRef(type.Name),
        ManaColor color => EncodeRef((int)color),
        _ => EncodeRef(value),
    };
}
