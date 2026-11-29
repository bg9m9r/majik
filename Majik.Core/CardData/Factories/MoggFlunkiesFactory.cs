using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Mogg Flunkies ({2}{R}, Creature — Goblin 3/3): "This creature can't attack
/// or block alone." The shape comes from <c>mogg-flunkies.json</c>; the
/// restriction is two markers, <see cref="CombatDeclarationRules.CantAttackAloneKeyword"/>
/// and <see cref="CombatDeclarationRules.CantBlockAloneKeyword"/>, which
/// <see cref="CombatDeclarationRules"/> enforces on every attack and block
/// declaration (CR 506.5, 508.1c, 509.1b).
/// </summary>
[CardName("Mogg Flunkies")]
public static class MoggFlunkiesFactory
{
    public const string CardName = "Mogg Flunkies";
    public const string Slug = "mogg-flunkies";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        card.AddAbility(new KeywordAbility(CombatDeclarationRules.CantAttackAloneKeyword, card, owner));
        card.AddAbility(new KeywordAbility(CombatDeclarationRules.CantBlockAloneKeyword, card, owner));
        return card;
    }
}