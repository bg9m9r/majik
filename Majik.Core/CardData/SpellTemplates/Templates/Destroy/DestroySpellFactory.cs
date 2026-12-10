using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Destroy;

/// <summary>
/// Shared spell-definition shapes for "destroy" templates. Indestructible
/// (CR 702.12) and regeneration shields (CR 701.15) are now handled by
/// <see cref="OracleSpellBinder.MoveToGraveyard(Majik.Core.Cards.ICard, Majik.Core.Zones.ZoneMoveReason)"/>
/// via the explicit <see cref="Majik.Core.Zones.ZoneMoveReason.Destroy"/>
/// reason — callers below don't need to filter targets up front; the
/// binder cancels the move (or consumes a shield) on the gated branch.
/// </summary>
internal static class DestroySpellFactory
{
    internal static SpellDefinition DestroyCreatureSpell(Func<object, object> resolver) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("destroy creature", () =>
            {
                // CR 205.1b / 613.1d — a creature by current type (#4348).
                if (CurrentTypes.IsCreature(target)) OracleSpellBinder.MoveToGraveyard((Permanent)target, Majik.Core.Zones.ZoneMoveReason.Destroy);
            }) };
        });

    /// <summary>
    /// "Destroy target tapped creature." (Murderous Compulsion). The target
    /// request is the shared declarative <c>tapped_creature</c> filter
    /// (<see cref="Majik.Core.CardData.Definitions.TargetFilters.ToTargetRequest(string?, string, BotIntent, bool)"/>),
    /// so the candidate gatherer offers exactly the TAPPED battlefield creatures
    /// (any controller, CR 109.5) and the resolution re-check
    /// (<see cref="Majik.Core.CardData.Definitions.TargetFilters.Matches"/>)
    /// enforces CR 608.2b — a creature that untapped since the spell went on the
    /// stack (e.g. in its controller's untap step) fizzles cleanly. Unlike the
    /// generic <see cref="DestroyCreatureSpell"/>, which dropped the "tapped"
    /// restriction entirely, this honours the printed target filter.
    /// </summary>
    internal static SpellDefinition DestroyTappedCreatureSpell(Func<object, object> resolver) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[]
        {
            Majik.Core.CardData.Definitions.TargetFilters.ToTargetRequest(
                "tapped_creature", "destroy", BotIntent.Removal),
        },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("destroy tapped creature", () =>
            {
                // CR 608.2b — resolution-time legality re-check via the SAME
                // declarative filter the gatherer used (still a tapped creature
                // on the battlefield).
                if (Majik.Core.CardData.Definitions.TargetFilters.Matches("tapped_creature", target)
                    && target is ICard card)
                {
                    OracleSpellBinder.MoveToGraveyard(card, Majik.Core.Zones.ZoneMoveReason.Destroy);
                }
            }) };
        });

    /// <summary>
    /// Fatal Push template (v1 — base clause only, revolt deferred).
    /// Destroys target creature only if its mana value is ≤ maxCmc.
    /// The card's <see cref="Card.ManaCostValue"/> drives the CMC check (Rule 202.3).
    /// </summary>
    internal static SpellDefinition DestroyCreatureCmcLimitSpell(Func<object, object> resolver, int maxCmc) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"destroy if cmc<={maxCmc}", () =>
            {
                if (target is Permanent crt && crt.IsEffectivelyCreature()) // CR 205.1b / 613.1d (#4348)
                {
                    var cmc = crt.ManaCostValue.TotalValue;
                    if (cmc <= maxCmc) OracleSpellBinder.MoveToGraveyard(crt, Majik.Core.Zones.ZoneMoveReason.Destroy);
                }
            }) };
        });

    internal static SpellDefinition DestroyArtifactOrEnchantmentSpell(Func<object, object> resolver) =>
        DestroyArtifactOrEnchantmentSpell(resolver, artifact: true, enchantment: true);

    /// <summary>"Destroy target artifact" / "... enchantment" / "... artifact
    /// or enchantment" (CR 115.1): the request and the resolution check use
    /// exactly the printed types.</summary>
    internal static SpellDefinition DestroyArtifactOrEnchantmentSpell(
        Func<object, object> resolver, bool artifact, bool enchantment)
    {
        var label = (artifact, enchantment) switch
        {
            (true, false) => "target artifact",
            (false, true) => "target enchantment",
            _ => "target artifact or enchantment",
        };
        bool Fits(ICard c) =>
            (artifact && c.HasType(CardType.Artifact)) || (enchantment && c.HasType(CardType.Enchantment));
        return new(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(label, 1, 1)) },
            EffectFactory: p =>
            {
                var target = resolver(p.Targets[0][0]);
                return new IEffect[] { new Effect($"destroy {label[7..]}", () =>
                {
                    if (target is ICard card && Fits(card))
                        OracleSpellBinder.MoveToGraveyard(card, Majik.Core.Zones.ZoneMoveReason.Destroy);
                }) };
            });
    }

    /// <summary>
    /// "Destroy up to N target artifacts and/or enchantments." (Force of Vigor
    /// template). MinTargets = 0 so the spell is legal with no targets chosen.
    /// CR 601.2c — "up to N" allows 0 through N legal targets.
    /// </summary>
    internal static SpellDefinition DestroyUpToArtifactEnchantmentSpell(
        Func<object, object> resolver, int maxN) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[]
        {
            TargetRequest.For(TargetSpec.Target($"up to {maxN} target artifacts and/or enchantments", 0, maxN)),
        },
        EffectFactory: p =>
        {
            // Resolve all target references eagerly before returning the effect.
            var targets = p.Targets[0]
                .Select(t => resolver(t))
                .ToList();
            return new IEffect[] { new Effect($"destroy up to {maxN} artifact/enchantment", () =>
            {
                // CR 701.7, 603.10a — the targets are destroyed at the same time (#5293).
                using var together = Majik.Core.Services.ZoneService.SimultaneouslyIn(
                    targets.OfType<ICard>().Select(static c => c.Owner).OfType<Majik.Core.Players.Player>());
                foreach (var resolved in targets)
                {
                    if (resolved is ICard card
                        && (card.HasType(CardType.Artifact)
                            || card.HasType(CardType.Enchantment)))
                    {
                        OracleSpellBinder.MoveToGraveyard(card, Majik.Core.Zones.ZoneMoveReason.Destroy);
                    }
                }
            }) };
        });

    // Wrath-style sweep (CR 701.7) — destroys every creature on the
    // battlefield that the text names, whoever controls it (#4005).
    // Indestructible is honoured by MoveToGraveyard (CR 702.12b); a
    // regeneration shield replaces the destruction (CR 701.15) unless the
    // text says the creatures can't be regenerated.
    internal static SpellDefinition DestroyAllCreaturesSpell(
        Majik.Core.Players.Player caster,
        SweepDescription? who = null,
        bool cantBeRegenerated = false)
    {
        var named = who ?? SweepDescription.Every;
        var reason = cantBeRegenerated
            ? Majik.Core.Zones.ZoneMoveReason.DestroyNoRegeneration
            : Majik.Core.Zones.ZoneMoveReason.Destroy;
        return new(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: p => new IEffect[] { Effect.WithContext($"destroy all {named.Text}", ctx =>
            {
                // CR 701.7, 603.10a — they are destroyed at the same time (#5293).
                using var together = Majik.Core.Services.ZoneService.SimultaneouslyIn(caster);
                foreach (var c in named.Select(caster, p, ctx.Game?.TurnState))
                {
                    OracleSpellBinder.MoveToGraveyard(c, reason);
                }
            }) })
        {
            // #4318 — a wrath with no creature to destroy.
            WouldChangeSomething = probe => named.NamesAnyCreature(probe),
        };
    }

    // Generic wrath sweep (CR 701.7) — destroys every permanent on the
    // battlefield that the text names ("artifacts with mana value 3 or
    // less", "nonland permanents your opponents control", "artifacts,
    // creatures, and lands"), whoever controls it (#4005). Used by
    // DestroyAllPermanentsTemplate.
    internal static SpellDefinition DestroyAllPermanentsSpell(
        Majik.Core.Players.Player caster,
        SweepDescription who,
        bool cantBeRegenerated = false) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { Effect.WithContext($"destroy all {who.Text}", ctx =>
        {
            var reason = cantBeRegenerated
                ? Majik.Core.Zones.ZoneMoveReason.DestroyNoRegeneration
                : Majik.Core.Zones.ZoneMoveReason.Destroy;
            // CR 701.7, 603.10a — they are destroyed at the same time (#5293).
            using var together = Majik.Core.Services.ZoneService.SimultaneouslyIn(caster);
            foreach (var c in who.SelectPermanents(caster, p, ctx.Game?.TurnState))
            {
                OracleSpellBinder.MoveToGraveyard(c, reason);
            }
        }) })
    {
        // #4318 — nothing the text names is on the battlefield.
        WouldChangeSomething = probe => who.NamesAnyPermanent(probe),
    };

    // The same sweep over a predicate: "destroy all Plains" and the other
    // basic land types (DestroyAllBasicLandTypeTemplate).
    internal static SpellDefinition DestroyAllPermanentsSpell(
        Majik.Core.Players.Player caster,
        Func<ICard, bool> predicate,
        string label) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { new Effect($"destroy all {label}", () =>
        {
            var snap = EveryBattlefield.Permanents(caster, p).Where(predicate).ToList();
            // CR 701.7, 603.10a — they are destroyed at the same time (#5293).
            using var together = Majik.Core.Services.ZoneService.SimultaneouslyIn(caster);
            foreach (var c in snap)
            {
                OracleSpellBinder.MoveToGraveyard(c, Majik.Core.Zones.ZoneMoveReason.Destroy);
            }
        }) });

    /// <summary>
    /// "Destroy target nonblack creature", "Destroy target creature or
    /// planeswalker", "Destroy target permanent an opponent controls": the
    /// request's <paramref name="label"/> is the printed target phrase
    /// (CR 115.1), so the engine's pool and the resolution recheck (CR 608.2b,
    /// stamped from the description) honour its colour, type, controller and
    /// mana value words.
    /// </summary>
    internal static SpellDefinition DestroyTargetSpell(
        Func<object, object> resolver, string label, Func<ICard, bool> filter) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(label, 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("destroy target", () =>
            {
                if (target is ICard card && filter(card)) OracleSpellBinder.MoveToGraveyard(card, Majik.Core.Zones.ZoneMoveReason.Destroy);
            }) };
        });
}
