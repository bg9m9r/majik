using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>CR 303.4, 508.1c and 509.1b — the enchanted creature can't attack or block.</summary>
[CardName("Pacifism")]
public static class PacifismFactory
{
    public const string CardName = "Pacifism";
    public const string PrintedManaCost = "{1}{W}";

    public static Enchantment Create(CardBuildContext ctx)
    {
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, CombatRestriction.CannotAttack, Selector.AttachedTo);
        ctx.ContinuousEffectWhileOnBattlefield(card, CombatRestriction.CannotBlock, Selector.AttachedTo);
        return card;
    }

    public static Enchantment Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = new Enchantment(CardName, PrintedManaCost, subtypes: [CardSubtype.Aura]);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the cast-time <see cref="SpellDefinition"/> for Pacifism.
    /// "Enchant creature" — any creature on the supplied battlefield is a
    /// legal target (CR 702.5b). BotIntent.Removal signals that this is a
    /// lockdown attachment.
    /// CR 303.4f — on resolve the aura enters the battlefield already
    /// attached to the chosen target.
    /// </summary>
    public static SpellDefinition BuildSpellDefinition(
        Enchantment aura,
        IEnumerable<Permanent> battlefield)
    {
        ArgumentNullException.ThrowIfNull(aura);
        ArgumentNullException.ThrowIfNull(battlefield);

        return AuraSpellDefinitionBuilder.ForAura(
            aura,
            targetDescription: "target creature",
            battlefield: battlefield,
            predicate: static p => p.HasType(CardType.Creature),
            intent: BotIntent.Removal);
    }
}
