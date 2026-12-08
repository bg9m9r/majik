using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Path to Exile (Conflux, {W}).
///
/// Instant. Oracle text:
///   "Exile target creature. Its controller may search their library for a
///    basic land card, put that card onto the battlefield tapped, then
///    shuffle their library."
///
/// ## Implementation
///
/// Exile (CR 701.13) and the search (CR 701.23) resolve through
/// <see cref="Majik.Core.Zones.LandSearchRider"/>: the exiled creature's
/// controller may search for a basic land card, which enters tapped.
///
/// ## Deferred (v1 gaps)
/// - <b>Reveal-on-find</b>: tutor effects in this engine don't yet emit
///   a reveal event for the picked card. Cosmetic for engine purposes.
/// - <b>Illegal-target fizzle</b>: handled by <see cref="SpellCastFlow"/>
///   at resolution-time target legality (CR 608.2b); if all targets are
///   illegal the spell does nothing, including no tutor.
/// </summary>
[CardName("Path to Exile")]
public static class PathToExileFactory
{
    public const string CardName = "Path to Exile";
    public const string PrintedManaCost = "{W}";

    /// <summary>CardDef DSL — card shape only. Exile-and-tutor body lives
    /// in <see cref="BuildSpellDefinition"/>.</summary>
    public static CardDef Define() => CardDef.Instant(CardName, PrintedManaCost);

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>
    /// Build the <see cref="SpellDefinition"/> used when Path to Exile is
    /// cast. Single 1..1 "target creature" request; on resolution the
    /// targeted creature is exiled (CR 701.21) and its controller is
    /// offered the basic-land tutor (CR 701.19a).
    /// </summary>
    /// <param name="resolver">Target resolver supplied by the caller's
    /// <see cref="GameContext"/> (chosen target → live game object).</param>
    public static SpellDefinition BuildSpellDefinition(
        Func<object, object> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Creature()),
            },
            EffectFactory: chosen =>
            {
                var raw = resolver(chosen.Targets[0][0]);
                return new IEffect[]
                {
                    new Effect("Path to Exile: exile target creature + basic-land tutor", async ctx =>
                    {
                        // CR 205.1b / 613.1d — a creature by current type (#4348).
                        if (raw is not Permanent target || !target.IsEffectivelyCreature()) return;
                        if (target.Zone != ZoneType.Battlefield) return; // illegal at resolution

                        // CR 701.13 — exile, then "its controller may search
                        // their library for a basic land card, put that card
                        // onto the battlefield tapped, then shuffle".
                        await (Majik.Core.Zones.LandSearchRider.BasicLandCard with { EntersTapped = true })
                            .ExileThenSearchAsync(ctx, target, CardName)
                            .ConfigureAwait(false);
                    }),
                };
            });
    }
}
