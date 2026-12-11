using Majik.Core.Effects;
using Majik.Core.Layers;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>"Gets +N/+N until end of turn": the affected creatures get the power and
    /// toughness the two numbers give, each fixed once as the instruction resolves
    /// (CR 608.2h) and registered as a layer 7c effect (CR 613.4c) that ends in cleanup
    /// (CR 514.2).</summary>
    public sealed record ModifyPt : EffectDef, IChangesAGroup
    {
        public ModifyPt(Affected who, QuantityDef power, QuantityDef toughness, DurationDef duration)
        {
            ArgumentNullException.ThrowIfNull(who);
            ArgumentNullException.ThrowIfNull(power);
            ArgumentNullException.ThrowIfNull(toughness);
            if (!Equals(duration, DurationDef.UntilEndOfTurn))
                throw new ArgumentException("Only an until-end-of-turn power and toughness change is built.", nameof(duration));
            Who = who;
            Power = power;
            Toughness = toughness;
            Duration = duration;
        }

        public Affected Who { get; }

        public QuantityDef Power { get; }

        public QuantityDef Toughness { get; }

        public DurationDef Duration { get; }

        internal override IEnumerable<LinkDef> Links => Who.Links;

        internal override Cards.BotIntent Intent => Cards.BotIntent.Buff | Cards.BotIntent.CombatTrick;

        internal override ValueTask Resolve(EffectContext context) => Change(context, Who.Resolve(context));

        ValueTask IChangesAGroup.Change(EffectContext context, IReadOnlyList<object> group) => Change(context, group);

        private ValueTask Change(EffectContext context, IReadOnlyList<object> group)
        {
            // The one duration built (CR 514.2, 611.2a): a node that holds another is not played as if it held this one.
            if (!Equals(Duration, DurationDef.UntilEndOfTurn))
                throw new NotSupportedException($"A {Duration.GetType().Name} change is not built: only until end of turn.");
            var power = Power.Evaluate(context);
            var toughness = Toughness.Evaluate(context);
            foreach (var affected in group)
            {
                if (Affecting.Permanent(affected, Who) is not { } creature) continue;
                creature.ActiveEffects!.Register(PtEffects.PumpUntilEndOfTurn(creature, power, toughness));
            }
            return ValueTask.CompletedTask;
        }
    }
}
