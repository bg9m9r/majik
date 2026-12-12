using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>Card shape and live damage choices for Boros Reckoner.</summary>
public class BorosReckonerTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void BorosReckoner_Is_MinotaurWizard_3_3_AtHybridCost()
    {
        var rec = (Creature)_game.Game.CreateCard(_alice, "Boros Reckoner");

        rec.Name.Should().Be("Boros Reckoner");
        rec.ManaCost.Should().Be("{R/W}{R/W}{R/W}");
        rec.HasType(CardType.Creature).Should().BeTrue();
        rec.HasSubtype(CardSubtype.Minotaur).Should().BeTrue();
        rec.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        rec.BasePower.Should().Be(3);
        rec.BaseToughness.Should().Be(3);
        rec.Owner.Should().BeSameAs(_alice);
        rec.Controller.Should().BeSameAs(_alice);

        CombatAbilities.HasFirstStrike(rec).Should().BeTrue(
            "First strike keyword marker is wired (CR 702.7)");
    }

    [Fact]
    public void NamedCardFactory_Dispatches_BorosReckoner()
    {
        var card = NamedCardFactory.Create("Boros Reckoner", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Boros Reckoner");
        card.HasSubtype(CardSubtype.Minotaur).Should().BeTrue();
        card.HasSubtype(CardSubtype.Wizard).Should().BeTrue();
        ((Creature)card).BasePower.Should().Be(3);
        ((Creature)card).BaseToughness.Should().Be(3);
        card.Owner.Should().Be(_alice);
        card.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1,
            "damage-received trigger is wired");
        card.Abilities.OfType<KeywordAbility>().Should().ContainSingle(k =>
            string.Equals(k.Keyword, "First strike", System.StringComparison.OrdinalIgnoreCase),
            "First strike keyword marker is wired");
    }

    [Fact]
    public void BorosReckoner_HasDamageReceivedTrigger_ActiveOnBattlefieldOnly()
    {
        var rec = (Creature)_game.Game.CreateCard(_alice, "Boros Reckoner");

        var triggers = rec.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Should().HaveCount(1);

        var trigger = triggers[0];
        trigger.ActiveZones.Should().Contain(ZoneType.Battlefield);
        trigger.ActiveZones.Should().NotContain(ZoneType.Hand);
        trigger.ActiveZones.Should().NotContain(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ReckonerCanChooseItselfAndItsSecondFiringHasItsOwnTarget()
    {
        var source = _game.Place(_alice, "Boros Reckoner");
        var shock = _game.Place(_bob, "Shock", ZoneType.Hand);
        _game.AddMana(_bob, "{R}");
        var damage = _game.Record<DamageDealtEvent>();
        _game.Script(_alice).QueueTargets([source]);
        _game.Script(_alice).QueueTargets([_bob]);

        (await _game.CastAsync(_bob, shock, source)).Should().BeTrue();
        await _game.ResolveAsync();

        _game.Script(_alice).TargetRequestsSeen.Should().HaveCount(2);
        source.Zone.Should().Be(ZoneType.Graveyard);
        _bob.LifeTotal.Should().Be(18);
        damage.Where(e => e.SourceCard == source).Select(e => (e.TargetCard, e.TargetPlayer, e.Amount))
            .Should().Equal((source, null, 2), (null, _bob, 2));
    }

    [Theory]
    [InlineData(2, true, 0)]
    [InlineData(1, true, 1)]
    [InlineData(0, false, 0)]
    public async Task OnlyDamageActuallyDealtToReckonerCounts(int prevented, bool hitReckoner, int reflected)
    {
        var source = (Permanent)_game.Place(_alice, "Boros Reckoner");
        var target = hitReckoner ? source : _game.Place(_alice, "Grizzly Bears");
        if (prevented > 0)
            _game.Services.Replacements.Register(new PreventNextNDamageToCreatureShield(source, prevented));
        var shock = _game.Place(_bob, "Shock", ZoneType.Hand);
        _game.AddMana(_bob, "{R}");
        _game.Script(_alice).QueueTargets([_bob]);

        (await _game.CastAsync(_bob, shock, target)).Should().BeTrue();
        await _game.ResolveAsync();

        _game.Script(_alice).TargetRequestsSeen.Should().HaveCount(reflected > 0 ? 1 : 0);
        _bob.LifeTotal.Should().Be(20 - reflected);
    }

    public void Dispose() => _game.Dispose();
}
