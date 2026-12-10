using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class AbilityRecoveryTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task ReplaysTheChosenLoyaltyAbilityWithFreshIds(int firstSeat, bool threeSeats)
    {
        GameFacade Position()
        {
            var table = threeSeats ? LiveTable.Create(new Seat(), new Seat(), new Seat()) : LiveTable.Create(new Seat(), new Seat());
            var facade = table.Facade;
            var walker = new Planeswalker("Test Walker", "{3}", 3);
            walker.AddAbility(new LoyaltyAbility(walker, +1, () => { }));
            walker.AddAbility(new LoyaltyAbility(walker, -2, () => { }));
            facade.Place(facade.Seats[firstSeat], walker, ZoneType.Battlefield);
            return facade;
        }

        using var game = Position();
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var sub = game.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await game.StartFullGameAsync(firstPlayerSlot: firstSeat, rng: new GameRandom(19), ct: timeout.Token);
        ActivateLoyaltyAbilityCommand? chosen = null;
        while (chosen is null)
        {
            var prompt = await prompts.Reader.ReadAsync(timeout.Token);
            GameCommand answer;
            if (prompt.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(true);
            else if (prompt.ExpectedKinds.Contains(nameof(ActivateLoyaltyAbilityCommand)))
            {
                var offer = prompt.LegalActions!.ActivatableAbilities.Last(a => a.Kind == "Loyalty");
                answer = chosen = new ActivateLoyaltyAbilityCommand(offer.PermanentInstanceId, offer.AbilityId);
            }
            else answer = new PassPriorityCommand();
            await game.SubmitAsync(answer with { PlayerId = prompt.PlayerId }, timeout.Token);
        }

        var saved = JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(game.SaveSnapshot()))!;
        using var restored = await GameFacade.FromSnapshot(saved, Position, ct: timeout.Token);
        var permanent = restored.Seats[firstSeat].Zones.Battlefield.GetCards().OfType<Planeswalker>().Single();
        permanent.Loyalty.Should().Be(1);
        var action = (ActivateLoyaltyAbilityCommand)restored.Log.Actions.Last().Command;
        action.PermanentInstanceId.Should().Be(permanent.InstanceId).And.NotBe(chosen.PermanentInstanceId);
        action.LoyaltyAbilityId.Should().NotBe(chosen.LoyaltyAbilityId);
    }
}
