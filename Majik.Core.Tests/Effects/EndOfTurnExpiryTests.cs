using FluentAssertions;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class EndOfTurnExpiryTests
{
    private readonly TestGame _game = new();

    [Fact]
    public async Task GiantGrowthEquivalent_PumpExpiresAtEndOfTurn()
    {
        var continuous = _game.Services.Effects;

        var alice = _game.Alice;
        var bob = _game.Bob;
        for (var i = 0; i < 5; i++)
        {
            _game.Place(alice, "Mountain", ZoneType.Library);
        }

        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));

        // Apply "Giant Growth": +3/+3 until end of turn
        continuous.Register(new PumpUntilEndOfTurnEffect(bear, 3, 3));
        bear.Power.Should().Be(5);

        _game.SetAgent(alice, new DeterministicBotAgent());
        _game.SetAgent(bob, new DeterministicBotAgent());

        await _game.RunTurnAsync(alice, turn: 2);

        // After end-of-turn cleanup, pump expires.
        bear.Power.Should().Be(2);
    }

    private sealed class PumpUntilEndOfTurnEffect : ContinuousEffect
    {
        private readonly Creature _target;
        private readonly int _p, _t;
        public PumpUntilEndOfTurnEffect(Creature target, int p, int t)
        {
            _target = target; _p = p; _t = t;
        }
        public override Layer Layer => Layer.PT_Modify;
        public override bool ExpiresAtEndOfTurn => true;
        public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
        public override void Apply(CreatureCharacteristics chars)
        { chars.Power += _p; chars.Toughness += _t; }
    }
}
