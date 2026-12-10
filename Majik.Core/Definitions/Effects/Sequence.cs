namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>"Gets +1/+1 and gains flying": the instructions in the order printed, each
    /// done in full before the next (CR 608.2c).</summary>
    public sealed record Sequence : EffectDef
    {
        public Sequence(Seq<EffectDef> steps)
        {
            if (steps.Count < 2) throw new ArgumentException("A sequence has at least two steps.", nameof(steps));
            Steps = steps;
        }

        public Seq<EffectDef> Steps { get; }

        internal override IEnumerable<LinkDef> Links => Steps.SelectMany(step => step.Links);

        internal override Cards.BotIntent Intent => Steps.Aggregate(Cards.BotIntent.None, (all, step) => all | step.Intent);

        internal override async ValueTask Resolve(EffectContext context)
        {
            foreach (var step in Steps) await step.Resolve(context).ConfigureAwait(false);
        }
    }
}
