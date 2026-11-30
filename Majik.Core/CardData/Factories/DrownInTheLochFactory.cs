using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Spells;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Drown in the Loch (Throne of Eldraine, {U}{B}).
///
/// Instant. Oracle text:
///   "Choose one —
///     • Counter target spell with mana value less than or equal to the
///       number of cards in its controller's graveyard.
///     • Destroy target creature with mana value less than or equal to the
///       number of cards in its controller's graveyard."
///
/// CR 700.2d — modal "Choose one" spell. Each mode's target request carries
/// its <see cref="TargetRequest.ModeIndex"/>, so only the chosen mode's
/// target is asked for, and a mode with no legal target can't be chosen
/// (CR 700.2a, 601.2c).
///
/// CR 115.1 / 601.2c — the mana value limit is part of the target
/// description: only a spell or creature whose mana value is at most the
/// number of cards in its controller's graveyard is offered. CR 608.2b —
/// the limit is checked again on resolution; a target that no longer meets
/// it is illegal and the spell does nothing.
///
/// CR 701.6 — counter via <see cref="Fx.Counter"/>. CR 701.7 — destroy via
/// <see cref="OracleSpellBinder.MoveToGraveyard(ICard, ZoneMoveReason)"/>
/// with <see cref="ZoneMoveReason.Destroy"/>, which honours indestructible
/// (CR 702.12) and regeneration (CR 701.15).
/// </summary>
[CardName("Drown in the Loch")]
public static class DrownInTheLochFactory
{
    public const string CardName = "Drown in the Loch";
    public const string PrintedManaCost = "{U}{B}";

    public const int ModeCounter = 0;
    public const int ModeDestroy = 1;

    /// <summary>CR 700.2d — "Choose one" pick count.</summary>
    public const int PickCount = 1;

    /// <summary>Total number of printed modes.</summary>
    public const int TotalModes = 2;

    public static Instant Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Instant(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>Printed mode labels, in oracle order.</summary>
    public static IReadOnlyList<string> Modes => new[]
    {
        "Counter target spell with mana value less than or equal to the number of cards in its controller's graveyard.",
        "Destroy target creature with mana value less than or equal to the number of cards in its controller's graveyard.",
    };

    /// <summary>Whether <paramref name="card"/>'s mana value is at most the
    /// number of cards in its controller's graveyard.</summary>
    public static bool WithinItsControllersGraveyard(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var controller = card.Controller ?? card.Owner;
        var limit = controller?.Zones.Graveyard.Count ?? 0;
        var manaValue = card is Card concrete ? concrete.ManaCostValue.TotalValue : 0;
        return manaValue <= limit;
    }

    /// <summary>
    /// Build the SpellDefinition for Drown in the Loch. The caller
    /// resolves targets through <paramref name="targetResolver"/>
    /// (chosen target → live game object).
    /// </summary>
    public static SpellDefinition BuildDefinition(
        Player caster,
        Func<object, object> targetResolver,
        Majik.Core.Stack.Stack? stack)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(targetResolver);

        var targetRequests = new[]
        {
            new TargetRequest(
                "target spell with mana value less than or equal to the number of cards in its controller's graveyard",
                MinTargets: 1,
                MaxTargets: 1,
                LegalCandidates: Array.Empty<object>(),
                Intent: BotIntent.Counter,
                CandidateGatherer: ctx => ctx.Stack.GetAll()
                    .OfType<ISpell>()
                    .Where(s => WithinItsControllersGraveyard(s.Card))
                    .Cast<object>()
                    .ToList(),
                ModeIndex: ModeCounter),
            new TargetRequest(
                "target creature with mana value less than or equal to the number of cards in its controller's graveyard",
                MinTargets: 1,
                MaxTargets: 1,
                LegalCandidates: Array.Empty<object>(),
                Intent: BotIntent.Removal,
                CandidateGatherer: ctx => ctx.AllPlayers
                    .SelectMany(p => p.Zones.Battlefield.GetCards())
                    .Where(c => c.HasType(CardType.Creature) && WithinItsControllersGraveyard(c))
                    .Cast<object>()
                    .ToList(),
                ModeIndex: ModeDestroy),
        };

        return new SpellDefinition(
            Modes: Modes,
            HasVariableX: false,
            TargetRequests: targetRequests,
            ModeIntents: new[]
            {
                BotIntent.Counter,
                BotIntent.Removal,
            },
            EffectFactory: p =>
            {
                var indices = p.ModeIndexes is { Count: > 0 } list
                    ? list
                    : (p.ModeIndex.HasValue ? new[] { p.ModeIndex.Value } : Array.Empty<int>());

                var effectsOut = new List<IEffect>();
                var seen = new HashSet<int>();
                foreach (var raw in indices)
                {
                    if (raw < 0 || raw >= TotalModes) continue;
                    if (!seen.Add(raw)) continue;       // CR 700.2d — each mode at most once
                    if (seen.Count > PickCount) break;  // CR 700.2d — pick count cap

                    switch (raw)
                    {
                        case ModeCounter:
                            effectsOut.Add(BuildCounterEffect(p, targetResolver, stack));
                            break;
                        case ModeDestroy:
                            effectsOut.Add(BuildDestroyEffect(p, targetResolver));
                            break;
                    }
                }
                return effectsOut;
            });
    }

    private static object? Target(ChosenSpellParams p, int mode, Func<object, object> resolver)
    {
        if (p.Targets.Count <= mode) return null;
        var slot = p.Targets[mode];
        return slot.Count == 0 ? null : resolver(slot[0]);
    }

    private static IEffect BuildCounterEffect(
        ChosenSpellParams p,
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack) =>
        Majik.Core.Abilities.Effect.WithContext("Drown in the Loch — counter target spell", rc =>
        {
            var stackInPlay = ResolvingGame.Stack(rc, stack);
            if (stackInPlay == null) return;
            if (Target(p, ModeCounter, resolver) is not ISpell spell) return;
            // CR 608.2b — the limit is checked again on resolution.
            if (!WithinItsControllersGraveyard(spell.Card)) return;
            Fx.Counter(stackInPlay, spell);
        });

    private static IEffect BuildDestroyEffect(
        ChosenSpellParams p,
        Func<object, object> resolver) =>
        Fx.Inline("Drown in the Loch — destroy target creature", () =>
        {
            if (Target(p, ModeDestroy, resolver) is not ICard creature) return;
            if (creature.Zone != ZoneType.Battlefield || !creature.HasType(CardType.Creature)) return;
            // CR 608.2b — the limit is checked again on resolution.
            if (!WithinItsControllersGraveyard(creature)) return;
            OracleSpellBinder.MoveToGraveyard(creature, ZoneMoveReason.Destroy);
        });
}
