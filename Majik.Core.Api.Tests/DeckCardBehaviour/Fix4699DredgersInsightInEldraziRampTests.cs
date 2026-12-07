using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4699 — Dredger's Insight, which replaces Malevolent Rumble (banned in
/// Modern) in Eldrazi Ramp: "Whenever one or more artifact and/or creature
/// cards leave your graveyard, you gain 1 life." and "When this enchantment
/// enters, mill four cards. You may put an artifact, creature, or land card
/// from among the milled cards into your hand." Played with that deck's cards.
/// </summary>
public sealed class Fix4699DredgersInsightInEldraziRampTests
{
    private const string Insight = "Dredger's Insight";
    private const string Emrakul = "Emrakul, the Promised End";

    private static string[] Names(IZone zone) => zone.GetCards().Select(c => c.Name).ToArray();

    private static async Task CastInsightAsync(TestGame game, Func<IReadOnlyList<ICard>, ICard?> choose)
    {
        var insight = game.Place(game.Alice, Insight, ZoneType.Hand);
        game.AddMana(game.Alice, "1G");
        game.Script(game.Alice).QueueFromRevealed((_, eligible) => choose(eligible));
        (await game.CastAsync(game.Alice, insight)).Should().BeTrue();
        await game.ResolveAsync();
        insight.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates(Insight, 1)]
    public async Task TakingACreatureCardWithItsOwnTrigger_MovesItOutOfTheGraveyard_AndGainsALife()
    {
        var game = new TestGame(alice: new(Deck: [Emrakul, "Kozilek's Command", "Ugin, Eye of the Storms", "Utopia Sprawl", "Forest"]));
        IReadOnlyList<ICard>? offered = null;

        await CastInsightAsync(game, eligible =>
        {
            offered = eligible;
            return eligible.Single();
        });

        offered!.Select(c => c.Name).Should().Equal(Emrakul);
        Names(game.Alice.Zones.Hand).Should().Equal(Emrakul);
        Names(game.Alice.Zones.Graveyard).Should().BeEquivalentTo("Kozilek's Command", "Ugin, Eye of the Storms", "Utopia Sprawl");
        Names(game.Alice.Zones.Library).Should().Equal("Forest");
        game.Alice.LifeTotal.Should().Be(21, "a creature card left the graveyard");
    }

    [Fact]
    public async Task ItFindsTheDecksRamp_LandsAndTalismans_AndDevoidCreatures()
    {
        var game = new TestGame(alice: new(Deck: ["Eldrazi Temple", "Talisman of Impulse", "Writhing Chrysalis", "Ugin's Labyrinth"]));
        IReadOnlyList<ICard>? offered = null;

        await CastInsightAsync(game, eligible =>
        {
            offered = eligible;
            return eligible.Single(c => c.Name == "Eldrazi Temple");
        });

        offered!.Select(c => c.Name).Should().BeEquivalentTo(
            "Eldrazi Temple", "Talisman of Impulse", "Writhing Chrysalis", "Ugin's Labyrinth");
        Names(game.Alice.Zones.Hand).Should().Equal("Eldrazi Temple");
        game.Alice.LifeTotal.Should().Be(20, "a land card is neither an artifact nor a creature card");
    }

    [Fact]
    public async Task TakingAnArtifactCard_GainsALife()
    {
        var game = new TestGame(alice: new(Deck: ["Talisman of Impulse", "Forest", "Forest", "Forest"]));

        await CastInsightAsync(game, eligible => eligible.Single(c => c.Name == "Talisman of Impulse"));

        Names(game.Alice.Zones.Hand).Should().Equal("Talisman of Impulse");
        game.Alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public async Task MayDecline_NothingLeavesTheGraveyard_AndNoLifeIsGained()
    {
        var game = new TestGame(alice: new(Deck: [Emrakul, "Talisman of Impulse", "Forest", "Forest"]));

        await CastInsightAsync(game, _ => null);

        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        game.Alice.Zones.Graveyard.Count.Should().Be(4);
        game.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task TheCardTypesItMills_MakeEmrakulCheaper()
    {
        // Instant, enchantment, planeswalker and land in the graveyard: {13} less four.
        var game = new TestGame(alice: new(Deck: ["Kozilek's Return", "Utopia Sprawl", "Ugin, Eye of the Storms", "Forest"]));
        await CastInsightAsync(game, _ => null);
        var emrakul = game.Place(game.Alice, Emrakul, ZoneType.Hand);

        game.AddMana(game.Alice, "8");
        (await game.CastAsync(game.Alice, emrakul)).Should().BeFalse("eight mana is one short");
        game.Alice.EmptyManaPool();
        game.AddMana(game.Alice, "9");
        game.Script(game.Alice).QueueYesNo(false); // the milled Kozilek's Return stays where it is
        (await game.CastAsync(game.Alice, emrakul, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();

        emrakul.Zone.Should().Be(ZoneType.Battlefield);
    }
}
