using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Fertile Ground (Eighth Edition / Ravnica, {1}{G}).
///
/// Enchantment — Aura. Oracle text (Scryfall, verified):
///   "Enchant land
///    Whenever enchanted land is tapped for mana, its controller adds an
///    additional one mana of any color."
///
/// ## Implementation
///
/// CR 605.1b and 605.4a. When the attached land is tapped for mana, its
/// controller immediately chooses a color and receives the bonus. The
/// factory can supply a fixed color for deterministic callers.
///
/// Card identity (Enchantment — Aura, {1}{G}, green colour indicator) is
/// loaded from <c>Majik.Core/CardData/Cards/fertile-ground.json</c> through
/// <see cref="CardDefinitionFactory"/>.
/// </summary>
[CardName("Fertile Ground")]
public static class FertileGroundFactory
{
    public const string CardName = "Fertile Ground";
    public const string Cost = "{1}{G}";

    /// <summary>Printed oracle text — kept for documentation parity.</summary>
    public const string OracleText =
        "Enchant land\n" +
        "Whenever enchanted land is tapped for mana, its controller adds " +
        "an additional one mana of any color.";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("fertile-ground");

    /// <summary>
    /// Construct Fertile Ground with its triggered mana ability attached to
    /// <see cref="Card.Abilities"/>. This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to in production — the live
    /// <see cref="TriggerManager"/> auto-registers the trigger when the Aura
    /// crosses onto the battlefield (CR 603.3), so passing a TriggerManager is
    /// only needed for eager (pre-ETB) registration in unit tests. Without this
    /// the prod dispatch built a do-nothing Aura: the bonus mana never fired
    /// because the trigger lived only on the three-arg overload (which prod
    /// never called) — the audit's MissingTrigger flag was a real bug, not a
    /// false positive. The "any color" bonus defaults to Green (Lotus Cobra
    /// deferral — no agent colour surface in the binder layer yet).
    /// </summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, triggers: null, colorPicker: null);

    /// <summary>
    /// Construct a fully-wired Fertile Ground. The triggered mana ability is
    /// attached to the card's <see cref="Card.Abilities"/> collection; when
    /// <paramref name="triggers"/> is supplied it is also registered with the
    /// <see cref="TriggerManager"/> for immediate resolution.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">Optional live trigger manager for end-to-end
    /// firing.</param>
    /// <param name="colorPicker">Optional fixed answer for the color choice.
    /// The land controller chooses when no callback is supplied.</param>
    public static Enchantment Create(Player owner, TriggerManager? triggers, Func<ManaColor>? colorPicker)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Build identity directly (NOT via Create(owner), which now delegates
        // here — that would recurse).
        var card = (Enchantment)CardDefinitionFactory.Build(Definition, owner);

        var trigger = new TriggeredManaAbility(card, owner, ManaTriggerEvent.TappedForMana,
            TriggeredManaAbility.AttachedLand,
            (_, _) => colorPicker is null ? TriggeredManaAbility.AnyColor
                : [ManaCost.OneOf(colorPicker())]);

        card.AddAbility(trigger);

        triggers?.RegisterTriggeredAbility(trigger);

        return card;
    }

    /// <summary>
    /// Build the cast-time <see cref="SpellDefinition"/> for Fertile Ground —
    /// "Enchant land" → single land target (any land). The Aura attaches to
    /// the chosen land on resolution (CR 303.4f), so when
    /// <see cref="Majik.Core.Services.StackResolver"/> moves the Aura to the
    /// battlefield the trigger's <see cref="Permanent.AttachedTo"/> gate is
    /// already populated.
    /// </summary>
    /// <param name="aura">The Fertile Ground permanent being cast.</param>
    /// <param name="battlefield">Current battlefield permanents — the
    /// candidate pool is filtered to lands.</param>
    public static SpellDefinition BuildSpellDefinition(
        Enchantment aura,
        IEnumerable<Permanent> battlefield)
    {
        ArgumentNullException.ThrowIfNull(aura);
        ArgumentNullException.ThrowIfNull(battlefield);

        // CR 702.5b — "Enchant land" restricts the legal target to any Land.
        return AuraSpellDefinitionBuilder.ForAura(
            aura,
            targetDescription: "target land",
            battlefield: battlefield,
            predicate: p => p.HasType(CardType.Land),
            intent: BotIntent.None);
    }
}
