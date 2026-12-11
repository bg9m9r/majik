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
            if (duration != DurationDef.UntilEndOfTurn && duration is not DurationDef.Conditional)
                throw new ArgumentException("Only a timed or conditional power and toughness change is built.", nameof(duration));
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
            if (Duration != DurationDef.UntilEndOfTurn && Duration is not DurationDef.Conditional)
                throw new NotSupportedException($"A {Duration.GetType().Name} duration is not supported.");
            var power = Power.Evaluate(context);
            var toughness = Toughness.Evaluate(context);
            using var change = (context.Source?.ActiveEffects ?? context.Controller.Game?.Services.Effects)?.ChangeTogether();
            foreach (var affected in group)
            {
                if (Affecting.Permanent(affected, Who) is not { } creature) continue;
                creature.ActiveEffects!.Register(PtEffects.Pump(creature, power, toughness, Duration,
                    context.CurrentSource, context.Controller), context.Resolution);
            }
            return ValueTask.CompletedTask;
        }
    }
}
