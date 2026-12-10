using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Bender's Waterskin (Avatar: The Last Airbender, {3}).
///
/// Artifact. Oracle text (verified against Scryfall 2026):
///   "Untap this artifact during each other player's untap step.
///    {T}: Add one mana of any color."
///
/// ## Implemented
/// - Artifact body / identity / owner / controller built from
///   <c>Majik.Core/CardData/Cards/benders-waterskin.json</c> via
///   <see cref="CardDefinitionFactory"/>.
/// - <b>{T}: Add one mana of any color (CR 605.1, CR 106.6)</b> — modeled as
///   five <see cref="Majik.Core.Abilities.ManaAbility"/> instances (one per
///   WUBRG), carried in the JSON definition as five <c>{ "kind": "mana" }</c>
///   entries. The mana picker satisfies any single colour pip by selecting the
///   matching ability slot — the same any-colour shape
///   <see cref="ArcaneSignetFactory"/> uses. The implicit {T} self-tap is baked
///   into each mana ability's default cost path.
/// - <b>"Untap this artifact during each other player's untap step." (CR 502.1
///   + the printed static)</b>: lifecycle binder
///   <see cref="UntapsDuringOtherUntapStepsStaticEffect"/> registers an
///   extra-untap rider while the Waterskin is on the battlefield;
///   <see cref="Majik.Core.Game.TurnDriver"/>'s untap step then untaps it during
///   each non-controller's untap step too. The rider is made as the Waterskin
///   enters the battlefield and gone as it leaves (CR 611.3a).
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the shape and mana abilities; the untap
///   static needs a game.
/// </summary>
[CardName("Bender's Waterskin")]
public static class BendersWaterskinFactory
{
    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("benders-waterskin");

    /// <summary>Bender's Waterskin as a game builds it.</summary>
    public static Artifact Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        Permanent source = card;
        var eventBus = ctx.Services.EventBus;

        // "Untap this artifact during each other player's untap step."
        // CR 502.3, 611.3a.
        ctx.WhileOnBattlefield(card, () =>
        {
            var rider = new UntapsDuringOtherUntapStepsStaticEffect(source, eventBus);
            rider.Attach();
            return rider.Detach;
        });
        return card;
    }

    /// <summary>The printed shape and mana abilities, with no game to hold the
    /// untap static.</summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return (Artifact)CardDefinitionFactory.Build(Definition, owner);
    }
}
