using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players.Agents;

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
        TargetRequests: new[] { new TargetRequest("target creature", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("destroy creature", () =>
            {
                if (target is Creature c) OracleSpellBinder.MoveToGraveyard(c, Majik.Core.Zones.ZoneMoveReason.Destroy);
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
        TargetRequests: new[] { new TargetRequest("target creature", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"destroy if cmc<={maxCmc}", () =>
            {
                if (target is Creature crt)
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
            TargetRequests: new[] { new TargetRequest(label, 1, 1, Array.Empty<object>()) },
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
            new TargetRequest(
                $"up to {maxN} target artifacts and/or enchantments",
                MinTargets: 0,
                MaxTargets: maxN,
                LegalCandidates: Array.Empty<object>()),
        },
        EffectFactory: p =>
        {
            // Resolve all target references eagerly before returning the effect.
            var targets = p.Targets[0]
                .Select(t => resolver(t))
                .ToList();
            return new IEffect[] { new Effect($"destroy up to {maxN} artifact/enchantment", () =>
            {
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

    // Wrath-style sweep — destroys every creature on the caster's view of
    // the battlefield. v1 ignores indestructible and "can't be regenerated"
    // riders; the spell still binds and resolves with the load-bearing
    // effect (creatures into graveyard).
    internal static SpellDefinition DestroyAllCreaturesSpell(
        Majik.Core.Players.Player caster) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect("destroy all creatures", () =>
        {
            // Snapshot the list — we're about to mutate the zone.
            var creatures = caster.Zones.Battlefield.GetCards().OfType<Creature>().ToList();
            foreach (var c in creatures)
            {
                OracleSpellBinder.MoveToGraveyard(c, Majik.Core.Zones.ZoneMoveReason.Destroy);
            }
        }) });

    // Generic wrath sweep — destroys every permanent matching the supplied
    // predicate on the caster's view of the battlefield. Used by
    // DestroyAllPermanentsTemplate to handle "destroy all artifacts /
    // enchantments / lands / nonland permanents / permanents / [combinations]".
    internal static SpellDefinition DestroyAllPermanentsSpell(
        Majik.Core.Players.Player caster,
        Func<ICard, bool> predicate,
        string label) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect($"destroy all {label}", () =>
        {
            var snap = caster.Zones.Battlefield.GetCards().Where(predicate).ToList();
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
        TargetRequests: new[] { new TargetRequest(label, 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("destroy target", () =>
            {
                if (target is ICard card && filter(card)) OracleSpellBinder.MoveToGraveyard(card, Majik.Core.Zones.ZoneMoveReason.Destroy);
            }) };
        });
}
