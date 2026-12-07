using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>#4171 review: last-known information (CR 603.10a) is the permanent as it was, layers included.
/// An animated Mutavault that dies was a creature on the battlefield, so it is a creature dying.</summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AnimatedLandDyingInAGameTests
{
    [Fact]
    public async Task AnAnimatedMutavaultSacrificed_IsACreatureDying_LkiAndMidnightReaper()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Midnight Reaper", "Viscera Seer", "Mutavault", "Wastes", "Wastes"]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var seer = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var animate = vault.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 0 && a.Effects.Any(e => (e.Description ?? "").Contains("creature", StringComparison.OrdinalIgnoreCase)));
        var outlet = seer.Abilities.OfType<ActivatedAbility>().First();
        CardMovedEvent? moved = null;
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => { if (ReferenceEquals(e.Card, vault) && e.FromZone == ZoneType.Battlefield) moved = e; });
        t.PreferTargets.Add(vault.InstanceId);
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step = 1; return new ActivateAbilityCommand(vault.InstanceId, animate.Id); }
            if (step == 1 && vault.Zone == ZoneType.Battlefield) { step = 2; return new ActivateAbilityCommand(seer.InstanceId, outlet.Id); }
            return null;
        }, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        vault.Zone.Should().Be(ZoneType.Graveyard);
        moved.Should().NotBeNull();
        moved!.LkiHasType(CardType.Creature).Should().BeTrue("the animated Mutavault was a creature on the battlefield (CR 603.10a)");
        t.Alice.LifeTotal.Should().Be(19, "Midnight Reaper: a nontoken creature you control died (CR 700.4)");
    }
}
