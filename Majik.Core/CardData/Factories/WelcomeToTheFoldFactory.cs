using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Welcome to the Fold (Eldritch Moon, {2}{U}{U}).
///
/// Sorcery. Oracle text (verified against Scryfall 2026-06-16):
///   "Madness {X}{U}{U} (If you discard this card, discard it into exile. When
///    you do, cast it for its madness cost or put it into your graveyard.)
///    Gain control of target creature if its toughness is 2 or less. If this
///    spell's madness cost was paid, instead gain control of that creature if
///    its toughness is X or less."
///
/// The madness cost is the only cost on this spell that supplies X. Casting
/// it normally leaves X null. A copy keeps that choice (CR 707.10).
/// </summary>
[CardName("Welcome to the Fold")]
public static class WelcomeToTheFoldFactory
{
    public const string CardName = "Welcome to the Fold";

    /// <summary>JSON slug for the embedded base-shape definition.</summary>
    public const string Slug = "welcome-to-the-fold";

    /// <summary>Printed (non-madness) toughness gate (CR 702.35c).</summary>
    public const int PrintedToughnessGate = 2;

    /// <summary>Materialise the Sorcery card shape from the embedded JSON
    /// definition. Resolve behaviour is built on demand via
    /// <see cref="BuildSpellDefinition"/>, mirroring
    /// <see cref="HelpingHandFactory"/>.</summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var built = CardDefinitionFactory.Build(definition, owner);
        if (built is not Sorcery card)
        {
            throw new InvalidOperationException(
                $"Expected '{CardName}' to materialise as a Sorcery but got "
                + $"'{built.GetType().Name}'.");
        }

        return card;
    }

    /// <summary>
    /// Build the resolve-time "gain control of target creature if its toughness
    /// is 2 or less; if this spell's madness cost was paid, instead if its
    /// toughness is X or less" <see cref="SpellDefinition"/>. A normal cast uses the printed threshold.
    /// </summary>
    /// <param name="caster">Spell controller — the player who gains control.</param>
    /// <param name="resolver">Maps the agent-supplied raw target token to the
    /// live engine object. Pass <c>o =&gt; o</c> for tests that hand cards
    /// directly.</param>
    /// <param name="effects">Live per-game continuous-effects service the control
    /// change registers on (CR 613.2). Required — with none, the spell can't
    /// install the control change.</param>
    public static SpellDefinition BuildSpellDefinition(
        Player caster,
        Func<object, object> resolver,
        ContinuousEffectsService effects)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(effects);

        return Build(caster, resolver, effects);
    }

    /// <summary>
    /// The spell in a game (CR 608.2). The control change registers on the
    /// resolving game's continuous effects (CR 613.2).
    /// </summary>
    public static SpellDefinition Definition(SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Build(ctx.Caster, ctx.Resolver, ctx.Effects);
    }

    private static SpellDefinition Build(
        Player caster,
        Func<object, object> resolver,
        ContinuousEffectsService? built)
    {
        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Creature(), BotIntent.Removal),
            },
            EffectFactory: chosen => new IEffect[]
            {
                new Effect(
                    $"{CardName}: gain control of target creature within the (madness-X-widened) toughness gate",
                    rc =>
                    {
                        // Outside a game there is nothing to register the
                        // control change on.
                        if (ResolvingGame.Effects(rc, built) is { } effects)
                            Resolve(chosen.Caster ?? caster, chosen, resolver, effects);
                        return ValueTask.CompletedTask;
                    }),
            });
    }

    /// <summary>CR 702.35c. The resolving spell owns its chosen madness X.</summary>
    public static void Resolve(
        Player caster,
        ChosenSpellParams chosen,
        Func<object, object> resolver,
        ContinuousEffectsService effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        if (chosen.Targets.Count == 0 || chosen.Targets[0].Count == 0) return;

        var gate = chosen.X ?? PrintedToughnessGate;
        var live = resolver(chosen.Targets[0][0]);

        // CR 608.2b — illegal-on-resolution checks: must still be a creature on
        // the battlefield. "if its toughness is N or less" (CR 702.35c) reads
        // the creature's effective toughness (CR 208.3).
        if (live is not Permanent creature || !creature.IsEffectivelyCreature()) return;
        if (creature.Zone != ZoneType.Battlefield) return;
        if (creature.GetEffectiveToughness() > gate) return;

        // CR 613.2 — permanent (Mind-Control-style) control change. Same
        // primitive ControlSpellFactory.GainControlSpell installs.
        effects.Register(ControlEffects.Gain(creature, caster));
    }
}
