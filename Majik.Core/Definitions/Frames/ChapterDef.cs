using Majik.Core.Abilities;
using Majik.Core.CardData.Sagas;
using Majik.Core.Cards;
using Majik.Core.Targeting;
using Majik.Core.Players.Agents;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 714.2. One printed chapter line of a Saga: the chapter numbers it names ("I, II —" is a chapter ability
/// for each, CR 714.2c), the line as printed, and the effect and targets read from it. A line whose effect is
/// not read has none: each of its chapters is on the card as an unread chapter, which refuses the card.
/// A face's final chapter number is the greatest its lines name (<see cref="FaceDef.FinalChapter"/>).
/// </summary>
public sealed record ChapterDef : FrameDef
{
    public ChapterDef(Seq<int> chapters, string text, EffectDef? effect = null, Seq<TargetSpec> targets = default)
    {
        if (chapters.Count == 0 || chapters.Any(number => number < 1))
            throw new ArgumentException("A chapter line names at least one chapter, counted from I.", nameof(chapters));
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        DefinitionTargets.RefuseRuntimeBound(targets);
        Chapters = chapters;
        Text = text;
        Effect = effect;
        Targets = targets;
    }

    public Seq<int> Chapters { get; }

    public string Text { get; }

    public EffectDef? Effect { get; }

    public Seq<TargetSpec> Targets { get; }

    internal override IEnumerable<LinkDef> Reads => Effect?.Links ?? [];

    internal override void Materialize(FrameBuildContext context)
    {
        foreach (var number in Chapters)
        {
            // A card that is not built as a permanent (a sorcery with a Saga back) cannot run a chapter.
            if (Effect is not { } effect || context.Card is not Permanent saga)
            {
                context.Add(new UnreadSagaChapter(number, Text));
                continue;
            }
            context.Add(SagaState.Chapter(saga, context.Owner, number,
                (_, resolution) => effect.Resolve(new EffectContext(resolution, saga)),
                Targets.Select(spec => TargetRequest.For(spec, effect.Intent))));
        }
    }

    /// <summary>The numbers a chapter symbol list names, "I, II" (CR 714.2a).</summary>
    internal static Seq<int> NumbersOf(string label) => new(label.Split(", ").Select(symbol => symbol switch
    {
        "I" => 1, "II" => 2, "III" => 3, "IV" => 4, "V" => 5, "VI" => 6,
        _ => throw new InvalidOperationException($"Unsupported Saga chapter number {symbol}."),
    }));
}

/// <summary>CR 702.155. The face's printed read ahead.</summary>
internal sealed record ReadAheadDef : FrameDef
{
    internal override void Materialize(FrameBuildContext context) => context.Add(new ReadAhead());
}
