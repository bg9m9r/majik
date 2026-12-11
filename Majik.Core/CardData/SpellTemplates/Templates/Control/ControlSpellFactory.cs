using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Control;

internal static class ControlSpellFactory
{
    internal static SpellDefinition TapTargetSpell(Func<object, object> resolver, string label) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(label, 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("tap target", () =>
            {
                if (target is Permanent perm) Majik.Core.Primitives.Fx.Tap(perm, p.Caster);
            }) };
        });

    internal static SpellDefinition UntapTargetSpell(Func<object, object> resolver, string label) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(label, 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("untap target", () =>
            {
                if (target is Permanent perm) Majik.Core.Primitives.Fx.Untap(perm);
            }) };
        });

    internal static SpellDefinition BounceTargetSpell(
        Func<object, object> resolver, string label) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(label, 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("bounce", async rc =>
            {
                if (target is ICard card) await Majik.Core.Primitives.Fx.BounceToHandAsync(card, rc).ConfigureAwait(false);
            }) };
        });

    internal static SpellDefinition ExileTargetSpell(Func<object, object> resolver, string label) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(label, 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("exile target", async rc =>
            {
                if (target is ICard card) await OracleSpellBinder.MoveToExileAsync(card, rc).ConfigureAwait(false);
            }) };
        });

    internal static SpellDefinition GainControlSpell(
        Func<object, object> resolver, Player caster,
        ContinuousEffectsService effects) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { Effect.WithContext("gain control", rc =>
            {
                var you = rc.YouOf(caster);
                if (target is Permanent perm)
                    effects.Register(ControlEffects.Gain(perm, you));
            }) };
        });
}
