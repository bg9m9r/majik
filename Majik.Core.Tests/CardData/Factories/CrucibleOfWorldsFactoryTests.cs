using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="CrucibleOfWorldsFactory"/>.
///
/// Card: Crucible of Worlds — Artifact {3} (Fifth Dawn).
///   "You may play land cards from your graveyard."
///
/// Covers:
///   - Identity (name, type, mana cost, owner/controller).
///   - <see cref="NamedCardFactory"/> dispatch.
///   - Static-ability marker (description, battlefield gate).
///   - The permission to play lands from the graveyard
///     (<see cref="PlayPermissions.Lands"/>).
/// </summary>
[Trait("Color", "C")]
public class CrucibleOfWorldsFactoryTests
{
    private readonly Player _alice = new("Alice", 20);

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Crucible_Identity()
    {
        var crucible = CrucibleOfWorldsFactory.Create(_alice);

        crucible.Name.Should().Be("Crucible of Worlds");
        crucible.ManaCost.Should().Be("{3}");
        crucible.HasType(CardType.Artifact).Should().BeTrue();
        crucible.Owner.Should().BeSameAs(_alice);
        crucible.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // Static-ability marker
    // -----------------------------------------------------------------------

    [Fact]
    public void Crucible_HasStaticAbility_WithPrintedDescription()
    {
        var crucible = CrucibleOfWorldsFactory.Create(_alice);

        var statics = crucible.Abilities.OfType<StaticAbility>().ToList();
        statics.Should().HaveCount(1);
        statics[0].Description.Should().Contain("play land cards from your graveyard");
    }

    [Fact]
    public void Crucible_StaticAbility_GatedOnBattlefield()
    {
        var crucible = CrucibleOfWorldsFactory.Create(_alice);
        var staticAbility = crucible.Abilities.OfType<StaticAbility>().Single();

        // Crucible starts in nowhere; static ability should be inactive.
        staticAbility.IsActive().Should().BeFalse(
            "static abilities don't function off-battlefield (CR 603.6e)");

        // Move to battlefield — now active.
        _alice.Zones.Battlefield.AddCard(crucible);
        crucible.SetZone(ZoneType.Battlefield);

        staticAbility.IsActive().Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    // The permission: lands from your graveyard, while on the battlefield
    // -----------------------------------------------------------------------

    [Fact]
    public void Crucible_PermitsTheLandsOfItsControllersGraveyard_AndNothingElse()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Crucible of Worlds");
        var forest = game.Place(game.Alice, "Forest", ZoneType.Graveyard);
        game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);
        game.Place(game.Bob, "Swamp", ZoneType.Graveyard);

        Permitted(game).Should().Equal(forest);
        PlayPermissions.Lands(game.Bob, game.Players, game.Bob).Should().BeEmpty("the permission says \"your\"");
    }

    [Fact]
    public void Crucible_PermitsNothingBeforeItEntersOrAfterItLeaves()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, "Crucible of Worlds", ZoneType.Hand);
        game.Place(game.Alice, "Forest", ZoneType.Graveyard);
        Permitted(game).Should().BeEmpty();

        game.Services.Zones.MoveCardTo(source, ZoneType.Battlefield);
        Permitted(game).Should().HaveCount(1);

        game.Services.Zones.MoveCardTo(source, ZoneType.Graveyard);
        Permitted(game).Should().BeEmpty();
    }

    private static IReadOnlyList<ICard> Permitted(TestGame game) =>
        PlayPermissions.Lands(game.Alice, game.Players, game.Alice).ToList();
}
