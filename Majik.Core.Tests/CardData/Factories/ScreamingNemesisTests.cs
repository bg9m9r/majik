using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>Card shape and live damage consequences for Screaming Nemesis.</summary>
[Trait("Color", "R")]
public class ScreamingNemesisTests : IDisposable
{
    private readonly TestGame _game = new(bob: new(Deck: ["Wastes"]), carol: new());
    private Player _alice => _game.Alice;

    [Fact]
    public void ScreamingNemesis_Is_Spirit_3_3_WithHaste()
    {
        var nem = (Creature)_game.Game.CreateCard(_alice, "Screaming Nemesis");

        nem.Name.Should().Be("Screaming Nemesis");
        nem.ManaCost.Should().Be("{2}{R}");
        nem.HasType(CardType.Creature).Should().BeTrue();
        nem.HasSubtype(CardSubtype.Spirit).Should().BeTrue();
        nem.BasePower.Should().Be(3);
        nem.BaseToughness.Should().Be(3);
        nem.Owner.Should().BeSameAs(_alice);
        nem.Controller.Should().BeSameAs(_alice);

        CombatAbilities.HasHaste(nem).Should().BeTrue(
            "Haste keyword marker is wired (CR 702.10)");
    }
    [Fact]
    public void ScreamingNemesis_HasDamageReceivedTrigger_ActiveOnBattlefieldOnly()
    {
        var nem = (Creature)_game.Game.CreateCard(_alice, "Screaming Nemesis");

        var triggers = nem.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Should().HaveCount(1);

        var trigger = triggers[0];
        trigger.ActiveZones.Should().Contain(ZoneType.Battlefield);
        trigger.ActiveZones.Should().NotContain(ZoneType.Hand);
        trigger.ActiveZones.Should().NotContain(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ReturningDamageToACreatureLeavesPlayersFreeToGainLife()
    {
        var nemesis = _game.Place(_game.Bob, "Screaming Nemesis");
        var victim = _game.Place(_alice, "Grizzly Bears");
        var bolt = _game.Place(_alice, "Lightning Bolt", ZoneType.Hand);
        var damage = _game.Record<DamageDealtEvent>();
        _game.AddMana(_alice, "{R}");
        _game.Script(_game.Bob).QueueTargets([victim]);

        (await _game.CastAsync(_alice, bolt, nemesis)).Should().BeTrue();
        await _game.ResolveAsync();

        victim.Zone.Should().Be(ZoneType.Graveyard);
        damage.Should().ContainSingle(e => e.SourceCard == nemesis && e.TargetCard == victim && e.Amount == 3);
        _alice.GainLife(4);
        _alice.LifeTotal.Should().Be(24);
    }

    [Theory]
    [InlineData(false, false, 18, 24)]
    [InlineData(true, false, 24, 24)]
    [InlineData(false, true, 24, 18)]
    public async Task OnlyThePlayerActuallyDamagedCannotGainLifeOnTheNextTurn(
        bool prevent, bool redirect, int aliceLife, int carolLife)
    {
        var nemesis = _game.Place(_game.Bob, "Screaming Nemesis");
        var shock = _game.Place(_alice, "Shock", ZoneType.Hand);
        _game.AddMana(_alice, "{R}");
        _game.Script(_game.Bob).QueueTargets([_alice]);
        if (prevent || redirect)
            _game.Services.Replacements.Register(new ChangeDamage(nemesis, redirect ? _game.Carol : null));

        (await _game.CastAsync(_alice, shock, nemesis)).Should().BeTrue();
        await _game.ResolveAsync();
        await _game.RunTurnAsync(_game.Bob);

        _game.Script(_game.Bob).TargetRequestsSeen.Should().ContainSingle();
        _alice.GainLife(4);
        _game.Carol.GainLife(4);
        _alice.LifeTotal.Should().Be(aliceLife);
        _game.Carol.LifeTotal.Should().Be(carolLife);
    }

    private sealed class ChangeDamage(ICard source, Player? recipient) : IReplacementEffect<DamageIntent>
    {
        public bool OneShot => true;
        public object? Tag => null;

        public bool Applies(DamageIntent intent, IReadOnlyList<object> history) => ReferenceEquals(intent.Source, source);

        public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) =>
            recipient is null ? null : intent with { TargetPlayer = recipient };
    }

    public void Dispose() => _game.Dispose();
}
