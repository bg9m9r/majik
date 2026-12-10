using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Borrowed Time (Murders at Karlov Manor, {2}{W}).
///
/// Enchantment. Oracle text (verified against Scryfall 2026-06-02):
///   "When this enchantment enters, exile target nonland permanent an
///    opponent controls until this enchantment leaves the battlefield."
///
/// The enters ability exiles its target until this permanent leaves. The card returns
/// immediately under its owner's control (CR 610.3, 610.3c).
/// </summary>
[CardName("Borrowed Time")]
public static class BorrowedTimeFactory
{
    public const string CardName = "Borrowed Time";
    public const string Slug = "borrowed-time";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Build Borrowed Time from its embedded definition.
    /// </summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    /// <summary>
    /// Register the enters ability with <paramref name="triggers"/> when supplied.
    /// </summary>
    public static Enchantment Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var built = CardDefinitionFactory.Build(Definition, owner);
        if (built is not Enchantment card)
        {
            throw new InvalidOperationException(
                $"Expected '{CardName}' to materialise as an Enchantment but got "
                + $"'{built.GetType().Name}'.");
        }
        card.SetOwner(owner);
        card.SetController(owner);

        // Register the enters ability built from the card definition.
        if (triggers != null)
        {
            foreach (var ability in card.Abilities.OfType<ITriggeredAbility>())
            {
                triggers.RegisterTriggeredAbility(ability);
            }
        }

        return card;
    }
}
