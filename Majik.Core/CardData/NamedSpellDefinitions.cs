using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

namespace Majik.Core.CardData;

/// <summary>
/// The name -> spell-definition dispatch (issue 3617, option A). A
/// <c>[CardName]</c> factory for an instant or sorcery opts in by declaring
/// <c>public static SpellDefinition Definition(SpellBindContext ctx)</c>;
/// <c>Majik.Core.SourceGen.NamedSpellDefinitionGenerator</c> builds the
/// table. <see cref="ScryfallCardFactory.LookupSpellDefinition"/> consults it.
///
/// <para>
/// The context carries the game's live subsystems (stack, zones, event bus,
/// triggers, continuous effects, replacements), the card being cast and the
/// game's players, all supplied by the cast path in a real game. State that
/// belongs to the moment of resolution (turn state, active player, the
/// resolving player's agent) is read from the <see cref="ResolutionContext"/>
/// the effect runs with, or, for a factory that takes it as a callback, from
/// <see cref="LiveResolution"/>; never captured at build time.
/// </para>
/// </summary>
public static partial class NamedSpellDefinitions
{
    /// <summary>The card names with a factory spell definition.</summary>
    public static IReadOnlyCollection<string> Names => Generated.Keys;

    /// <summary>The factory definition for <paramref name="name"/>, if one is declared.</summary>
    public static bool TryGet(string name, out Func<SpellBindContext, SpellDefinition> definition)
    {
        if (!string.IsNullOrEmpty(name) && Generated.TryGetValue(name, out var d))
        {
            definition = d;
            return true;
        }
        definition = null!;
        return false;
    }

    /// <summary>The card names whose factory builder is adapted (#3847).</summary>
    public static IReadOnlyCollection<string> AdaptedNames => Adapted.Keys;

    /// <summary>
    /// #3847 — the definition a factory declares as <c>BuildSpellDefinition</c>
    /// or <c>BuildDefinition</c> without a <c>Definition(SpellBindContext)</c>,
    /// called with the bind context's services by the generator. It ranks
    /// below a template that accounts for the card's whole text (those
    /// templates carry the engine's later fixes, and a card proved through
    /// one keeps it) and above none: it is how a card whose text no template
    /// fully covers (#3538) stays castable with its whole behaviour. The
    /// function returns null when the context lacks a service the builder
    /// requires (a bind outside a game), so the caller tries the next path.
    /// </summary>
    public static bool TryGetAdapted(string name, out Func<SpellBindContext, SpellDefinition> definition)
    {
        if (!string.IsNullOrEmpty(name) && Adapted.TryGetValue(name, out var d))
        {
            definition = d;
            return true;
        }
        definition = null!;
        return false;
    }
}

/// <summary>
/// The resolution a spell definition is running in, for factories whose
/// builders take callbacks (a turn-state reader, an agent selector, a
/// player list) rather than reading the <see cref="ResolutionContext"/>
/// themselves. <see cref="Attach"/> prepends an effect that records the
/// context as resolution starts (CR 608.2), so the callbacks read the live
/// game at resolution.
/// </summary>
public sealed class LiveResolution
{
    /// <summary>The context of the resolution in progress; null before the spell resolves.</summary>
    public ResolutionContext? Current { get; private set; }

    /// <summary>The live game at resolution, when the resolver supplied one.</summary>
    public GameContext? Game => Current?.Game;

    /// <summary>The live turn state at resolution.</summary>
    public TurnState? TurnState => Current?.Game?.TurnState;

    /// <summary>
    /// <paramref name="definition"/> with an effect first in its list that
    /// records the resolution context into <paramref name="live"/>.
    /// </summary>
    public static SpellDefinition Attach(SpellDefinition definition, LiveResolution live) =>
        definition with
        {
            EffectFactory = p =>
            {
                var effects = definition.EffectFactory(p);
                var all = new List<IEffect>(effects.Count + 1) { new Capture(live) };
                all.AddRange(effects);
                return all;
            },
        };

    private sealed class Capture(LiveResolution live) : IEffect
    {
        public string Description => "";

        public ValueTask ExecuteAsync(ResolutionContext ctx)
        {
            live.Current = ctx;
            return ValueTask.CompletedTask;
        }
    }
}
