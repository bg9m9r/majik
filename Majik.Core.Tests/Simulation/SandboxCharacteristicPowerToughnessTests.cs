using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Simulation;

/// <summary>#4432 — the bot's copy of a game sizes a Tarmogoyf from both graveyards.</summary>
public sealed class SandboxCharacteristicPowerToughnessTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void ACopiedTarmogoyf_CountsBothCopiedGraveyards()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var effects = _game.Services.Effects;
        var goyf = TarmogoyfFactory.Create(alice).InGame(effects, alice, bob);
        _game.Place(alice, goyf);
        var mountain = new Land("Mountain");
        mountain.SetOwner(bob);
        _game.Place(bob, mountain, ZoneType.Graveyard);

        var sandbox = SandboxGame.From(
            new[] { alice, bob },
            rng: new GameRandom(seed: 1),
            agentFactory: _ => new DeterministicBotAgent());

        var copy = (Creature)sandbox.State.PlayerFor(alice).Zones.Battlefield.GetCards().Single();
        (copy.Power, copy.Toughness).Should().Be((1, 2), "a land in the other player's graveyard");
    }
}
