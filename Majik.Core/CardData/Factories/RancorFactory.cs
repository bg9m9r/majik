using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>CR 613.1f, 613.4c and 603.10a — an Aura that grants +2/+0 and trample
/// and returns to its owner's hand when it goes to a graveyard from the battlefield.</summary>
[CardName("Rancor")]
public static class RancorFactory
{
    public const string CardName = "Rancor";
    public const string Slug = "rancor";
    public const string Cost = "{G}";
    public const int PowerBoost = 2;
    public const int ToughnessBoost = 0;

    /// <summary>Printed oracle text — kept for documentation parity.</summary>
    public const string OracleText =
        "Enchant creature\n" +
        "Enchanted creature gets +2/+0 and has trample.\n" +
        "When this Aura is put into a graveyard from the battlefield, return " +
        "it to its owner's hand.";

    /// <summary>Granted keyword on the enchanted creature: Trample
    /// (CR 702.19).</summary>
    public static readonly IReadOnlyList<string> GrantedKeywords =
        new[] { "Trample" };

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    public static Enchantment Create(CardBuildContext ctx)
    {
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static source =>
            PtEffects.AttachedBoost(source, PowerBoost, ToughnessBoost, GrantedKeywords));
        return card;
    }

    public static Enchantment Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Enchantment)CardDefinitionFactory.Build(Definition, owner);
        // The trigger looks back to the battlefield (CR 603.10a). The effect
        // resolves in the current game and moves only the original graveyard object (CR 400.7).
        var returnToHand = new MoveThisCardFromGraveyardEffect(
            "Return this Aura to its owner's hand.", SelfDestination.Hand);
        card.AddAbility(new TriggeredAbility(card, owner, Triggers.OnDies(card),
            effects: [returnToHand], activeZones: [ZoneType.Battlefield]));
        return card;
    }

    /// <summary>
    /// Build the cast-time <see cref="SpellDefinition"/> for Rancor —
    /// "Enchant creature" → a single creature target (CR 702.5b / 303.4c). On
    /// resolution the Rancor enters the battlefield already attached to the
    /// chosen creature (CR 303.4f).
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
            predicate: p => p.HasType(CardType.Creature));
    }
}
