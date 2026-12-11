using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class LandTypeGrantedAbilitiesInAGameTests
{
    [Fact]
    public async Task MoonAfterUrzasSecondChapterKeepsTheEarnedConstructAndMana()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Urza's Saga", "Blood Moon"],
            Battlefield: ["Mountain", "Mountain", "Mountain", "Wastes", "Wastes"]), new Seat());
        var saga = (Permanent)t.In(t.Alice, ZoneType.Hand, "Urza's Saga");
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        bool played = false, cast = false, activated = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount != 0) return null;
            if (!played)
            {
                played = true;
                return new PlayLandCommand(saga.InstanceId);
            }
            if (!cast && saga.EffectiveAbilities.OfType<IActivatedAbility>().Any())
            {
                cast = true;
                return LiveTable.Cast(moon);
            }
            if (activated || moon.Zone != ZoneType.Battlefield) return null;
            var grant = saga.EffectiveAbilities.OfType<IActivatedAbility>().Single();
            activated = true;
            EffectiveManaAbilities.For(saga, t.Facade.ContinuousEffects).Select(a => a.ManaGenerated.ToString())
                .Should().BeEquivalentTo(["C", "R"]);
            return new ActivateAbilityCommand(saga.InstanceId, grant.Id);
        }, maxTurns: 3);
        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Construct");
    }

    [Fact]
    public async Task MoonBeforeEntryRemovesPrintedChaptersAndKeepsALaterManaGrant()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Urza's Saga", "Opt"], Battlefield: ["Blood Moon", "Mutavault"]), new Seat());
        var saga = (Permanent)t.In(t.Alice, ZoneType.Hand, "Urza's Saga");
        var land = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var opt = t.In(t.Alice, ZoneType.Hand, "Opt");
        t.Facade.ContinuousEffects.Register(AbilityEffects.Gains(land, GrantedAbility.Activated("{T}: Add {U}.",
            static p => new ManaAbility(p, p.Controller!, ManaCost.Parse("U"))), untilEndOfTurn: false));
        await t.RunAsync(t.InMain(() => new PlayLandCommand(saga.InstanceId), () => LiveTable.Cast(opt)));
        t.Problems.Should().BeEmpty();
        saga.Zone.Should().Be(ZoneType.Battlefield);
        saga.EffectiveAbilities.OfType<IManaAbility>().Should().BeEmpty();
        opt.Zone.Should().Be(ZoneType.Graveyard);
        land.IsTapped.Should().BeTrue();
    }
}
