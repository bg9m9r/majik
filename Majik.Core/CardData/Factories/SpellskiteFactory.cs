using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Stack;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Spellskite (New Phyrexia, {2}).
///
/// Artifact Creature — Horror 0/4. Oracle text:
///   "{U/P}: Change a target of target spell or ability to this
///    creature.
///    ({U/P} can be paid with either {U} or 2 life.)"
///
/// CR 107.4f / 118.8 — Phyrexian mana symbols may be paid with one mana
/// of the listed colour OR 2 life. CR 114.6 — changing targets.
///
/// CR 115.7b — redirect one legal position of the chosen spell or ability.
/// </summary>
[CardName("Spellskite")]
public static class SpellskiteFactory
{
    public const string CardName = "Spellskite";
    public const string PrintedManaCost = "{2}";
    public const int Power = 0;
    public const int Toughness = 4;

    /// <summary>Construct Spellskite — Artifact Creature — Horror 0/4 {2}.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Phyrexian, CardSubtype.Horror });

        // CR 301.1 / 302.1 — Artifact Creature: additively flag the
        // Artifact type so HasType-based lookups + colour identity see
        // both types (mirrors Wurmcoil Engine / Walking Ballista).
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);

        card.AddAbility(BuildRedirectAbility(card, owner, new ICost[] { new ManaCostCost("{U/P}") }));

        return card;
    }

    private static ActivatedAbility BuildRedirectAbility(
        Permanent spellskite,
        Player controller,
        ICost[] costs)
    {
        var effect = new Effect(
            $"{CardName}: change a target of target spell or ability to {CardName}",
            rc => rc.ChosenTargets is [[IStackObject target]] && rc.SourceIsStillThatPermanent(spellskite)
                ? TargetChange.RedirectOneToAsync(target, spellskite, rc) : ValueTask.CompletedTask);
        return new ActivatedAbility(
            source: spellskite,
            controller: controller,
            costs: costs,
            effects: [effect],
            targetRequests: [TargetRequest.For(TargetSpec.Target("target spell or ability"), BotIntent.Protection)]);
    }
}
