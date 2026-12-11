using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Primitives;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Cling to Dust (Theros Beyond Death, {B}).
///
/// Instant. Oracle text:
///   "Exile target card from a graveyard. If it was a creature card, you
///    gain 3 life. Otherwise, you draw a card.
///    Escape—{3}{B}, Exile five other cards from your graveyard."
///
/// One target, a card in any graveyard (CR 115.1). On resolution it is
/// exiled (CR 701.13); whether "it was a creature card" is read from the
/// card as it last was in the graveyard (CR 608.2h).
///
/// ## Escape (CR 702.138)
///
/// The escape cost is read from the printed text
/// (<see cref="PrintedCastCostParser.Escape"/>) and offered as a cast from
/// the graveyard; <see cref="BuildAlternativeCost"/> builds the same cost for
/// a caller that names it. Escape changes how the spell is cast, not what it
/// does.
/// </summary>
[CardName("Cling to Dust")]
public static class ClingToDustFactory
{
    public const string CardName = "Cling to Dust";
    public const string PrintedManaCost = "{B}";

    /// <summary>CR 702.138 — printed Escape mana cost: {3}{B}.</summary>
    public const string EscapeManaCost = "{3}{B}";

    /// <summary>CR 702.138a — Escape rider: exile five OTHER cards from
    /// your graveyard.</summary>
    public const int EscapeExileCount = 5;

    /// <summary>"If it was a creature card, you gain 3 life."</summary>
    public const int LifeGained = 3;

    /// <summary>
    /// CR 702.138 — Cling to Dust's printed Escape alt-cost ({3}{B},
    /// exile five OTHER graveyard cards).
    /// </summary>
    public static EscapeAlternativeCost BuildAlternativeCost() =>
        new(ValueObjects.ManaCost.Parse(EscapeManaCost), EscapeExileCount);

    /// <summary>
    /// Build a Cling to Dust instant owned by <paramref name="owner"/>.
    /// Card shape only; the bound <see cref="SpellDefinition"/> is built
    /// on demand via <see cref="BuildSpellDefinition"/>.
    /// </summary>
    public static Instant Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Instant(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the resolve-time <see cref="SpellDefinition"/> for Cling to
    /// Dust: one "target card in a graveyard".
    /// </summary>
    /// <param name="caster">Spell controller: gains the life or draws.</param>
    /// <param name="resolver">Target resolver from the caller's
    /// <see cref="GameContext"/> (chosen target to live game object).</param>
    public static SpellDefinition BuildSpellDefinition(
        Player caster,
        Func<object, object> resolver)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target card in a graveyard"), BotIntent.Removal),
            },
            EffectFactory: p => new[] { BuildEffect(caster, p, resolver) });
    }

    private static IEffect BuildEffect(
        Player caster,
        ChosenSpellParams p,
        Func<object, object> resolver) =>
        new Effect("Cling to Dust — exile target card from a graveyard; gain 3 life if it was a creature card, otherwise draw a card", async rc =>
        {
            if (p.Targets.Count == 0 || p.Targets[0].Count == 0) return;
            if (resolver(p.Targets[0][0]) is not ICard card) return;

            // CR 608.2b — the target is illegal once it has left the
            // graveyard: the spell does nothing.
            if (card.Zone != ZoneType.Graveyard) return;

            // CR 608.2h — "if it was a creature card": as it last was in the
            // graveyard, read before the move.
            var wasCreature = CurrentTypes.HasType(card, CardType.Creature);

            await OracleSpellBinder.MoveToExileAsync(card, rc).ConfigureAwait(false);

            if (wasCreature) Fx.GainLife(caster, LifeGained);
            else Fx.DrawCards(caster, 1);
        });
}
