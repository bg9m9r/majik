using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Definitions;

[Trait("Category", "Guard")]
public sealed class CopiedFactoryDepartureTriggersGuardTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ZoneType.Graveyard, false)]
    [InlineData(ZoneType.Graveyard, true)]
    [InlineData(ZoneType.Exile, false)]
    public async Task AFactoryTokenCopySeesItsOwnDepartureAsItsPrintedCardDoes(ZoneType destination, bool sacrifice)
    {
        var rows = typeof(NamedCardFactory).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<CardNameAttribute>())
            .Select(attribute => EmbeddedCardRepository.Shared.GetByName(attribute.Name))
            .OfType<CardEntity>().DistinctBy(row => row.Name).OrderBy(row => row.Name);

        var mismatches = new List<string>();
        var covered = 0;
        foreach (var row in rows)
        {
            using var game = new TestGame();
            var faces = CopiedTriggersGuardTests.Faces(game, row);
            foreach (var (face, donor) in faces)
            {
                if (!donor.Abilities.OfType<ITriggeredAbility>().Any(t => t.Condition.EventType == typeof(CardMovedEvent)
                    || sacrifice && t.Condition.EventType == typeof(PermanentSacrificedEvent))) continue;

                // Compare the token copy against the same printed abilities on a token.
                // A "nontoken" intervening condition can legitimately rule out the copy.
                donor.IsToken = true;
                game.Place(game.Alice, donor);
                var expected = await ReadDeparture(game, donor, destination, sacrifice);
                if (expected.Count == 0) continue;
                var copy = CopyFromDeparture(game, donor, expected[0]);
                if (copy is null)
                {
                    mismatches.Add($"{face}: the copy could not enter");
                    continue;
                }
                covered++;
                var actual = await ReadDeparture(game, copy, destination, sacrifice);
                output.WriteLine($"{face}\t{(sacrifice ? "Sacrificed" : destination.ToString())}\t{CardImplementation.IsPlayable(row, out _)}\t{expected.Count}\t{actual.Count}");
                if (expected.Count != actual.Count)
                    mismatches.Add($"{face}: expected {expected.Count}, fired {actual.Count}");
            }
        }

        output.WriteLine($"Departure triggers exercised on {covered} factory faces.");
        covered.Should().BeGreaterThan(0);
        mismatches.Should().BeEmpty();
    }

    private static async Task<List<CardMovedEvent>> ReadDeparture(TestGame game, Permanent card, ZoneType destination, bool sacrifice)
    {
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        if (sacrifice)
            await game.Services.Zones.SacrificeAsync(card, ResolutionContext.For(game.Alice, null, game.Context(), chosenTargets: null));
        else game.Leave(card, destination);
        return fired.Where(e => ReferenceEquals(e.Ability.Source, card))
            .Select(e => e.TriggeringEvent is PermanentSacrificedEvent sacrificed ? sacrificed.Move : e.TriggeringEvent)
            .OfType<CardMovedEvent>()
            .Where(e => ReferenceEquals(e.DepartedCard, card)).ToList();
    }

    private static Permanent? CopyFromDeparture(TestGame game, Permanent donor, CardMovedEvent departure)
    {
        var bear = game.Place(game.Alice, "Grizzly Bears");
        var grave = game.Place(game.Bob, "Grizzly Bears", ZoneType.Graveyard);
        var host = new object[] { bear, grave, game.Alice, game.Bob }.FirstOrDefault(host => AuraEnchant.CanEnchant(donor, host));
        return TokenFactory.CreateCopies(donor, game.Alice, sourceObject: departure.ObjectThatLeft,
            auraEntry: AuraEntry.AttachedTo(host)).SingleOrDefault();
    }
}
