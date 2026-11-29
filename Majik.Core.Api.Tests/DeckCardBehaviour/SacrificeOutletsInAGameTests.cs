using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3683 — a sacrifice made to pay a cost is a sacrifice (CR 701.16a), so
/// "Whenever a player sacrifices a permanent" payoffs see it. Alice casts
/// Mayhem Devil ("Whenever a player sacrifices a permanent, Mayhem Devil deals
/// 1 damage to any target.") from mana floated off her Swamp and Mountains,
/// then sacrifices Grizzly Bears to one of her outlets; the Devil's trigger
/// hits Bob. Real games through <see cref="GameFacade"/>, deck-built cards, a
/// remote seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SacrificeOutletsInAGameTests
{
    [Theory]
    [InlineData("Viscera Seer", false, 0)]
    [InlineData("Goblin Bombardment", false, 1)]
    [InlineData("Phyrexian Tower", true, 0)]
    public async Task SacrificeCost_PublishesTheSacrifice_AndMayhemDevilTriggers(string outlet, bool manaAbility, int outletDamageToBob)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Mayhem Devil" },
                Battlefield: new[] { outlet, "Grizzly Bears", "Swamp", "Mountain", "Mountain" }),
            new Seat());
        var devil = t.In(t.Alice, ZoneType.Hand, "Mayhem Devil");
        var source = t.In(t.Alice, ZoneType.Battlefield, outlet);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lands = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name is "Swamp" or "Mountain").Cast<Permanent>().ToList();
        t.PreferNames.Add("Grizzly Bears");
        var sacrifices = new List<PermanentSacrificedEvent>();
        t.Facade.EventBus.Subscribe<PermanentSacrificedEvent>(sacrifices.Add);
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (devil.Zone == ZoneType.Hand)
            {
                if (lands.FirstOrDefault(l => !l.IsTapped) is { } land)
                    return new ActivateManaAbilityCommand(land.InstanceId, land.Name == "Swamp" ? "B" : "R");
                return LiveTable.Cast(devil);
            }
            if (devil.Zone != ZoneType.Battlefield) return null;
            sent = true;
            if (manaAbility) return new ActivateManaAbilityCommand(source.InstanceId, "B");
            var ability = source.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
            return new ActivateAbilityCommand(source.InstanceId, ability.Id);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        devil.Zone.Should().Be(ZoneType.Battlefield);
        bears.Zone.Should().Be(ZoneType.Graveyard, $"Grizzly Bears was sacrificed to pay {outlet}'s cost");
        sacrifices.Should().ContainSingle(e => ReferenceEquals(e.SacrificedCard, bears), "CR 701.16a — the cost's sacrifice is published");
        t.Bob.LifeTotal.Should().Be(20 - 1 - outletDamageToBob, "Mayhem Devil's trigger saw the sacrifice and dealt 1 damage to Bob");
    }
}
