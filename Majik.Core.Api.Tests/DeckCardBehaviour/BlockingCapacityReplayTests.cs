using System.Text.Json;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

public sealed class BlockingCapacityReplayTests
{
    [Fact]
    public async Task ReplayAtBlockersRestoresThePrintedAndResolvedPermissions()
    {
        static LiveTable Position()
        {
            var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears"]), new Seat());
            var definition = CardDefinition.Creature("Fixture Guard", "{1}", 2, 2)
                .WithAbility(RuleEffects.AdditionalBlocks(Selector.Source, 1));
            var guard = (Permanent)DefinitionBuild.Build(definition, table.Bob);
            guard.AddAbility(new ActivatedAbility(guard, table.Bob,
                effects: [Fx.Inline("Block two more this turn", () =>
                    table.Bob.Game!.Services.Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 2)))]));
            table.Facade.Place(table.Bob, guard, ZoneType.Battlefield);
            table.Attack.Add(table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
            return table;
        }

        static long? Capacity(GameFacade game) => game.Bob.Game!.Services.Effects.BlockingCapacity(
            game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single());

        var table = Position();
        using var game = table.Facade;
        GameSnapshot? saved = null;
        long? atBlockers = null;
        table.Observe = prompt =>
        {
            if (!prompt.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) return;
            atBlockers = Capacity(game);
            saved = game.SaveSnapshot();
        };
        var activated = false;
        await table.RunAsync(_ => null, prompt =>
        {
            if (activated || prompt.LegalActions?.ActivatableAbilities.FirstOrDefault() is not { } offer) return null;
            activated = true;
            return new ActivateAbilityCommand(offer.PermanentInstanceId, offer.AbilityId);
        });
        table.Problems.Should().BeEmpty();
        atBlockers.Should().Be(4L);
        Capacity(game).Should().Be(2L);
        var snapshot = JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(saved))!;
        using var restored = await GameFacade.FromSnapshot(snapshot, () => Position().Facade).WaitAsync(HangGuard.Bound);
        Capacity(restored).Should().Be(4L);
    }
}
