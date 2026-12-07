using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4492: a mana ability's mana cost is paid in full or the ability is not
/// activated (CR 601.2h, 602.2b, 605.3; CR 732.1). With only Cavern of Souls'
/// creature-spell mana floating, an ability that costs mana is not offered, and
/// asking for it anyway changes nothing: no mana, no tap, no sacrifice, no draw.
/// Real games through <see cref="GameFacade"/>, deck-built cards, a remote seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaAbilityCostRefusedInAGameTests
{
    [Theory]
    [InlineData("Fire-Lit Thicket", "G", 1)]
    [InlineData("Graven Cairns", "B", 1)]
    [InlineData("Rakdos Signet", "B", 1)]
    [InlineData("Chromatic Star", "W", 1)]
    [InlineData("Chromatic Sphere", "W", 1)]
    [InlineData("Shimmering Grotto", "W", 1)]
    [InlineData("Cascading Cataracts", "W", 5)]
    public async Task OnlyCreatureSpellManaFloating_TheCostedAbilityIsNotActivated(string source, string colour, int caverns)
    {
        // Cavern's coloured mana for the cost's own colour: {B} for the
        // Cairns' {B/R}, {G} for the rest.
        var floated = source == "Graven Cairns" ? "B" : "G";
        var t = LiveTable.Create(new Seat(
            Battlefield: Enumerable.Repeat("Cavern of Souls", caverns).Append(source).ToArray()), new Seat());
        var permanent = (Permanent)t.In(t.Alice, ZoneType.Battlefield, source);
        var feeders = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Cavern of Souls").ToList();
        var stage = 0;
        (int Pool, int Hand, int Life) before = default, after = default;
        bool? listedAsManaSource = null;

        // Read at the first prompt after the attempt, in the same step: the
        // pool empties as the step ends (CR 500.4). That prompt is Alice's again,
        // or Bob's when the refused command made the table pass.
        void ReadAfter()
        {
            if (stage != feeders.Count + 1) return;
            stage++;
            after = (t.Alice.ManaPool.Total, t.Alice.Zones.Hand.GetCards().Count(), t.Alice.LifeTotal);
        }

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (stage < feeders.Count) return new ActivateManaAbilityCommand(feeders[stage++].InstanceId, floated);
            if (stage == feeders.Count)
            {
                stage++;
                before = (t.Alice.ManaPool.Total, t.Alice.Zones.Hand.GetCards().Count(), t.Alice.LifeTotal);
                listedAsManaSource = p.LegalActions?.ActivatableAbilities
                    .Any(a => a.PermanentInstanceId == permanent.InstanceId && a.Kind == PriorityLegalActions.ManaKind);
                return new ActivateManaAbilityCommand(permanent.InstanceId, colour);
            }
            ReadAfter();
            return null;
        }, bob: _ => { ReadAfter(); return null; }, maxTurns: 1);

        before.Pool.Should().Be(caverns, "Cavern's creature-spell mana is floating");
        after.Should().Be(before, "a cost that cannot be paid reverses the activation (CR 732.1)");
        permanent.IsTapped.Should().BeFalse();
        permanent.Zone.Should().Be(ZoneType.Battlefield);
        // A filter land and the Grotto also have a free "{T}: Add {C}".
        var hasAFreeAbility = source is "Fire-Lit Thicket" or "Graven Cairns" or "Shimmering Grotto" or "Cascading Cataracts";
        listedAsManaSource.Should().Be(hasAFreeAbility, "the ability that costs mana is not offered");
    }

    [Theory]
    [InlineData("Fire-Lit Thicket", "G", "Forest", "G", 2)]
    [InlineData("Rakdos Signet", "B", "Wastes", "C", 2)]
    [InlineData("Chromatic Star", "W", "Wastes", "C", 1)]
    public async Task UnrestrictedManaFloating_PaysTheCost_AndTheAbilityMakesItsMana(
        string source, string colour, string feeder, string feederColour, int poolAfter)
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { feeder, source }), new Seat());
        var land = t.In(t.Alice, ZoneType.Battlefield, feeder);
        var permanent = (Permanent)t.In(t.Alice, ZoneType.Battlefield, source);
        var stage = 0;
        var pool = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (stage == 0) { stage = 1; return new ActivateManaAbilityCommand(land.InstanceId, feederColour); }
            if (stage == 1) { stage = 2; return new ActivateManaAbilityCommand(permanent.InstanceId, colour); }
            if (stage == 2) { stage = 3; pool = t.Alice.ManaPool.Total; }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        pool.Should().Be(poolAfter, "the one floating mana paid the {1} or {R/G} and the ability's mana was added");
    }
}
