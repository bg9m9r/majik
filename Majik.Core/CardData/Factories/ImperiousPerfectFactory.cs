using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Imperious Perfect — {2}{G} Creature — Elf Warrior 2/2.
///   "Other Elves you control get +1/+1.
///    {G}, {T}: Create a 1/1 green Elf Warrior creature token."
/// </summary>
[CardName("Imperious Perfect")]
public static class ImperiousPerfectFactory
{
    public const string CardName = "Imperious Perfect";
    public const string Slug = "imperious-perfect";
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.Lord(card, CardSubtype.Elf, power: 1, toughness: 1));
        return card;
    }

    /// <summary>The card with no game: the static ability applies to nothing.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);
        Permanent abilitySource = card;

        var token = Effect.WithContext(
            $"{CardName}: create a 1/1 green Elf Warrior creature token",
            rc => CreateElfWarriorToken(rc.You(abilitySource), ResolvingGame.Zones(rc, null)));

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{G}"), AdditionalCost.Tap(card) },
            effects: new IEffect[] { token }));

        return card;
    }

    /// <summary>CR 111.4 — one 1/1 green Elf Warrior creature token.</summary>
    public static Creature CreateElfWarriorToken(Player controller, ZoneService? zoneService = null)
    {
        ArgumentNullException.ThrowIfNull(controller);

        var spec = new TokenFactory.TokenSpec(
            Name: "Elf Warrior",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Elf, CardSubtype.Warrior },
            Keywords: null,
            Colors: new[] { ManaColor.Green });

        return TokenFactory.CreateOnBattlefield(spec, controller, zoneService);
    }
}
