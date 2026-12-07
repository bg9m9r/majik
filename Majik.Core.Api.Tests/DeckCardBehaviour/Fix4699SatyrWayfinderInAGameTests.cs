using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4699 — Satyr Wayfinder, which replaces Malevolent Rumble (banned in Modern)
/// in the Yawgmoth deck: "When this creature enters, reveal the top four cards
/// of your library. You may put a land card from among them into your hand. Put
/// the rest into your graveyard."
/// </summary>
public sealed class Fix4699SatyrWayfinderInAGameTests
{
    private const string Wayfinder = "Satyr Wayfinder";
    private const string Yawgmoth = "Yawgmoth, Thran Physician";

    private static ICard In(IZone zone, string name) => zone.GetCards().First(c => c.Name == name);

    private static string[] Names(IZone zone) => zone.GetCards().Select(c => c.Name).ToArray();

    /// <summary>Put the named cards on top of the player's library, in order.</summary>
    private static void OnTop(Player p, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var c = p.Zones.Library.GetCards().First(x => x.Name == names[i]);
            p.Zones.Library.RemoveCard(c);
            p.Zones.Library.InsertCardAt(i, c);
        }
    }

    private static async Task CastAsync(TestGame game, ICard wayfinder)
    {
        game.AddMana(game.Alice, "1G");
        (await game.CastAsync(game.Alice, wayfinder)).Should().BeTrue();
        await game.ResolveAsync();
    }

    [Fact]
    public async Task Cast_RevealsExactlyFourToBothPlayers_TheChosenLandGoesToHand_TheRestToTheGraveyard()
    {
        var game = new TestGame(alice: new(Deck: ["Forest", Yawgmoth, "Swamp", "Green Sun's Zenith", "Young Wolf"]));
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);
        var revealed = game.Record<CardRevealedEvent>();
        var swamp = In(game.Alice.Zones.Library, "Swamp");
        IReadOnlyList<ICard>? offered = null;
        game.Script(game.Alice).QueueFromRevealed((_, eligible) =>
        {
            offered = eligible;
            return swamp;
        });

        await CastAsync(game, wayfinder);

        wayfinder.Zone.Should().Be(ZoneType.Battlefield);
        offered!.Select(c => c.Name).Should().BeEquivalentTo("Forest", "Swamp");
        // CR 701.20: a reveal shows the cards to every player, the land taken included.
        revealed.Select(e => e.Card.Name).Should().Equal("Forest", Yawgmoth, "Swamp", "Green Sun's Zenith");
        revealed.Should().OnlyContain(e => e.Viewers == null && e.From == ZoneType.Library);
        Names(game.Alice.Zones.Hand).Should().Equal("Swamp");
        Names(game.Alice.Zones.Graveyard).Should().BeEquivalentTo("Forest", Yawgmoth, "Green Sun's Zenith");
        Names(game.Alice.Zones.Library).Should().Equal("Young Wolf");
    }

    [Fact]
    public async Task ALandCreatureIsALandCard()
    {
        // Dryad Arbor is a land creature; Dredger's Insight and the Zenith are neither.
        var game = new TestGame(alice: new(Deck: ["Dredger's Insight", "Dryad Arbor", Yawgmoth, "Green Sun's Zenith"]));
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);
        IReadOnlyList<ICard>? offered = null;
        game.Script(game.Alice).QueueFromRevealed((_, eligible) =>
        {
            offered = eligible;
            return eligible.Single();
        });

        await CastAsync(game, wayfinder);

        offered!.Select(c => c.Name).Should().Equal("Dryad Arbor");
        Names(game.Alice.Zones.Hand).Should().Equal("Dryad Arbor");
        Names(game.Alice.Zones.Graveyard).Should().BeEquivalentTo("Dredger's Insight", Yawgmoth, "Green Sun's Zenith");
    }

    [Fact]
    public async Task MayDecline_AllFourGoToTheGraveyard()
    {
        var game = new TestGame(alice: new(Deck: ["Forest", "Swamp", "Forest", "Swamp", "Young Wolf"]));
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);
        game.Script(game.Alice).QueueFromRevealed((ICard?)null);

        await CastAsync(game, wayfinder);

        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        Names(game.Alice.Zones.Graveyard).Should().BeEquivalentTo("Forest", "Swamp", "Forest", "Swamp");
        Names(game.Alice.Zones.Library).Should().Equal("Young Wolf");
    }

    [Fact]
    public async Task NoLandAmongTheFour_AllGoToTheGraveyard()
    {
        var game = new TestGame(alice: new(Deck: [Yawgmoth, "Young Wolf", "Green Sun's Zenith", "Endurance", "Forest"]));
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);

        await CastAsync(game, wayfinder);

        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        game.Alice.Zones.Graveyard.Count.Should().Be(4);
        Names(game.Alice.Zones.Library).Should().Equal("Forest");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task AShortLibrary_RevealsWhatIsThere_AndNoOneLoses(int cards)
    {
        var game = new TestGame(alice: new(Deck: new[] { "Forest", "Young Wolf" }.Take(cards).ToArray()));
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);
        var revealed = game.Record<CardRevealedEvent>();

        await CastAsync(game, wayfinder);
        game.CheckStateBasedActions();

        revealed.Should().HaveCount(cards);
        game.Alice.Zones.Library.Count.Should().Be(0);
        (game.Alice.Zones.Hand.Count + game.Alice.Zones.Graveyard.Count).Should().Be(cards);
        game.Alice.HasLost.Should().BeFalse("revealing from an empty library is not drawing");
    }

    [Fact]
    public async Task GreenSunsZenithForTwo_PutsItOntoTheBattlefield_AndItsTriggerFires()
    {
        var game = new TestGame(alice: new(Deck: [Wayfinder, "Forest", "Forest", "Forest", "Forest", "Forest"]));
        var zenith = game.Place(game.Alice, "Green Sun's Zenith", ZoneType.Hand);
        game.AddMana(game.Alice, "2G");
        game.Script(game.Alice).QueueX(2);

        (await game.CastAsync(game.Alice, zenith)).Should().BeTrue();
        await game.ResolveAsync();

        // The Zenith shuffles itself back, so it may be among the four.
        Names(game.Alice.Zones.Battlefield).Should().Equal(Wayfinder);
        Names(game.Alice.Zones.Hand).Should().Equal("Forest");
        game.Alice.Zones.Graveyard.Count.Should().Be(3);
        game.Alice.Zones.Library.Count.Should().Be(2);
    }

    [Fact]
    public async Task TheBodyIsFodderForYawgmoth()
    {
        var game = new TestGame(alice: new(Deck: ["Forest", "Forest", "Forest", "Forest", "Swamp"]));
        var yawgmoth = (Permanent)game.Place(game.Alice, Yawgmoth);
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);
        await CastAsync(game, wayfinder);

        var sacrifice = yawgmoth.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.Any(c => c.Description.Contains("life", StringComparison.OrdinalIgnoreCase)));
        game.Script(game.Alice).QueueTargets([]);
        game.Script(game.Alice).QueueFromBattlefield(wayfinder);
        (await game.ActivateAsync(game.Alice, sacrifice)).Should().BeTrue();
        await game.ResolveAsync();

        wayfinder.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.LifeTotal.Should().Be(19);
        Names(game.Alice.Zones.Hand).Should().BeEquivalentTo("Forest", "Swamp");
    }

    [Fact]
    public async Task WhatItPutsIntoTheGraveyardFeedsAgathasSoulCauldron()
    {
        var game = new TestGame(alice: new(Deck: [Yawgmoth, "Forest", "Forest", "Forest", "Swamp"]));
        var cauldron = (Permanent)game.Place(game.Alice, "Agatha's Soul Cauldron");
        var wayfinder = game.Place(game.Alice, Wayfinder, ZoneType.Hand);
        await CastAsync(game, wayfinder);
        var yawgmoth = In(game.Alice.Zones.Graveyard, Yawgmoth);

        var exile = cauldron.Abilities.OfType<ActivatedAbility>().Single();
        game.Script(game.Alice).QueueTargets([yawgmoth]);
        game.Script(game.Alice).QueueTargets([wayfinder]);
        (await game.ActivateAsync(game.Alice, exile)).Should().BeTrue();
        await game.ResolveAsync();

        yawgmoth.Zone.Should().Be(ZoneType.Exile);
        var bearer = (Creature)wayfinder;
        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        bearer.Abilities.OfType<ActivatedAbility>().Where(a => a.GrantedFrom is not null)
            .Should().HaveCount(2, "it has the exiled Yawgmoth's two activated abilities");
    }

    // The line again through the game facade, answered as a client answers.

    [Fact]
    [Validates(Wayfinder, 1)]
    public async Task ThroughTheFacade_AClientIsOfferedTheLandsAmongFour_AndTheOpponentSeesThemAll()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Wayfinder], Battlefield: ["Forest", "Forest"],
                Library: ["Mountain", "Grizzly Bears", "Swamp", "Shock", "Memnite"]),
            new Seat());
        var wayfinder = t.In(t.Alice, ZoneType.Hand, Wayfinder);
        var mountain = t.In(t.Alice, ZoneType.Library, "Mountain");
        var swamp = t.In(t.Alice, ZoneType.Library, "Swamp");
        var bears = t.In(t.Alice, ZoneType.Library, "Grizzly Bears");
        var shock = t.In(t.Alice, ZoneType.Library, "Shock");
        var memnite = t.In(t.Alice, ZoneType.Library, "Memnite");
        t.RevealAnswer = _ => new ChooseFromRevealedCommand(swamp.InstanceId);
        var forTheOpponent = new List<string>();
        using var events = t.Facade.SubscribeEnvelopes(envelope =>
        {
            if (envelope.Public.Type != nameof(CardRevealedEvent)) return;
            var mine = envelope.PerPlayer?[t.Bob.Id] ?? envelope.Public;
            forTheOpponent.Add(mine.Payload.GetProperty("cardName").GetString()!);
        });

        await t.RunAsync(t.InMain(() =>
        {
            // The library is shuffled at the start of the game: set the top five once it runs.
            OnTop(t.Alice, "Mountain", "Grizzly Bears", "Swamp", "Shock", "Memnite");
            return LiveTable.Cast(wayfinder);
        }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var prompt = t.Prompts.Single(p => p.RevealView is not null);
        prompt.RevealView!.EligibleInstanceIds.Should().BeEquivalentTo([mountain.InstanceId, swamp.InstanceId]);
        forTheOpponent.Should().Equal("Mountain", "Grizzly Bears", "Swamp", "Shock");
        swamp.Zone.Should().Be(ZoneType.Hand);
        new[] { mountain, bears, shock }.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard);
        memnite.Zone.Should().Be(ZoneType.Library);
        wayfinder.Zone.Should().Be(ZoneType.Battlefield);
    }
}
