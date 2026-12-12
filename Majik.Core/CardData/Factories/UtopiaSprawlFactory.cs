using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>CR 614.12 and 605.4a — choose a color as this Aura enters, then give
/// the enchanted Forest's controller one additional mana of that color when they tap it for mana.</summary>
[CardName("Utopia Sprawl")]
public static class UtopiaSprawlFactory
{
    public const string CardName = "Utopia Sprawl";
    public const string Cost = "{G}";

    /// <summary>Printed oracle text — kept for documentation parity.</summary>
    public const string OracleText =
        "Enchant Forest\n" +
        "As this Aura enters, choose a color.\n" +
        "Whenever enchanted Forest is tapped for mana, its controller adds " +
        "an additional one mana of the chosen color.";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("utopia-sprawl");

    public static Enchantment Create(CardBuildContext ctx)
    {
        var card = Create(ctx.Owner);
        ChooseColorPermanentBinder.Bind(card, ctx.Services.Replacements);
        return card;
    }

    public static Enchantment Create(Player owner) =>
        Create(owner, LotusCobraFactory.DefaultColor, triggers: null);

    internal static Enchantment Create(Player owner, ManaColor chosenColor, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Enchantment)CardDefinitionFactory.Build(Definition, owner);
        var choice = ColorChoice.Declare(card, chosenColor);
        var trigger = new TappedForManaAbility(card, owner, TriggeredManaAbility.AttachedLand,
            (_, _) => [choice.SinglePip()]);
        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        return card;
    }

    /// <summary>
    /// Build the cast-time <see cref="SpellDefinition"/> for Utopia Sprawl —
    /// "Enchant Forest" → single Land-with-Forest-subtype target. The Aura
    /// attaches to the chosen Forest on resolution (CR 303.4f), so when
    /// <see cref="Majik.Core.Services.StackResolver"/> moves the Aura to the
    /// battlefield the trigger's <see cref="Permanent.AttachedTo"/> gate is
    /// already populated.
    /// </summary>
    /// <param name="aura">The Utopia Sprawl permanent being cast.</param>
    /// <param name="battlefield">Current battlefield permanents — the
    /// candidate pool is filtered to Forests.</param>
    public static SpellDefinition BuildSpellDefinition(
        Enchantment aura,
        IEnumerable<Permanent> battlefield)
    {
        ArgumentNullException.ThrowIfNull(aura);
        ArgumentNullException.ThrowIfNull(battlefield);

        // CR 702.5b / 303.4c — "Enchant Forest" restricts the legal target to
        // a Land that has the Forest subtype. AuraEnchantClauseParser only
        // recognises bare card-type nouns, so the predicate is hand-wired.
        return AuraSpellDefinitionBuilder.ForAura(
            aura,
            targetDescription: "target Forest",
            battlefield: battlefield,
            predicate: p => p.HasType(CardType.Land) && p.HasSubtype(CardSubtype.Forest),
            intent: BotIntent.None);
    }
}
