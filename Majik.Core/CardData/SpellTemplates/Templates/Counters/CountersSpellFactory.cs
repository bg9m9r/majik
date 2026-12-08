using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

internal static class CountersSpellFactory
{
    internal static SpellDefinition PutCountersSpell(
        IReadOnlyList<(CounterType Type, int Amount)> counters, Func<object, object> resolver) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"put {string.Join(" and ", counters.Select(c => $"{c.Amount} {c.Type.Name}"))} counters", () =>
            {
                if (target is not Permanent perm) return;
                foreach (var (type, amount) in counters) CountersService.Add(perm, type, amount);
            }) };
        });

    internal static SpellDefinition PutMinusOneMinusOneSpell(int n, Func<object, object> resolver) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"-{n} counters", () =>
            {
                if (target is Permanent perm)
                    Majik.Core.Services.CountersService.Add(perm, CounterType.MinusOneMinusOne, n, replacements: null);
            }) };
        });

    internal static SpellDefinition CreaturesGetPlusCounterSpell(Player caster) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect("+1/+1 counter to each", () =>
        {
            foreach (var c in caster.Zones.Battlefield.GetCards().Creatures())
            {
                CountersService.Add(c, CounterType.PlusOnePlusOne, 1);
            }
        }) });

    /// <summary>"<paramref name="targetPhrase"/> gets +p/+t [and gains
    /// <paramref name="keywords"/>] until end of turn": one continuous effect
    /// from the resolving spell (CR 611.2a), the pump in layer 7c and each
    /// keyword in layer 6 (CR 613.1f, 613.4c), ending at cleanup (CR 514.2).</summary>
    internal static SpellDefinition PumpSpell(int p, int t, Func<object, object> resolver,
        string targetPhrase = "target creature", IReadOnlyList<string>? keywords = null,
        Majik.Core.Cards.Types.CardSubtype? becomes = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(targetPhrase)) },
        EffectFactory: param =>
        {
            var target = resolver(param.Targets[0][0]);
            return new IEffect[] { new Effect($"+{p}/+{t}{Gaining(keywords)} EOT", () =>
            {
                if (target is Permanent c && c.IsEffectivelyCreature() && c.ActiveEffects != null)
                {
                    // "becomes a Dinosaur in addition to its other types": layer 4.
                    if (becomes is { } type) c.ActiveEffects.Register(new AddSubtypeEffect(c, type) { UntilEndOfTurn = true });
                    c.ActiveEffects.Register(new PumpUntilEndOfTurnEffect(c, p, t));
                    GrantUntilEndOfTurn(c, keywords);
                }
            }) };
        });

    private static string Gaining(IReadOnlyList<string>? keywords) =>
        keywords is { Count: > 0 } ? " and " + string.Join(", ", keywords) : string.Empty;

    private static void GrantUntilEndOfTurn(Permanent c, IReadOnlyList<string>? keywords)
    {
        if (keywords is null) return;
        foreach (var keyword in keywords)
            c.ActiveEffects!.Register(new GrantKeywordUntilEndOfTurnEffect(c, keyword));
    }

    internal static SpellDefinition GrantKeywordSpell(string keyword, Func<object, object> resolver,
        string targetPhrase = "target creature") => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(targetPhrase)) },
        EffectFactory: param =>
        {
            var target = resolver(param.Targets[0][0]);
            return new IEffect[] { new Effect($"grants {keyword} EOT", () =>
            {
                if (target is Permanent c && c.IsEffectivelyCreature() && c.ActiveEffects != null)
                {
                    c.ActiveEffects.Register(new GrantKeywordUntilEndOfTurnEffect(c, keyword));
                }
            }) };
        });

    // "All creatures get +P/+T (or -P/-T) until end of turn" — symmetrical
    // pump/debuff. v1 stub registers per-creature PumpUntilEndOfTurnEffect
    // for every creature on the battlefield, whoever controls it (#4005).
    // Sign-agnostic.
    internal static SpellDefinition AllCreaturesPumpSpell(
        int p, int t, Player caster, SweepDescription? who = null)
    {
        var named = who ?? SweepDescription.Every;
        return new(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: chosen => new IEffect[] { Effect.WithContext($"each {named.Text} {p:+#;-#;0}/{t:+#;-#;0} EOT", ctx =>
            {
                foreach (var c in named.Select(caster, chosen, ctx.Game?.TurnState))
                {
                    if (c.ActiveEffects != null)
                    {
                        c.ActiveEffects.Register(new PumpUntilEndOfTurnEffect(c, p, t));
                    }
                }
            }) })
        {
            // #4318 — no creature to pump.
            WouldChangeSomething = probe => named.NamesAnyCreature(probe),
        };
    }

    internal static SpellDefinition CreaturesYouControlPumpSpell(
        int p, int t, Player caster,
        ContinuousEffectsService effects) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect($"creatures +{p}/+{t} EOT", () =>
        {
            foreach (var c in caster.Zones.Battlefield.GetCards().Creatures())
            {
                effects.Register(new GlobalPumpEffect(c, p, t));
            }
        }) });

    internal static SpellDefinition CreaturesYouControlGainKeywordSpell(
        string keyword, Player caster,
        ContinuousEffectsService effects) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect($"creatures gain {keyword} EOT", () =>
        {
            foreach (var c in caster.Zones.Battlefield.GetCards().Creatures())
            {
                effects.Register(new GrantKeywordUntilEndOfTurnEffect(c, keyword));
            }
        }) });

    // Mirrors PumpSpell but uses the spell's X for whichever stat axis
    // is captured as 'x' instead of a digit. Either or both stats may
    // be X. Negative-sign X (e.g. Toxic Deluge) supported.
    internal static SpellDefinition PumpSpellX(
        string pToken, string tToken,
        Func<object, object> resolver,
        string targetPhrase = "target creature", IReadOnlyList<string>? keywords = null) => new(
        Modes: Array.Empty<string>(),
        HasVariableX: true,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(targetPhrase)) },
        EffectFactory: param =>
        {
            var target = resolver(param.Targets[0][0]);
            var x = param.X ?? 0;
            var p = ResolveAxis(pToken, x);
            var t = ResolveAxis(tToken, x);
            return new IEffect[] { new Effect($"{p:+#;-#;0}/{t:+#;-#;0} X={x}", () =>
            {
                if (target is Permanent c && c.IsEffectivelyCreature() && c.ActiveEffects != null)
                {
                    c.ActiveEffects.Register(new PumpUntilEndOfTurnEffect(c, p, t));
                    GrantUntilEndOfTurn(c, keywords);
                }
            }) };
        });

    private static int ResolveAxis(string token, int x)
    {
        if (string.IsNullOrEmpty(token)) return 0;
        var sign = token[0];
        var body = token.Substring(1);
        int mag = body.Equals("x", StringComparison.OrdinalIgnoreCase) ? x : int.Parse(body);
        return sign == '-' ? -mag : mag;
    }

    internal static string NormaliseKeyword(string raw) =>
        // Collapse multi-word "first strike" / "double strike"; preserve casing
        // canonical to engine ("First strike" matches CombatAbilities check).
        raw.ToLowerInvariant() switch
        {
            "first strike" => "First strike",
            "double strike" => "Double strike",
            _ => char.ToUpperInvariant(raw[0]) + raw[1..].ToLowerInvariant(),
        };

    /// <summary>Layer 7c pump-this-creature effect, EOT.</summary>
    private sealed class GlobalPumpEffect : ContinuousEffect
    {
        private readonly Permanent _target;
        private readonly int _p, _t;
        public GlobalPumpEffect(Permanent target, int p, int t)
        { _target = target; _p = p; _t = t; Tracks(_target); }
        public override Layer Layer => Layer.PT_Modify;
        public override bool ExpiresAtEndOfTurn => true;
        public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);
        public override void Apply(CreatureCharacteristics chars)
        { chars.Power += _p; chars.Toughness += _t; }
    }

    // PumpUntilEndOfTurnEffect + GrantKeywordUntilEndOfTurnEffect moved to
    // Majik.Core.Effects/UntilEndOfTurnEffects.cs so the composer's
    // anaphoric-rider layer can reuse them.
}
