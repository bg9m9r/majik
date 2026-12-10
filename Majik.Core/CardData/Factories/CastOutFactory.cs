using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Cast Out (Hour of Devastation, {3}{W}).
///
/// Enchantment. Oracle text:
///   "Flash
///    When this enchantment enters, exile target nonland permanent an
///    opponent controls until this enchantment leaves the battlefield.
///    Cycling {W} ({W}, Discard this card: Draw a card.)"
///
/// ## Implemented (v1)
/// - <b>Enchantment {3}{W}</b>. Owner / controller wired.
/// - <b>Flash</b> (CR 702.8) — <see cref="KeywordAbility"/> marker; the
///   spell-casting rules consult the marker to allow casting at instant
///   speed.
/// The enters ability exiles its target until this permanent leaves. The card returns
/// immediately under its owner's control (CR 610.3, 610.3c).
/// - <b>Cycling {W}</b> (CR 702.32) — routed through the shared
///   <see cref="CyclingFactory.Build"/> primitive with cycle cost
///   <see cref="ManaCostCost"/>("{W}"). The primitive attaches the
///   <see cref="ActivatedAbility"/> + a "Cycling" <see cref="KeywordAbility"/>
///   marker, layers the <see cref="DiscardSelfCost"/> hand-zone gate
///   (CR 702.32a), and on resolve publishes
///   <see cref="CardCycledEvent"/> for any "Whenever a player cycles"
///   triggers (CR 702.32d).
/// </summary>
[CardName("Cast Out")]
public static class CastOutFactory
{
    public const string CardName = "Cast Out";
    public const string PrintedManaCost = "{3}{W}";
    public const string CyclingManaCost = "{W}";
    public const string Slug = "cast-out";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Build Cast Out with its enters ability, flash and cycling.
    /// </summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    /// <summary>
    /// Register the enters ability with <paramref name="triggers"/> when supplied.
    /// Cycling publishes <see cref="CardCycledEvent"/> when an event bus is supplied.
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

        // CR 702.8 — Flash. Allows casting at instant speed.
        card.AddAbility(new KeywordAbility("Flash", card, owner));

        // Register the enters ability built from the card definition.
        if (triggers != null)
        {
            foreach (var ability in card.Abilities.OfType<ITriggeredAbility>())
            {
                triggers.RegisterTriggeredAbility(ability);
            }
        }

        // CR 702.32 — Cycling {W}. Routed through the shared primitive;
        // the DiscardSelfCost hand-zone gate (CR 702.32a) + CardCycledEvent
        // publish (CR 702.32d) are appended automatically.
        CyclingFactory.Build(card, new ManaCostCost(CyclingManaCost), eventBus);

        return card;
    }
}
