using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4710 — a land that asks as it enters ("As this land enters, you may reveal
/// an Island or Mountain card from your hand. If you don't, it enters tapped",
/// CR 614.1c) asks when an effect puts it onto the battlefield, not only when
/// it is played: returned from a graveyard, put from a library, blinked. Each
/// test resolves the real card's effect in a real game. A move that cannot ask
/// takes "if you don't" and reports the choice it skipped.
/// </summary>
public class EntryChoicesOnEffectMovesInAGameTests
{
    private const string Snarl = "Frostboil Snarl";

    private readonly TestGame _game;
    private Player Alice => _game.Alice;

    public EntryChoicesOnEffectMovesInAGameTests()
    {
        _game = new TestGame(alice: new(Deck: [Snarl, "Murmuring Bosk", "Forest"]));
        _skipped = new List<string>();
        _game.Services.Zones.ChoiceReplacementSkipped += (card, _) => _skipped.Add(card.Name);
    }

    private readonly List<string> _skipped;

    private Permanent OnBattlefield(string name) =>
        Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == name);

    // Reanimation: "return target permanent card with mana value 3 or less
    // from your graveyard to the battlefield".
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SunTitan_ReturnsARevealLand_AndItsRevealIsAsked(bool reveal, bool tapped)
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        _game.Place(Alice, Snarl, ZoneType.Graveyard);
        _game.Script(Alice).QueueYesNo(true);     // "you may return"
        _game.Script(Alice).QueueYesNo(reveal);   // the Snarl's reveal

        _game.Enter(Alice, "Sun Titan");
        await _game.ResolveAsync();

        OnBattlefield(Snarl).IsTapped.Should().Be(tapped);
        _skipped.Should().BeEmpty("the choice was asked");
    }

    // From the library: "reveal the top card of your library. If it's a land
    // card, put it onto the battlefield."
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CoilingOracle_PutsARevealLandOntoTheBattlefield_AndItsRevealIsAsked(bool reveal, bool tapped)
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        _game.Script(Alice).QueueYesNo(reveal);

        _game.Enter(Alice, "Coiling Oracle");
        await _game.ResolveAsync();

        OnBattlefield(Snarl).IsTapped.Should().Be(tapped);
        Alice.Zones.Library.GetCards().Should().NotContain(c => c.Name == Snarl);
        _skipped.Should().BeEmpty("the choice was asked");
    }

    // A search: "search your library for a Forest card, put that card onto the
    // battlefield". Murmuring Bosk is a Forest (CR 305.6) that asks for a
    // Treefolk card.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WoodElves_FindsMurmuringBosk_AndItsRevealIsAsked(bool reveal, bool tapped)
    {
        _game.Place(Alice, "Treefolk Harbinger", ZoneType.Hand);
        _game.Script(Alice).QueueYesNo(reveal);

        _game.Enter(Alice, "Wood Elves");
        await _game.ResolveAsync();

        OnBattlefield("Murmuring Bosk").IsTapped.Should().Be(tapped);
        _skipped.Should().BeEmpty("the choice was asked");
    }

    // A blink: "exile another target permanent you control, then return that
    // card to the battlefield". The returned land is a new object (CR 400.7)
    // and enters again.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task FelidarGuardian_BlinksARevealLand_AndItsRevealIsAsked(bool reveal, bool tapped)
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        var snarl = _game.Place(Alice, Snarl);
        _game.Script(Alice).QueueTargets(new object[] { snarl });
        _game.Script(Alice).QueueYesNo(true);     // "you may exile"
        _game.Script(Alice).QueueYesNo(reveal);   // the Snarl's reveal

        _game.Enter(Alice, "Felidar Guardian");
        await _game.ResolveAsync();

        OnBattlefield(Snarl).IsTapped.Should().Be(tapped);
        _skipped.Should().BeEmpty("the choice was asked");
    }

    // The synchronous move cannot ask. A shock land (CR 614.1c: "you may pay 2
    // life. If you don't, it enters tapped") enters tapped, pays nothing and
    // reports the choice, as a reveal land does.
    [Theory]
    [InlineData("Sacred Foundry")]
    [InlineData(Snarl)]
    [InlineData("Murmuring Bosk")]
    public void TheSynchronousMove_TakesIfYouDont_AndReportsTheChoice(string land)
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        _game.Place(Alice, "Treefolk Harbinger", ZoneType.Hand);

        var entered = (Permanent)_game.Enter(Alice, land);

        entered.IsTapped.Should().BeTrue("CR 614.1c: if you don't, it enters tapped");
        Alice.LifeTotal.Should().Be(20, "nothing is paid without asking");
        _skipped.Should().Equal(land);
    }

    // A direct add to the battlefield cannot ask either. It used to leave the
    // choice out altogether, so the land entered untapped for nothing.
    [Theory]
    [InlineData("Sacred Foundry")]
    [InlineData(Snarl)]
    [InlineData("Murmuring Bosk")]
    public void ADirectAdd_TakesIfYouDont_AndReportsTheChoice(string name)
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        _game.Place(Alice, "Treefolk Harbinger", ZoneType.Hand);
        var land = (Permanent)_game.Place(Alice, name, ZoneType.Hand);

        using (_game.Game.EnterScope())
        {
            Alice.Zones.Hand.RemoveCard(land);
            Alice.Zones.Battlefield.AddCard(land);
        }

        land.Zone.Should().Be(ZoneType.Battlefield);
        land.IsTapped.Should().BeTrue("CR 614.1c: if you don't, it enters tapped");
        Alice.LifeTotal.Should().Be(20, "nothing is paid without asking");
        _skipped.Should().Equal(name);
    }
}
