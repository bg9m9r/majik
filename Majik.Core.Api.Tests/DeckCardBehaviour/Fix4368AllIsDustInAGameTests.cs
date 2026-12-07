using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4368 — All Is Dust ("Each player sacrifices all permanents they control that are one or more
/// colors.") in real games with deck-built cards: order, who sacrifices, and what has a color.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class Fix4368AllIsDustInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    [Fact]
    [Validates("All Is Dust", 1)]
    public async Task PlayersSacrificeInApnapOrder_EachSacrificeIsCreditedToItsController()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["All Is Dust"], Battlefield: [.. Wastes(7), "Hill Giant", "Grizzly Bears"]),
            new Seat(Battlefield: ["Hill Giant", "Grizzly Bears"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "All Is Dust");
        var sacrificed = new List<Guid>();
        t.Facade.EventBus.Subscribe<PermanentSacrificedEvent>(e => sacrificed.Add(e.SacrificingPlayer.Id));
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        sacrificed.Should().Equal([t.Alice.Id, t.Alice.Id, t.Bob.Id, t.Bob.Id],
            "CR 101.4: the active player first, then the other; CR 701.21a: each controller sacrifices their own");
    }

    [Fact]
    [Validates("All Is Dust", 1)]
    public async Task APermanentTheCasterStole_IsSacrificedByTheCaster_ToItsOwnersGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts", "All Is Dust"], Battlefield: [.. Wastes(11), "Mountain"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var conscripts = t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts");
        var spell = t.In(t.Alice, ZoneType.Hand, "All Is Dust");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        var sacrificedBy = new Dictionary<Guid, Guid>();
        t.Facade.EventBus.Subscribe<PermanentSacrificedEvent>(e => sacrificedBy[e.SacrificedCard.InstanceId] = e.SacrificingPlayer.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(conscripts), () => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        sacrificedBy.Should().Contain(giant.InstanceId, t.Alice.Id, "Alice controlled it as All Is Dust resolved");
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(giant, "CR 701.21a: to its owner's graveyard");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(giant);
    }

    [Fact]
    [Validates("All Is Dust", 1)]
    public async Task ColorlessEldraziStay_AColoredLandGoes()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["All Is Dust"], Battlefield: [.. Wastes(7), "Thought-Knot Seer"]),
            new Seat(Battlefield: ["Matter Reshaper", "Dryad Arbor"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "All Is Dust");
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Thought-Knot Seer");
        var reshaper = t.In(t.Bob, ZoneType.Battlefield, "Matter Reshaper");
        var arbor = t.In(t.Bob, ZoneType.Battlefield, "Dryad Arbor");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        seer.Zone.Should().Be(ZoneType.Battlefield, "CR 105.2c: colorless has no color");
        reshaper.Zone.Should().Be(ZoneType.Battlefield, "colorless");
        arbor.Zone.Should().Be(ZoneType.Graveyard, "Dryad Arbor is a green permanent, land or not");
    }

    [Fact]
    [Validates("All Is Dust", 1)]
    public async Task ReadsTheColorsAPermanentHasNow_AnAnimatedColoredManlandGoes()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["All Is Dust"], Battlefield: [.. Wastes(8), "Island", "Swamp", "Creeping Tar Pit"]),
            new Seat(Battlefield: ["Creeping Tar Pit"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "All Is Dust");
        var animated = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Creeping Tar Pit");
        var resting = t.In(t.Bob, ZoneType.Battlefield, "Creeping Tar Pit");
        var animate = animated.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        await t.RunAsync(t.InMain(
            () => new ActivateAbilityCommand(animated.InstanceId, animate.Id),
            () => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        animated.Zone.Should().Be(ZoneType.Graveyard, "CR 105.3, 613.1e: a blue and black creature until end of turn");
        resting.Zone.Should().Be(ZoneType.Battlefield, "not animated, it is a colorless land (CR 105.2c)");
    }
}
