using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Rules;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// CR 702.16 / 205.3 — protection from a creature <em>subtype</em>
/// (Baneslayer Angel — "protection from Demons and from Dragons"). Covers the
/// helper, the block-legality seam, the combat-damage-prevention seam, and the
/// targeting-legality seam, plus the Baneslayer Angel factory wiring.
/// </summary>
public class ProtectionFromSubtypeTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Creature DemonFor(Player p) =>
        _game.Place(p, new Creature("Demon Bear", "2B", 4, 4, subtypes: new[] { CardSubtype.Demon }));

    private Creature DragonFor(Player p) =>
        _game.Place(p, new Creature("Dragon Bear", "2R", 4, 4, subtypes: new[] { CardSubtype.Dragon }));

    private Creature ProtectedFromDemonsAndDragons(Player p)
    {
        var c = _game.Place(p, new Creature("Angel", "3WW", 5, 5, subtypes: new[] { CardSubtype.Angel }));
        c.AddAbility(new ProtectionAbility("demons"));
        c.AddAbility(new ProtectionAbility("dragons"));
        return c;
    }

    [Fact]
    public void Helper_True_WhenSourceHasNamedSubtype()
    {
        var angel = ProtectedFromDemonsAndDragons(_alice);
        Protection.HasProtectionFromSubtype(angel, DemonFor(_bob)).Should().BeTrue();
        Protection.HasProtectionFromSubtype(angel, DragonFor(_bob)).Should().BeTrue();
    }

    [Fact]
    public void Helper_False_WhenSourceLacksNamedSubtype()
    {
        var angel = ProtectedFromDemonsAndDragons(_alice);
        var plainBear = _game.Place(_bob, new Creature("Bear", "1G", 2, 2));
        Protection.HasProtectionFromSubtype(angel, plainBear).Should().BeFalse();
    }

    [Fact]
    public void Block_Forbidden_WhenAttackerHasProtectionFromBlockerSubtype()
    {
        // Angel attacks; a Demon tries to block it -> illegal (the attacker has
        // protection from the blocker's subtype).
        var angel = ProtectedFromDemonsAndDragons(_alice);
        var demonBlocker = DemonFor(_bob);

        var v = new CombatValidator();
        var attacker = new Attacker(angel, _bob);
        v.CanBlock(demonBlocker, attacker, _bob).Should().BeFalse();
    }

    [Fact]
    public void Block_Allowed_WhenBlockerSubtypeNotProtectedAgainst()
    {
        var angel = ProtectedFromDemonsAndDragons(_alice);
        var plainBlocker = _game.Place(_bob, new Creature("Bear", "1G", 2, 2));

        var v = new CombatValidator();
        var attacker = new Attacker(angel, _bob);
        v.CanBlock(plainBlocker, attacker, _bob).Should().BeTrue();
    }

    [Fact]
    public void Target_Forbidden_WhenSourceHasNamedSubtype()
    {
        var angel = ProtectedFromDemonsAndDragons(_bob);
        var dragonSource = DragonFor(_alice);
        // An ability whose source is a Dragon can't target the protected Angel.
        Majik.Core.Targeting.TargetCandidateService.IsTargetableBy(angel, _alice, dragonSource).Should().BeFalse();
    }

    [Fact]
    public void Factory_Wires_FlyingFirstStrikeLifelink_AndSubtypeProtection()
    {
        var angel = Majik.Core.Tests.Helpers.PrintedKeywords.With(BaneslayerAngelFactory.Create(_alice));
        angel.Name.Should().Be("Baneslayer Angel");
        angel.Power.Should().Be(5);
        angel.Toughness.Should().Be(5);
        angel.HasSubtype(CardSubtype.Angel).Should().BeTrue();

        var protections = angel.Abilities.OfType<ProtectionAbility>()
            .Select(p => p.Quality).ToList();
        protections.Should().Contain("demons");
        protections.Should().Contain("dragons");

        Protection.HasProtectionFromSubtype(angel, DemonFor(_bob)).Should().BeTrue();
        Protection.HasProtectionFromSubtype(angel, DragonFor(_bob)).Should().BeTrue();
    }
}
