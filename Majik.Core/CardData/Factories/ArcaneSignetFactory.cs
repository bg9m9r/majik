using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Arcane Signet (Throne of Eldraine Commander, {2}).
///
/// Artifact. Oracle text:
///   "{T}: Add one mana of any color in your commander's color identity."
///
/// ## The "commander's color identity" clause
/// <see cref="Abilities.CommanderIdentityMana"/> is the one mechanism for the
/// clause (CR 903.4, 106.5): one mana ability for each colour, usable only
/// while that colour is in the combined colour identity of its controller's
/// commanders; with no commander it adds no mana. The card data
/// (<c>Majik.Core/CardData/Cards/arcane-signet.json</c>) declares the
/// artifact and no mana ability; this factory adds them. Unlike the Ravnica
/// Signets it has no {1} in its cost.
/// </summary>
[CardName("Arcane Signet")]
public static class ArcaneSignetFactory
{
    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("arcane-signet");

    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var signet = (Artifact)CardDefinitionFactory.Build(Definition, owner);
        // {T}: Add one mana of any color in your commander's color identity.
        Abilities.CommanderIdentityMana.AddTo(signet, owner);
        return signet;
    }
}
