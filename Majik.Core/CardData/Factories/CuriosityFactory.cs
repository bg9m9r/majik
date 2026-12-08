using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Curiosity (Tempest, {U}).
///
/// Enchantment — Aura. Oracle text:
///   "Enchant creature
///    Whenever enchanted creature deals damage to an opponent, you may
///    draw a card."
///
/// ## Shape source
/// Card identity (name, {U}, Enchantment — Aura, blue) is loaded from
/// <c>Majik.Core/CardData/Cards/curiosity.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/>. The granted trigger is attached in code
/// below — the JSON ability schema expresses neither a damage-to-an-opponent
/// trigger nor an optional draw, so it is hand-rolled here (same posture as
/// <see cref="CombatResearchFactory"/>, the closest analogue).
///
/// ## Implemented (v1)
/// - Enchantment — Aura at {U}; ETB-attach plumbing via the standard
///   <see cref="AuraSpellDefinitionBuilder"/> path (<see cref="BuildSpellDefinition"/>;
///   "Enchant creature" — CR 702.5b).
/// - <b>Granted trigger (CR 603.1)</b>: "Whenever enchanted creature deals
///   damage to an opponent, you may draw a card." Unlike Combat Research's
///   trigger this fires on <b>any</b> damage — combat, spell, or ability — so
///   it binds the parent <see cref="DamageDealtEvent"/> rather than
///   <see cref="CombatDamageDealtEvent"/>. The condition matches when:
///     (1) the damage source is the currently-enchanted creature
///         (<see cref="Permanent.AttachedTo"/>, read dynamically), AND
///     (2) the damage target is a <b>player</b> who is an <b>opponent</b> of
///         Curiosity's controller, i.e. a non-null
///         <see cref="DamageDealtEvent.TargetPlayer"/> who is not that
///         controller (CR 109.1 / "opponent" = any other player; same opponent
///         check shape <see cref="AngrathsMaraudersFactory"/> uses).
///   The trigger is Curiosity's own (not granted), so "you" and "an
///   opponent" mean Curiosity's controller (CR 109.5).
/// - <b>"You may" (CR 603.5)</b>: the controller's agent is asked yes/no as
///   the trigger resolves (<see cref="TriggeredAbility.OptionalPrompt"/>).
///
/// ## Deferred (v1 gaps)
/// - None. Curiosity is fully expressible: the only departures from Combat
///   Research are the broader (any-damage) trigger event and the optional
///   draw, both of which the engine already supports.
/// </summary>
[CardName("Curiosity")]
public static class CuriosityFactory
{
    public const string CardName = "Curiosity";

    public static readonly IReadOnlyList<string> OracleText = new[]
    {
        "Enchant creature",
        "Whenever enchanted creature deals damage to an opponent, you may draw a card.",
    };

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("curiosity");

    /// <summary>"You may draw a card" (CR 603.5): asked of Curiosity's
    /// controller as the trigger resolves.</summary>
    private static readonly OptionalTriggerPrompt DrawPrompt =
        new("Curiosity: draw a card?", BotIntent.Draw);

    /// <summary>
    /// Construct Curiosity with its trigger. The trigger is Curiosity's own,
    /// not granted to the creature, so "you" and "an opponent" are read from
    /// Curiosity's controller (CR 109.5, 603.3a), whoever controls the
    /// enchanted creature: Curiosity on an opponent's creature triggers when
    /// that creature damages one of your opponents, and you draw.
    /// </summary>
    public static Enchantment Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Enchantment)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        Player You() => card.Controller ?? owner;

        // CR 119.1: "deals damage", not "combat damage", so the parent
        // DamageDealtEvent.
        var drawEffect = Effect.WithContext(
            $"{CardName}: enchanted creature dealt damage to an opponent; you may draw a card",
            _ => DrawOne(You()));

        var damageTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<DamageDealtEvent>((e, _) =>
            {
                var targetPlayer = e.TargetPlayer;
                if (targetPlayer == null) return false;
                var enchanted = card.AttachedTo;
                if (enchanted == null || !ReferenceEquals(e.SourceCard, enchanted)) return false;
                // CR 102.2: an opponent of Curiosity's controller.
                return !ReferenceEquals(targetPlayer, You());
            }),
            effects: new IEffect[] { drawEffect },
            activeZones: new[] { ZoneType.Battlefield },
            optionalPrompt: DrawPrompt);

        card.AddAbility(damageTrigger);

        return card;
    }

    /// <summary>
    /// Build the cast-time <see cref="SpellDefinition"/> for Curiosity. The
    /// printed "Enchant creature" line (CR 702.5b) makes any creature a legal
    /// target. Filters the supplied battlefield to creatures. CR 303.4f — on
    /// resolve, the aura enters the battlefield already attached to the chosen
    /// target.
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
            predicate: p => p != null && p.HasType(CardType.Creature));
    }

    /// <summary>
    /// Draw a single card for <paramref name="player"/> via raw library → hand
    /// zone moves. Empty-library halts the draw and stamps
    /// <see cref="Player.MarkTriedToDrawFromEmptyLibrary"/> so the SBA loop
    /// notes the loss condition (CR 704.5b / 120.3). Mirrors
    /// <see cref="CombatResearchFactory"/>'s simple-draw shape.
    /// </summary>
    private static void DrawOne(Player player)
    {
        var top = player.Zones.Library.GetCards().FirstOrDefault();
        if (top == null)
        {
            player.MarkTriedToDrawFromEmptyLibrary();
            return;
        }
        Fx.CompleteDraw(player, top);
    }
}
