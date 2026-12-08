using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Oblivion Sower (Battle for Zendikar, {6}, Creature — Eldrazi 5/8), cast in
/// a real game (#4377).
///
/// Oracle: "When you cast this spell, target opponent exiles the top four
/// cards of their library, then you may put any number of land cards that
/// player owns from exile onto the battlefield under your control."
/// </summary>
[Trait("Color", "C")]
public class OblivionSowerFactoryTests
{
    private readonly TestGame _game = new();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private async Task CastAsync()
    {
        var sower = _game.Place(Alice, "Oblivion Sower", ZoneType.Hand);
        _game.AddMana(Alice, "6");
        (await _game.CastAsync(Alice, sower, Bob)).Should().BeTrue();
        await _game.ResolveAsync();
    }

    [Fact]
    public void Identity_NameTypeCostPT()
    {
        var card = (Creature)_game.Place(Alice, "Oblivion Sower");

        card.ManaCost.Should().Be("{6}");
        card.HasSubtype(CardSubtype.Eldrazi).Should().BeTrue();
        card.Power.Should().Be(5);
        card.Toughness.Should().Be(8);
        card.Abilities.OfType<TriggeredAbility>().Should().ContainSingle()
            .Which.ActiveZones.Should().Contain(ZoneType.Stack, "\"when you cast this spell\" triggers on the stack");
    }

    [Fact]
    public async Task Cast_TheTargetExilesTheirTopFour_AndTheChosenLandsEnterUnderYourControl()
    {
        var island = _game.Place(Bob, "Island", ZoneType.Library);
        var bolt = _game.Place(Bob, "Lightning Bolt", ZoneType.Library);
        var forest = _game.Place(Bob, "Forest", ZoneType.Library);
        var bears = _game.Place(Bob, "Grizzly Bears", ZoneType.Library);
        var fifth = _game.Place(Bob, "Mountain", ZoneType.Library);
        _game.Script(Alice).QueueChoice(lands => lands);

        await CastAsync();

        foreach (var land in new[] { island, forest })
        {
            land.Zone.Should().Be(ZoneType.Battlefield);
            land.Controller.Should().Be(Alice);
            land.Owner.Should().Be(Bob, "the owner does not change (CR 108.3)");
        }
        bolt.Zone.Should().Be(ZoneType.Exile);
        bears.Zone.Should().Be(ZoneType.Exile);
        fifth.Zone.Should().Be(ZoneType.Library, "only the top four are exiled");
    }

    [Fact]
    public async Task Cast_YouMayChooseSomeOfTheLands()
    {
        var island = _game.Place(Bob, "Island", ZoneType.Library);
        var forest = _game.Place(Bob, "Forest", ZoneType.Library);
        _game.Script(Alice).QueueChoice(lands => lands.Where(l => ReferenceEquals(l, forest)).ToList());

        await CastAsync();

        forest.Controller.Should().Be(Alice);
        forest.Zone.Should().Be(ZoneType.Battlefield);
        island.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task Cast_ChoosingNoLand_LeavesThemInExile()
    {
        var island = _game.Place(Bob, "Island", ZoneType.Library);
        _game.Script(Alice).QueueChoice(_ => []);

        await CastAsync();

        island.Zone.Should().Be(ZoneType.Exile, "\"you may put any number\": none is an answer");
        Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Island");
    }

    [Fact]
    public async Task Cast_ALandThatPlayerAlreadyOwnedInExile_IsOffered()
    {
        // The printed text reads the exile zone, not "the cards exiled this way".
        var earlier = _game.Place(Bob, "Swamp", ZoneType.Exile);
        _game.Place(Bob, "Lightning Bolt", ZoneType.Library);
        _game.Script(Alice).QueueChoice(lands => lands);

        await CastAsync();

        earlier.Zone.Should().Be(ZoneType.Battlefield);
        earlier.Controller.Should().Be(Alice);
    }

    [Fact]
    public async Task Cast_ALandExiledFaceDown_IsNotOffered()
    {
        // CR 406.3 — face down in exile it has no characteristics.
        var hidden = _game.Place(Bob, "Swamp", ZoneType.Hand);
        using (_game.Game.EnterScope())
            _game.Services.Zones.ExileFaceDown(hidden, ZoneType.Hand, []);
        var island = _game.Place(Bob, "Island", ZoneType.Library);
        _game.Script(Alice).QueueChoice(lands => lands);

        await CastAsync();

        island.Zone.Should().Be(ZoneType.Battlefield, "the face-up land was offered and taken");
        hidden.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task Cast_AShortLibrary_ExilesWhatIsThere()
    {
        var island = _game.Place(Bob, "Island", ZoneType.Library);
        var bolt = _game.Place(Bob, "Lightning Bolt", ZoneType.Library);
        _game.Script(Alice).QueueChoice(lands => lands);

        await CastAsync();

        Bob.Zones.Library.Count.Should().Be(0);
        bolt.Zone.Should().Be(ZoneType.Exile);
        island.Controller.Should().Be(Alice);
    }

    [Fact]
    public async Task Cast_YourOwnExiledLands_AreNotOffered()
    {
        var mine = _game.Place(Alice, "Plains", ZoneType.Exile);
        _game.Place(Bob, "Lightning Bolt", ZoneType.Library);

        await CastAsync();

        mine.Zone.Should().Be(ZoneType.Exile, "only land cards the targeted player owns");
    }
}
