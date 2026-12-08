using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3652. Abilities that work from the hand or the graveyard (CR 113.6,
/// 602.1): cycling and typecycling (CR 702.29), channel (CR 207.2c),
/// "Discard this card:" and "Exile this card from your graveyard:". Each is
/// played in a real game: deck-built cards through <see cref="GameFacade"/>,
/// Alice a remote seat answering her prompts. The ability must be listed in
/// her priority prompt's activatable abilities for the card in that zone, be
/// accepted, pay its costs (the card itself is discarded or exiled) and
/// resolve.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class HandAbilitiesInAGameTests
{
    /// <summary>
    /// Alice's script: in her main phase with an empty stack, activate the
    /// first activated ability listed for <paramref name="card"/> once. While
    /// it is not listed, tap one untapped land of hers per prompt for mana
    /// (CR 605.3a), as a client would, so an ability whose mana cost is paid
    /// from the pool becomes affordable. Records whether it was offered.
    /// </summary>
    private sealed class ActivateFromZone(LiveTable t, ICard card)
    {
        public bool Offered { get; private set; }
        public bool Sent { get; private set; }
        public List<AbilityRefDto> Listed { get; } = new();
        private readonly HashSet<Guid> _tapped = new();

        public GameCommand? Next(PromptDto p)
        {
            if (Sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var refs = p.LegalActions?.ActivatableAbilities
                .Where(a => a.PermanentInstanceId == card.InstanceId && a.Kind == "Activated").ToList() ?? new();
            if (refs.Count > 0)
            {
                Offered = Sent = true;
                Listed.AddRange(refs);
                return new ActivateAbilityCommand(card.InstanceId, refs[0].AbilityId);
            }
            var land = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
                .FirstOrDefault(l => !l.IsTapped && !_tapped.Contains(l.InstanceId) && l.Abilities.OfType<IManaAbility>().Any());
            if (land is null) return null;
            _tapped.Add(land.InstanceId);
            return new ActivateManaAbilityCommand(land.InstanceId, "");
        }
    }

    private static async Task<(LiveTable T, ActivateFromZone Script, ICard Card)> Play(
        Seat alice, Seat bob, string card, ZoneType from = ZoneType.Hand)
    {
        var t = LiveTable.Create(alice, bob);
        var c = t.In(t.Alice, from, card);
        var script = new ActivateFromZone(t, c);
        await t.RunAsync(script.Next);
        t.Problems.Should().BeEmpty();
        script.Offered.Should().BeTrue($"{card} in Alice's {from} should be offered at her priority prompt");
        return (t, script, c);
    }

    private static int Count(LiveTable t, ZoneType zone, string name) =>
        t.Alice.Zones.GetZone(zone).GetCards().Count(c => c.Name == name);

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.ProvesKeywordMechanism("cycling", "Street Wraith", "Cycling")]
    public async Task StreetWraith_CyclesForTwoLife_FromTheHand()
    {
        var (t, _, wraith) = await Play(new Seat(Hand: new[] { "Street Wraith" }), new Seat(), "Street Wraith");

        wraith.Zone.Should().Be(ZoneType.Graveyard, "cycling discards the card as a cost (CR 702.29a)");
        t.Alice.LifeTotal.Should().Be(18, "its cycling cost is 2 life");
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(1, "the cycling ability draws a card");
    }

    [Fact]
    public async Task LorienRevealed_Islandcycles_ForAnIsland()
    {
        var (t, _, card) = await Play(
            new Seat(Hand: new[] { "Lórien Revealed" }, Battlefield: new[] { "Wastes" }, Library: new[] { "Island" }), new Seat(),
            "Lórien Revealed");

        card.Zone.Should().Be(ZoneType.Graveyard);
        Count(t, ZoneType.Hand, "Island").Should().Be(1, "Islandcycling puts an Island card from the library into the hand (CR 702.29e)");
        t.In(t.Alice, ZoneType.Battlefield, "Wastes").As<Permanent>().IsTapped.Should().BeTrue("{1} was paid");
    }

    [Fact]
    public async Task Triome_CyclesFromTheHand()
    {
        // Lands are built from their oracle text, not their factory: the
        // land binder gives a Triome its cycling.
        var (t, _, triome) = await Play(new Seat(Hand: new[] { "Indatha Triome" }, Battlefield: new[] { "Wastes", "Wastes", "Wastes" }),
            new Seat(), "Indatha Triome");

        triome.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(1, "it draws a card");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped).Should().Be(3, "{3} was paid");
    }

    [Fact]
    public async Task GenerousEnt_Forestcycles_ForAForest()
    {
        var (t, _, ent) = await Play(new Seat(Hand: new[] { "Generous Ent" }, Battlefield: new[] { "Wastes" }, Library: new[] { "Forest" }),
            new Seat(), "Generous Ent");

        ent.Zone.Should().Be(ZoneType.Graveyard);
        Count(t, ZoneType.Hand, "Forest").Should().Be(1, "Forestcycling puts a Forest card from the library into the hand (CR 702.29e)");
        Count(t, ZoneType.Library, "Forest").Should().Be(0);
    }

    [Fact]
    public async Task Otawara_Channel_ReturnsBobsCreature()
    {
        var (t, _, otawara) = await Play(
            new Seat(Hand: new[] { "Otawara, Soaring City" }, Battlefield: new[] { "Island", "Wastes", "Wastes", "Wastes" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }), "Otawara, Soaring City");

        otawara.Zone.Should().Be(ZoneType.Graveyard, "channel discards the card as a cost");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Grizzly Bears");
        t.Bob.Zones.Hand.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "it returns to its owner's hand");
    }

    [Fact]
    public async Task Otawara_Channel_IsOfferedAnArtifactLand_NotAPlainLand()
    {
        // #4908 — "target artifact, creature, enchantment, or planeswalker":
        // an artifact land is an artifact (CR 205.2a, 115.1).
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Otawara, Soaring City" }, Battlefield: new[] { "Island", "Wastes", "Wastes", "Wastes" }),
            new Seat(Battlefield: new[] { "Darksteel Citadel", "Forest" }));
        var otawara = t.In(t.Alice, ZoneType.Hand, "Otawara, Soaring City");
        var citadel = t.In(t.Bob, ZoneType.Battlefield, "Darksteel Citadel");
        var forest = t.In(t.Bob, ZoneType.Battlefield, "Forest");
        t.PreferTargets.Add(citadel.InstanceId);
        var script = new ActivateFromZone(t, otawara);

        await t.RunAsync(script.Next);

        t.Problems.Should().BeEmpty();
        script.Offered.Should().BeTrue();
        List<Guid> offered;
        lock (t.Prompts)
            offered = t.Prompts.Last(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                .Candidates!.Select(c => c.InstanceId).ToList();
        offered.Should().Contain(citadel.InstanceId, "Darksteel Citadel is an artifact");
        offered.Should().NotContain(forest.InstanceId, "a land that is none of the four types is not offered");
        citadel.Zone.Should().Be(ZoneType.Hand, "the channel ability returned it to its owner's hand");
    }

    [Fact]
    public async Task Otawara_Channel_CostsOneLessPerLegendaryCreature()
    {
        // #3717 — "This ability costs {1} less to activate for each legendary
        // creature you control" (CR 601.2f via 602.2b). Channel is {3}{U}; with
        // Thalia, Guardian of Thraben in play three lands ({U} and two others)
        // pay {2}{U}.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Otawara, Soaring City" },
                Battlefield: new[] { "Thalia, Guardian of Thraben", "Island", "Wastes", "Wastes" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var otawara = t.In(t.Alice, ZoneType.Hand, "Otawara, Soaring City");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var script = new ActivateFromZone(t, otawara);

        await t.RunAsync(script.Next);

        t.Problems.Should().BeEmpty();
        script.Offered.Should().BeTrue("one legendary creature makes the channel cost {2}{U}, which three lands pay");
        otawara.Zone.Should().Be(ZoneType.Graveyard, "channel discards the card as a cost");
        bears.Zone.Should().Be(ZoneType.Hand, "the channel ability resolved and returned Bob's creature");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Thalia, Guardian of Thraben");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped && p.HasType(Majik.Core.Cards.Types.CardType.Land))
            .Should().Be(3, "{2}{U} was paid by the three lands");
    }

    [Fact]
    public async Task Otawara_Channel_WithNoLegendaryCreature_IsNotOfferedOffThreeLands()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Otawara, Soaring City" }, Battlefield: new[] { "Island", "Wastes", "Wastes" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var otawara = t.In(t.Alice, ZoneType.Hand, "Otawara, Soaring City");
        var script = new ActivateFromZone(t, otawara);

        await t.RunAsync(script.Next);

        script.Offered.Should().BeFalse("with no legendary creature the channel costs {3}{U}");
        otawara.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task Boseiju_Channel_DestroysBobsArtifact()
    {
        var (t, _, boseiju) = await Play(
            new Seat(Hand: new[] { "Boseiju, Who Endures" }, Battlefield: new[] { "Forest", "Wastes" }),
            new Seat(Battlefield: new[] { "Mind Stone" }), "Boseiju, Who Endures");

        boseiju.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Mind Stone", "channel destroys it");
    }

    [Fact]
    public async Task KrosanTusker_WhenYouCycleIt_SearchesForABasicLand()
    {
        // CR 702.29c — "when you cycle this card" triggers as it is discarded
        // to pay the cycling cost; the trigger resolves before the draw.
        var (t, _, tusker) = await Play(
            new Seat(Hand: new[] { "Krosan Tusker" }, Battlefield: new[] { "Forest", "Wastes", "Wastes" }, Library: new[] { "Plains" }),
            new Seat(), "Krosan Tusker");

        tusker.Zone.Should().Be(ZoneType.Graveyard);
        t.Prompts.Count(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)))
            .Should().Be(1, "the cycle trigger searches for a basic land card");
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(2, "the basic land found, and the card cycling drew");
    }

    [Fact]
    public async Task CuratorOfMysteries_ScriesOnce_WhenAnotherCardIsCycled()
    {
        // CR 702.29d — "whenever you cycle or discard another card" triggers
        // once for a card that is cycled, although cycling is a discard.
        // Curator is cast first, so it enters the battlefield as in a game.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Curator of Mysteries", "Street Wraith" },
            Battlefield: new[] { "Island", "Island", "Island", "Island" }), new Seat());
        var curator = t.In(t.Alice, ZoneType.Hand, "Curator of Mysteries");
        var wraith = t.In(t.Alice, ZoneType.Hand, "Street Wraith");
        var cycle = new ActivateFromZone(t, wraith);
        var cast = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast && p.LegalActions?.CastableCardIds.Contains(curator.InstanceId) == true) { cast = true; return LiveTable.Cast(curator); }
            return curator.Zone == ZoneType.Battlefield ? cycle.Next(p) : null;
        });

        t.Problems.Should().BeEmpty();
        curator.Zone.Should().Be(ZoneType.Battlefield);
        cycle.Offered.Should().BeTrue();
        wraith.Zone.Should().Be(ZoneType.Graveyard);
        t.Prompts.Count(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseScryCommand)))
            .Should().Be(1, "Curator of Mysteries scries 1, once");
    }

    [Fact]
    public async Task FaerieMacabre_IsFree_AndExilesAGraveyardCard()
    {
        var (t, _, macabre) = await Play(
            new Seat(Hand: new[] { "Faerie Macabre" }), new Seat(Graveyard: new[] { "Craw Wurm" }), "Faerie Macabre");

        macabre.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Exile.GetCards().Should().Contain(c => c.Name == "Craw Wurm");
    }

    [Fact]
    public async Task SeasonedPyromancer_FromTheGraveyard_ExilesItselfAndMakesTwoElementals()
    {
        var (t, _, pyro) = await Play(
            new Seat(Graveyard: new[] { "Seasoned Pyromancer" }, Battlefield: new[] { "Mountain", "Mountain", "Wastes", "Wastes", "Wastes" }),
            new Seat(), "Seasoned Pyromancer", ZoneType.Graveyard);

        pyro.Zone.Should().Be(ZoneType.Exile, "exiling it from the graveyard is the cost");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name.Contains("Elemental")).Should().Be(2);
    }

    [Fact]
    public async Task AHandAbility_IsNotOffered_ForTheOpponentsCard_OrOnTheBattlefield()
    {
        // CR 602.2 / 113.6 — Bob's Street Wraith is not Alice's to cycle, and
        // Alice's Boseiju on the battlefield cannot be channelled.
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Boseiju, Who Endures", "Forest" }), new Seat(Hand: new[] { "Street Wraith" }));
        var boseiju = t.In(t.Alice, ZoneType.Battlefield, "Boseiju, Who Endures");
        var wraith = t.In(t.Bob, ZoneType.Hand, "Street Wraith");
        var listed = new List<AbilityRefDto>();
        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) listed.AddRange(p.LegalActions?.ActivatableAbilities ?? Array.Empty<AbilityRefDto>());
            return null;
        });

        listed.Should().NotBeEmpty();
        listed.Should().NotContain(a => a.PermanentInstanceId == wraith.InstanceId);
        listed.Should().NotContain(a => a.PermanentInstanceId == boseiju.InstanceId && a.Kind == "Activated");
    }
    [Fact]
    public async Task Channel_IsOfferedAndPaid_FromUntappedLands_WithNoManaFloating()
    {
        // #3701 — an activation's mana is paid as a spell's is: from the pool
        // and then untapped sources (ActivationMana). Nothing is tapped first.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Boseiju, Who Endures" }, Battlefield: new[] { "Forest", "Wastes" }),
            new Seat(Battlefield: new[] { "Mind Stone" }));
        var boseiju = t.In(t.Alice, ZoneType.Hand, "Boseiju, Who Endures");
        var sent = false;
        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var r = p.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == boseiju.InstanceId && a.Kind == "Activated");
            if (r is null) return null;
            sent = true;
            return new ActivateAbilityCommand(boseiju.InstanceId, r.AbilityId);
        });

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue("channel is offered with {1}{G} available from untapped lands");
        boseiju.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Mind Stone");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped).Should().Be(2, "{1}{G} was paid from the two lands");
    }
}
