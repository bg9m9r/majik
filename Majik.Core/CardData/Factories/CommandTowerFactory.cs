using System;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Command Tower (Commander 2011 + many reprints).
/// Oracle text (verified against Scryfall 2026-06-02):
///   "{T}: Add one mana of any color in your commander's color identity."
///
/// <para>
/// The Land shell (identity / owner / controller) is declared declaratively
/// in <c>Majik.Core/CardData/Cards/command-tower.json</c> and materialized
/// via <see cref="CardDefinitionFactory"/>, the same posture as
/// <see cref="CityOfBrassFactory"/> and <see cref="ManaConfluenceFactory"/>.
/// The any-colour mana abilities are attached on top in C# because the
/// data-only <see cref="ManaAbilityDefinition"/> schema only carries a
/// <c>Produces</c> string — it cannot express a five-colour any-colour
/// fan-out. The JSON therefore declares no mana abilities; this factory
/// adds them.
/// </para>
///
/// ## The "commander's color identity" clause
/// <see cref="CommanderIdentityMana"/> is the one mechanism for the clause
/// (CR 903.4, 106.5): one mana ability for each colour, usable only while
/// that colour is in the combined colour identity of its controller's
/// commanders. With no commander, as in any game that is not Commander, the
/// land adds no mana. There is no {C} mode: "any color" never matches
/// colourless mana (CR 105.1).
/// </summary>
[CardName("Command Tower")]
public static class CommandTowerFactory
{
    public const string CardName = "Command Tower";
    public const string Slug = "command-tower";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>Construct Command Tower owned and controlled by
    /// <paramref name="owner"/>.</summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);

        // {T}: Add one mana of any color in your commander's color identity.
        CommanderIdentityMana.AddTo(land, owner);

        return land;
    }
}
