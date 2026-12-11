using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Simulation;
using Majik.Core.Effects;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

[Trait("Category", "Guard")]
public sealed class FactorySourceCaptureGuardTests
{
    [Fact]
    public async Task EveryFactoryAbilityAndRegistrationCanHoldAnyPermanentAsItsSource()
    {
        // Rule 707.2. Probe the built graph, including handwritten fields, generic
        // helpers and nested closures. A chosen target may legitimately have its
        // own type. Substitute only the source, before choosing any targets.
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue);
        var failures = await GuardSweep.SelectAsync(rows.Chunk(64), batch =>
        {
            using var game = new TestGame();
            var bearer = new Permanent("Copy", "", [CardType.Artifact]);
            bearer.SetOwner(game.Alice);
            bearer.SetController(game.Alice);
            var errors = new List<string>();
            foreach (var row in batch)
            {
                var registrations = new CopiedRegistrations(game.Services);
                foreach (var (name, card) in CopiedTriggersGuardTests.Faces(game, row))
                {
                    var binding = SimRebinder.ForCopiedAbility(card, bearer, game.Bob, game.Alice);
                    try
                    {
                        foreach (var ability in card.Abilities) binding.Rebind(ability);
                        var gifts = new CopyGifts(bearer, ObjectTracking.ThisObject);
                        var outcome = registrations.Collect(card, game.Game, gifts, binding);
                        errors.AddRange(outcome.NotCarried.Select(reason => $"{name}: {reason}"));
                    }
                    catch (InvalidCastException ex)
                    {
                        errors.Add($"{name}: {ex.Message} ({ex.TargetSite?.Name})");
                    }
                    registrations = new CopiedRegistrations(game.Services);
                }
            }
            return Task.FromResult(errors);
        });
        failures.SelectMany(f => f).Should().BeEmpty("a factory's source must accept the permanent that copies it");
    }
}
