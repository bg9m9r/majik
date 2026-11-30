using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3888 — a creature sacrificed to pay a cost dies (CR 700.4, 701.16a), so
/// its dies triggers fire. Yawgmoth, Thran Physician sacrifices Young Wolf:
/// undying returns it with a +1/+1 counter (CR 702.93a); sacrificed again
/// with that counter on it, it stays dead. Real game: deck-built cards, both
/// creatures cast from hand through the dispatcher, both seats scripted.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class YawgmothSacrificesYoungWolfInAGameTests
{
    [Fact]
    public async Task YoungWolf_SacrificedToYawgmoth_ReturnsOnce_ThenStaysDead()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Young Wolf", "Yawgmoth, Thran Physician" },
                Battlefield: new[] { "Forest", "Swamp", "Swamp", "Swamp", "Swamp" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var wolfCard = t.In(t.Alice, ZoneType.Hand, "Young Wolf");
        var yawgmoth = t.In(t.Alice, ZoneType.Hand, "Yawgmoth, Thran Physician");
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        // The -1/-1 counter goes on Bob's Craw Wurm, never on the Wolf.
        t.PreferTargets.Add(wurm.InstanceId);

        Permanent? Wolf() => t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == "Young Wolf");
        int PlusOnes(Permanent p) => p.Counters.Count(CounterType.PlusOnePlusOne);
        var sacrificesSent = 0;
        var castWolf = false;
        var castYawgmoth = false;
        var seenWithCounter = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!castWolf) { castWolf = true; return LiveTable.Cast(wolfCard); }
            if (!castYawgmoth && Wolf() is not null) { castYawgmoth = true; return LiveTable.Cast(yawgmoth); }
            if (yawgmoth.Zone != ZoneType.Battlefield || Wolf() is not { } wolf) return null;
            var plus = PlusOnes(wolf);
            if (plus == 1) seenWithCounter = true;
            if (sacrificesSent == 0 && plus == 0 || sacrificesSent == 1 && plus == 1)
            {
                var ability = p.LegalActions?.ActivatableAbilities?.FirstOrDefault(a => a.PermanentInstanceId == yawgmoth.InstanceId && a.Kind == "Activated");
                if (ability is null) return null;
                sacrificesSent++;
                return new ActivateAbilityCommand(yawgmoth.InstanceId, ability.AbilityId);
            }
            return null;
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        castYawgmoth.Should().BeTrue("Young Wolf and Yawgmoth were cast");
        sacrificesSent.Should().BeGreaterThan(0, "Yawgmoth was activated, sacrificing Young Wolf");
        seenWithCounter.Should().BeTrue(
            "undying returned Young Wolf to the battlefield with a +1/+1 counter after the first sacrifice (CR 702.93a)");
        sacrificesSent.Should().Be(2, "the returned Young Wolf was sacrificed again");
        Wolf().Should().BeNull("with a +1/+1 counter on it, undying does not return it a second time");
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Young Wolf").Should().Be(1);
        t.Alice.LifeTotal.Should().Be(18, "each activation paid 1 life");
        wurm.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(2, "each activation put a -1/-1 counter on Craw Wurm");
    }
}
