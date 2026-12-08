using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 118.9 — the cards that were playable before their printed "You may
/// [cost] rather than pay this spell's mana cost" was read (#4804), and so
/// offer it now: each line is proved in a real game through the facade
/// (owner decision #4884: a printed line is proved in a real game or the card
/// is refused). The Borderposts, the Flares, Demon of Death's Gate, Hand of
/// Emrakul and Snapback. Force of Virtue is refused instead: its static line
/// does nothing (#4905), and a refused card is offered no cast.
/// </summary>
public partial class CastOptionsInAGameTests
{
    private static (string, ZoneType)[] With(string inHand, params string[] onBattlefield) =>
        new[] { (inHand, ZoneType.Hand) }.Concat(onBattlefield.Select(n => (n, ZoneType.Battlefield))).ToArray();

    // ---- The Borderposts --------------------------------------------------

    [Theory]
    [InlineData("Fieldmist Borderpost")]
    [InlineData("Firewild Borderpost")]
    [InlineData("Mistvein Borderpost")]
    [InlineData("Veinfire Borderpost")]
    [InlineData("Wildfield Borderpost")]
    public async Task ABorderpost_IsCastForOneMana_ReturningABasicLand(string name)
    {
        // "You may pay {1} and return a basic land you control to its owner's
        // hand rather than pay this spell's mana cost."
        var t = Build(Hand(name), new[] { CardSubtype.Island }, Nothing, NoLands);
        var post = t.Find(t.Alice, name);
        var island = t.Alice.Zones.Battlefield.GetCards().Single();

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, post, Alternative));

        var option = Offered(prompts, post, "Alternative");
        option.Should().NotBeNull("one land cannot pay three mana; {1} and returning it can");
        option!.ManaCost.Should().Be("{1}", "CR 118.9 — the alternative cost's mana replaces the mana cost");
        option.Label.Should().Be(
            $"Cast {name}: pay {{1}} and return a basic land you control to its owner's hand rather than pay this spell's mana cost");
        Offered(prompts, post, "Normal").Should().BeNull("one land cannot pay the mana cost");
        post.Zone.Should().Be(ZoneType.Battlefield);
        island.Zone.Should().Be(ZoneType.Hand, "CR 601.2g-h — the land is tapped for {1}, then returned");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().BeEmpty();
    }

    [Fact]
    public async Task ABorderpost_IsNotOfferedForItsAlternativeCost_WithNoBasicLand()
    {
        var t = Build(Hand("Fieldmist Borderpost"), NoLands, Nothing, NoLands);
        var post = t.Find(t.Alice, "Fieldmist Borderpost");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, post, "Alternative").Should().BeNull("there is no basic land to return, and no mana for {1}");
    }

    // ---- The Flares -------------------------------------------------------

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Flare of Denial", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Flare of Denial", 2)]
    public async Task FlareOfDenial_IsCastBySacrificingANontokenBlueCreature()
    {
        // "You may sacrifice a nontoken blue creature rather than pay this
        // spell's mana cost. Counter target spell."
        var t = Build(With("Flare of Denial", "Coral Merfolk"), NoLands, Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var flare = t.Find(t.Alice, "Flare of Denial");
        var merfolk = t.Find(t.Alice, "Coral Merfolk");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, flare, Alternative, when: () => bolt.Zone == ZoneType.Stack)));

        var option = Offered(prompts, flare, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Flare of Denial: sacrifice a nontoken blue creature rather than pay this spell's mana cost");
        merfolk.Zone.Should().Be(ZoneType.Graveyard, "sacrificed");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "the Bolt is countered");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Flare of Denial", 1)]
    public async Task FlareOfDenial_IsNotOffered_WhenTheOnlyCreatureIsNotBlue()
    {
        var t = Build(With("Flare of Denial", "Grizzly Bears"), NoLands, Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var flare = t.Find(t.Alice, "Flare of Denial");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1, BobCasts(t, bolt, (_, _) => null));

        Offered(prompts, flare, "Alternative").Should().BeNull("a green creature is not a blue creature");
        t.Find(t.Alice, "Grizzly Bears").Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Flare of Cultivation", 1)]
    public async Task FlareOfCultivation_IsCastBySacrificingANontokenGreenCreature()
    {
        // "You may sacrifice a nontoken green creature rather than pay this spell's mana cost."
        var t = Build(With("Flare of Cultivation", "Grizzly Bears"), NoLands, Nothing, NoLands);
        var flare = t.Find(t.Alice, "Flare of Cultivation");
        var bears = t.Find(t.Alice, "Grizzly Bears");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, flare, Alternative));

        var option = Offered(prompts, flare, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Flare of Cultivation: sacrifice a nontoken green creature rather than pay this spell's mana cost");
        bears.Zone.Should().Be(ZoneType.Graveyard, "sacrificed");
        flare.Zone.Should().Be(ZoneType.Graveyard, "the spell was cast and resolved");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Flare of Duplication", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Flare of Duplication", 2)]
    public async Task FlareOfDuplication_IsCastBySacrificingANontokenRedCreature()
    {
        // "You may sacrifice a nontoken red creature rather than pay this
        // spell's mana cost. Copy target instant or sorcery spell."
        var t = Build(With("Flare of Duplication", "Goblin Piker"), NoLands, Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var flare = t.Find(t.Alice, "Flare of Duplication");
        var piker = t.Find(t.Alice, "Goblin Piker");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, flare, Alternative, when: () => bolt.Zone == ZoneType.Stack)));

        var option = Offered(prompts, flare, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Flare of Duplication: sacrifice a nontoken red creature rather than pay this spell's mana cost");
        piker.Zone.Should().Be(ZoneType.Graveyard, "sacrificed");
        flare.Zone.Should().Be(ZoneType.Graveyard);
        (t.Alice.LifeTotal + t.Bob.LifeTotal).Should().Be(34, "the Bolt and its copy each deal 3 damage");
    }

    // ---- Demon of Death's Gate ---------------------------------------------

    [Fact]
    public async Task DemonOfDeathsGate_IsCastForSixLifeAndThreeBlackCreatures()
    {
        // "You may pay 6 life and sacrifice three black creatures rather than
        // pay this spell's mana cost."
        var t = Build(With("Demon of Death's Gate", "Typhoid Rats", "Typhoid Rats", "Typhoid Rats"), NoLands, Nothing, NoLands);
        var demon = t.Find(t.Alice, "Demon of Death's Gate");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, demon, Alternative));

        var option = Offered(prompts, demon, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be(
            "Cast Demon of Death's Gate: pay 6 life and sacrifice three black creatures rather than pay this spell's mana cost");
        demon.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(14, "CR 601.2h — 6 life is paid as the spell is cast");
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Typhoid Rats").Should().Be(3, "all three are sacrificed");
    }

    [Fact]
    public async Task DemonOfDeathsGate_IsNotOffered_WithTwoBlackCreatures()
    {
        var t = Build(With("Demon of Death's Gate", "Typhoid Rats", "Typhoid Rats", "Grizzly Bears"), NoLands, Nothing, NoLands);
        var demon = t.Find(t.Alice, "Demon of Death's Gate");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, demon, "Alternative").Should().BeNull("two black creatures cannot pay for three; a green one is not black");
        t.Alice.LifeTotal.Should().Be(20);
    }

    // ---- Hand of Emrakul ---------------------------------------------------

    private static Table WithSpawn(int count, CardSubtype[]? lands = null, bool trinisphere = false)
    {
        var t = Build(Hand("Hand of Emrakul"), lands ?? NoLands,
            trinisphere ? new[] { ("Trinisphere", ZoneType.Battlefield) } : Nothing, NoLands);
        for (var i = 0; i < count; i++)
        {
            var spawn = TokenFactory.CreateEldraziSpawn(t.Alice);
            if (spawn.Zone != ZoneType.Battlefield) t.Facade.Place(t.Alice, spawn, ZoneType.Battlefield);
        }
        return t;
    }

    [Fact]
    public async Task HandOfEmrakul_IsCastBySacrificingFourEldraziSpawn()
    {
        // "You may sacrifice four Eldrazi Spawn rather than pay this spell's mana cost."
        var t = WithSpawn(4);
        var hand = t.Find(t.Alice, "Hand of Emrakul");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, hand, Alternative));

        var option = Offered(prompts, hand, "Alternative");
        option.Should().NotBeNull("four Spawn make only four mana of {9}; sacrificing them to the cost pays it");
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Hand of Emrakul: sacrifice four Eldrazi Spawn rather than pay this spell's mana cost");
        hand.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Eldrazi Spawn", "all four are sacrificed");
    }

    [Fact]
    public async Task HandOfEmrakul_IsNotOffered_WithThreeEldraziSpawn()
    {
        var t = WithSpawn(3);
        var hand = t.Find(t.Alice, "Hand of Emrakul");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, hand, "Alternative").Should().BeNull("three Spawn cannot pay for four");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Eldrazi Spawn").Should().Be(3);
    }

    /// <summary>The permanents Alice's mana prompts offered as sources.</summary>
    private static HashSet<Guid> OfferedAsMana(IEnumerable<Majik.Core.Api.Dtos.PromptDto> prompts, Table t) =>
        prompts.Where(p => p.PlayerId == t.Alice.Id && p.ManaPayment?.PayableSources is not null)
            .SelectMany(p => p.ManaPayment!.PayableSources!.Select(s => s.PermanentId)).ToHashSet();

    /// <summary>CR 601.2g-h — under Trinisphere the cost is {3} as well as the
    /// four Spawn. A Spawn makes mana by being sacrificed, so the four chosen
    /// for the cost are not mana sources of the same cast: the lands pay.</summary>
    [Fact]
    public async Task HandOfEmrakul_UnderTrinisphere_TheSpawnTakenForTheCost_AreNotManaSources()
    {
        var t = WithSpawn(4, new[] { CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Forest }, trinisphere: true);
        var hand = t.Find(t.Alice, "Hand of Emrakul");
        var spawn = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Eldrazi Spawn").Select(c => c.InstanceId).ToList();

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, hand, Alternative));

        Offered(prompts, hand, "Alternative")!.ManaCost.Should().Be("{3}");
        OfferedAsMana(prompts, t).Should().NotBeEmpty().And.NotIntersectWith(spawn,
            "a Spawn sacrificed for mana could not be sacrificed to the cost");
        hand.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Eldrazi Spawn");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().HaveCount(3).And.OnlyContain(l => l.IsTapped);
    }

    [Fact]
    public async Task HandOfEmrakul_UnderTrinisphere_SevenSpawnPayBoth_FourForTheCostAndThreeForMana()
    {
        var t = WithSpawn(7, trinisphere: true);
        var hand = t.Find(t.Alice, "Hand of Emrakul");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, hand, Alternative));

        Offered(prompts, hand, "Alternative").Should().NotBeNull("three Spawn make {3} and four more pay the cost");
        hand.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Eldrazi Spawn", "every Spawn was used, each once");
    }

    [Fact]
    public async Task HandOfEmrakul_UnderTrinisphere_IsNotOffered_WhenTheSpawnCannotPayBoth()
    {
        // Six Spawn: four for the cost leave two, which make only {2} of {3}.
        var t = WithSpawn(6, trinisphere: true);
        var hand = t.Find(t.Alice, "Hand of Emrakul");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, hand, "Alternative").Should().BeNull("a Spawn cannot be sacrificed for mana and to the cost");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Eldrazi Spawn").Should().Be(6);
    }

    // ---- Snapback ----------------------------------------------------------

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snapback", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snapback", 2)]
    public async Task Snapback_IsCastByExilingABlueCard()
    {
        // "You may exile a blue card from your hand rather than pay this
        // spell's mana cost. Return target creature to its owner's hand."
        var t = Build(Hand("Snapback", "Opt", "Giant Growth"), NoLands, new[] { ("Grizzly Bears", ZoneType.Battlefield) }, NoLands);
        var snapback = t.Find(t.Alice, "Snapback");
        var bears = t.Find(t.Bob, "Grizzly Bears");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, snapback, Alternative));

        var option = Offered(prompts, snapback, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Snapback: exile a blue card from your hand rather than pay this spell's mana cost");
        t.Find(t.Alice, "Opt").Zone.Should().Be(ZoneType.Exile, "the only other blue card is exiled");
        t.Find(t.Alice, "Giant Growth").Zone.Should().NotBe(ZoneType.Exile, "a green card does not pay it");
        bears.Zone.Should().Be(ZoneType.Hand, "returned to its owner's hand");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snapback", 1)]
    public async Task Snapback_IsNotOffered_WithNoOtherBlueCard()
    {
        var t = Build(Hand("Snapback", "Giant Growth"), NoLands, new[] { ("Grizzly Bears", ZoneType.Battlefield) }, NoLands);
        var snapback = t.Find(t.Alice, "Snapback");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, snapback, "Alternative").Should().BeNull("Snapback does not exile itself, and Giant Growth is green");
    }

    // ---- Snuff Out: "It can't be regenerated." ---------------------------

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snuff Out", 2)]
    public async Task SnuffOut_DestroysACreatureWithARegenerationShield()
    {
        // "Destroy target nonblack creature. It can't be regenerated." (CR 701.15)
        var t = Build(Hand("Snuff Out"), new[] { CardSubtype.Swamp }, new[] { ("River Boa", ZoneType.Battlefield) }, NoLands);
        var snuffOut = t.Find(t.Alice, "Snuff Out");
        var boa = (Permanent)t.Find(t.Bob, "River Boa");
        boa.AddRegenerationShield();

        await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, snuffOut, Alternative));

        t.Alice.LifeTotal.Should().Be(16);
        boa.Zone.Should().Be(ZoneType.Graveyard, "the shield does not replace this destruction");
    }
}
