using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 719.3a. A Case's "To solve — [condition]" line, as printed, and the condition read from it. It means
/// "At the beginning of your end step, if [condition] and this Case is not solved, this Case becomes solved."
/// This is the one way a Case solves. A line whose condition is not read has none: the card is refused and
/// never solves.
/// </summary>
public sealed record CaseToSolveDef : FrameDef
{
    public CaseToSolveDef(string text, ConditionDef? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
        Condition = condition;
    }

    public string Text { get; }

    public ConditionDef? Condition { get; }

    internal override void Materialize(FrameBuildContext context)
    {
        if (Condition is not { } condition || context.Card is not Permanent card)
        {
            context.Add(new UnreadSectionLine(Text));
            return;
        }
        // CR 603.4: the "if" is checked as it would trigger and again as it resolves.
        context.Add(new TriggeredAbility(card, context.Owner, Triggers.OnStepBegin(context.Owner, StepStateType.End),
            effects: [new Solve(Text)], activeZones: [ZoneType.Battlefield],
            interveningIfFor: ability => ability.Source is Permanent { IsSolved: false } self
                && condition.Holds(self, ability.Controller)), SectionGate.Printed);
    }

    private sealed class Solve(string line) : IEffect
    {
        public string Description => line;

        public ValueTask ExecuteAsync(ResolutionContext rc)
        {
            if (rc.Source is { } self && rc.SourceIsStillThatPermanent(self)) self.Solve();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>CR 719.3c, 702.169. A Case's "Solved — [ability]" section: abilities it has while it is solved.</summary>
public sealed record CaseSolvedDef(Seq<FrameDef> Abilities) : FrameDef
{
    internal override IEnumerable<LinkDef> Reads => Abilities.SelectMany(ability => ability.Reads);

    internal override void Materialize(FrameBuildContext context) =>
        context.AddSection(SectionGate.WhileSolved, Abilities);
}
