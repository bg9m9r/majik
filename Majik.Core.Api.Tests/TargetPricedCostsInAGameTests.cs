using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5148 — a cost that depends on the targets (CR 601.2c before 601.2f, and
/// 602.2b for abilities) is offered when some legal choice makes it payable,
/// and paid for the targets chosen. Colossus Hammer's equip is {8}; targeting
/// Fervent Champion it is {5}.
/// </summary>
public sealed class TargetPricedCostsInAGameTests
{
    [Fact]
    public async Task EquipIsOffered_AndPaid_WithExactlyTheReducedMana()
    {
        var t = Equipping("Colossus Hammer", lands: 5, "Fervent Champion", "Grizzly Bears");
        var champion = t.In(t.Alice, ZoneType.Battlefield, "Fervent Champion");
        var asked = new List<Guid>();
        t.TargetAnswer = p =>
        {
            asked.AddRange((p.Candidates ?? []).Select(c => c.InstanceId));
            return null;
        };

        var played = await Equip(t, "Colossus Hammer", "Fervent Champion");

        asked.Should().Equal([champion.InstanceId], "only a target whose total can be paid is listed");
        played.Offered.Should().Equal(true);
        played.Tapped.Should().Equal(5);
        Bearer(t, "Colossus Hammer").Should().Be("Fervent Champion");
        t.Problems.Should().BeEmpty();
    }

    /// <summary>The creature without the reduction is no answer to the target
    /// prompt, and backing out leaves nothing paid (CR 732.1).</summary>
    [Fact]
    public async Task EquipWithTheReducedMana_CannotTargetAnotherCreature()
    {
        var t = Equipping("Colossus Hammer", lands: 5, "Fervent Champion", "Grizzly Bears");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        Task? named = null;
        t.TargetAnswer = p =>
        {
            named = t.Facade.SubmitAsync(new ChooseTargetsCommand([bears.InstanceId]) { PlayerId = p.PlayerId });
            return new CancelCastCommand();
        };

        var played = await Equip(t, "Colossus Hammer", "Grizzly Bears");

        await FluentActions.Awaiting(() => named!).Should().ThrowAsync<Exception>("{5} does not pay {8}");
        played.Tapped.Should().Equal(0);
        Bearer(t, "Colossus Hammer").Should().BeNull();
    }

    [Fact]
    public async Task EquipIsNotOffered_WhenNoTargetMakesItPayable()
    {
        var t = Equipping("Colossus Hammer", lands: 4, "Fervent Champion", "Grizzly Bears");

        var played = await Equip(t, "Colossus Hammer", "Fervent Champion");

        played.Offered.Should().Equal(false);
        Bearer(t, "Colossus Hammer").Should().BeNull();
    }

    [Theory]
    [InlineData("Fervent Champion", 5, "Grizzly Bears", 13)]
    [InlineData("Grizzly Bears", 8, "Fervent Champion", 13)]
    public async Task ASecondEquip_IsPricedForItsOwnTarget(string first, int afterFirst, string second, int afterBoth)
    {
        var t = Equipping("Colossus Hammer", lands: 13, "Fervent Champion", "Grizzly Bears");

        var played = await Equip(t, "Colossus Hammer", first, second);

        played.Tapped.Should().Equal(afterFirst, afterBoth);
        Bearer(t, "Colossus Hammer").Should().Be(second);
        var equip = Gear(t, "Colossus Hammer").Abilities.OfType<EquipActivatedAbility>().Single();
        equip.Costs.OfType<ManaCostCost>().Single().CostFor(t.Alice).ToBraceString()
            .Should().Be("{8}", "the cost does not read the targets of an earlier activation");
        t.Problems.Should().BeEmpty();
    }

    /// <summary>After equipping the Champion, the {5} left does not pay Grizzly
    /// Bears' {8}: only the Champion is listed again.</summary>
    [Fact]
    public async Task ASecondEquip_DoesNotKeepTheEarlierTargetsReduction()
    {
        var t = Equipping("Colossus Hammer", lands: 10, "Fervent Champion", "Grizzly Bears");
        var champion = t.In(t.Alice, ZoneType.Battlefield, "Fervent Champion");
        var asked = new List<Guid[]>();
        t.TargetAnswer = p =>
        {
            asked.Add((p.Candidates ?? []).Select(c => c.InstanceId).ToArray());
            return null;
        };

        var played = await Equip(t, "Colossus Hammer", "Fervent Champion", "Grizzly Bears");

        asked.Should().HaveCount(2);
        asked[1].Should().Equal(champion.InstanceId);
        played.Tapped.Should().Equal(5, 10);
        Bearer(t, "Colossus Hammer").Should().Be("Fervent Champion");
        t.Problems.Should().BeEmpty();
    }

    /// <summary>Ghostfire Blade's own discount ({3}, {1} for a colorless
    /// creature) goes through the same check.</summary>
    [Fact]
    public async Task AnEquipmentsOwnTargetDiscount_IsOffered_WithExactlyTheReducedMana()
    {
        var t = Equipping("Ghostfire Blade", lands: 1, "Ornithopter", "Grizzly Bears");

        var played = await Equip(t, "Ghostfire Blade", "Ornithopter");

        played.Offered.Should().Equal(true);
        played.Tapped.Should().Equal(1);
        Bearer(t, "Ghostfire Blade").Should().Be("Ornithopter");
        t.Problems.Should().BeEmpty();
    }

    /// <summary>A spell with two targets, either of which may earn the
    /// reduction: {4}{U}, or {1}{U} when it targets your own permanent.</summary>
    [Fact]
    public async Task ASpellWithATargetDiscount_IsOffered_WithExactlyTheReducedMana()
    {
        const string spell = "This Town Ain't Big Enough";
        var t = LiveTable.Create(
            new Seat(Hand: [spell], Battlefield: ["Grizzly Bears", "Island", "Island"]),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var offered = false;
        t.Observe = p => offered |= p.PlayerId == t.Alice.Id
            && p.LegalActions?.CastableCardIds.Contains(card.InstanceId) == true;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)));

        offered.Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Hand);
        t.Problems.Should().BeEmpty();
    }

    /// <param name="Offered">Whether the equip was listed before each activation.</param>
    /// <param name="Tapped">The lands tapped after each activation, in all.</param>
    private sealed record Played(List<bool> Offered, List<int> Tapped);

    private static LiveTable Equipping(string equipment, int lands, params string[] creatures) => LiveTable.Create(
        new Seat(Battlefield: [equipment, .. creatures, .. Enumerable.Repeat("Wastes", lands)]),
        new Seat());

    private static Permanent Gear(LiveTable t, string equipment) =>
        (Permanent)t.In(t.Alice, ZoneType.Battlefield, equipment);

    private static string? Bearer(LiveTable t, string equipment) => (Gear(t, equipment).AttachedTo as ICard)?.Name;

    /// <summary>Activates the equip ability once for each of
    /// <paramref name="bearers"/>, in the first main phase.</summary>
    private static async Task<Played> Equip(LiveTable t, string equipment, params string[] bearers)
    {
        var gear = Gear(t, equipment);
        var equip = gear.Abilities.OfType<EquipActivatedAbility>().Single();
        var played = new Played([], []);
        var listed = false;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.LegalActions is { } legal)
                listed = legal.ActivatableAbilities.Any(a => a.AbilityId == equip.Id);
        };

        int Tapped() => t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);
        var steps = new List<Func<GameCommand?>>();
        foreach (var name in bearers)
        {
            steps.Add(() =>
            {
                if (played.Offered.Count > 0) played.Tapped.Add(Tapped());
                played.Offered.Add(listed);
                t.PreferTargets.Clear();
                t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, name).InstanceId);
                // An activation that is not offered is not sent.
                return listed ? new ActivateAbilityCommand(gear.InstanceId, equip.Id) : null;
            });
        }
        steps.Add(() =>
        {
            played.Tapped.Add(Tapped());
            return null;
        });

        await t.RunAsync(t.InMain([.. steps]));
        return played;
    }
}
