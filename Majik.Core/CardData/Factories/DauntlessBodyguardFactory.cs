using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Dauntless Bodyguard ({W}, Creature - Human Knight 2/1):
/// "As this creature enters, choose another creature you control." and
/// "Sacrifice this creature: The chosen creature gains indestructible until end of turn."
/// The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// <para>
/// The two lines are a linked pair (CR 607.2d): the first is a replacement effect (CR 614.12) that asks
/// the controller as the creature enters and writes the choice on that object; the second reads it
/// through the source's last-known information (CR 113.7a), so a Bodyguard sacrificed as a cost
/// still finds its choice. A creature that left and came back is a new object (CR 400.7).
/// </para>
/// </summary>
[CardName("Dauntless Bodyguard")]
public static partial class DauntlessBodyguardFactory
{
    public const string CardName = "Dauntless Bodyguard";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{W}", 2, 1)
        .WithSubtypes(CardSubtype.Human, CardSubtype.Knight)
        .WithAbility(new AsEntersChoiceDef(
            ChoiceSlot.Creature,
            ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl & ObjectFilter.Other,
            "Choose another creature you control"))
        .Activated(static c => c.SacrificeSelf(), static t => { },
            EffectDef.Grant(new Affected.Linked(new LinkDef.Chosen(ChoiceSlot.Creature)), "Indestructible"));

    /// <summary>
    /// The creature chosen as <paramref name="dauntlessBodyguard"/> entered, if one was chosen and is
    /// still that object (CR 400.7), else null.
    /// </summary>
    public static Permanent? GetChosenCreature(Creature dauntlessBodyguard)
    {
        ArgumentNullException.ThrowIfNull(dauntlessBodyguard);
        if (dauntlessBodyguard.ChoicesMade?.Creature is not { } reference) return null;
        var player = dauntlessBodyguard.Owner;
        if (player?.Game is { } game) return game.TryGet(reference) as Permanent;
        return player?.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Ref == reference);
    }
}
