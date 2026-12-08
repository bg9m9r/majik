using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Spells;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Step 7.1 (#4598) — CR 106.6 in real games: a rider is on its unit of mana and
/// does something exactly when that unit pays for a spell it applies to. Each
/// rider kind: "that spell can't be countered" (Cavern of Souls, Delighted
/// Halfling), the same for an instant or sorcery only (Boseiju), and "it gains
/// haste" (Arena of Glory; see also <see cref="RiderManaUnitSelectionInAGameTests"/>).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaRiderMatrixInAGameTests
{
    private static List<ICard> Named(LiveTable t, ZoneType zone, string name) =>
        t.Alice.Zones.GetZone(zone).GetCards().Where(c => c.Name == name).ToList();

    /// <summary>Whether each spell that was on the stack could not be countered.</summary>
    private static Dictionary<Guid, bool> Uncounterable(LiveTable t)
    {
        var seen = new Dictionary<Guid, bool>();
        t.Observe = _ =>
        {
            foreach (var spell in t.Facade.LiveStack.GetAll().OfType<ISpell>())
                seen[spell.Card.InstanceId] = spell.CannotBeCountered;
        };
        return seen;
    }

    private static void Float(LiveTable t, ICard source, Func<ManaAbility, bool> which) =>
        new ManaAbilityActivator(t.Facade.EventBus)
            .ActivateManaAbility(source.Abilities.OfType<ManaAbility>().First(which), t.Alice);

    [Theory]
    [InlineData("Cavern of Souls", "Goblin Guide", "R", "Mountain")]
    [InlineData("Delighted Halfling", "Isamaru, Hound of Konda", "W", "Plains")]
    public async Task ARestrictedRiderUnit_MarksOnlyTheSpellItPays(string source, string rider, string color, string land)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [rider, "Grizzly Bears"], Battlefield: [source, land, "Forest", "Forest"]),
            new Seat());
        var uncounterable = Uncounterable(t);
        var paidByRider = t.In(t.Alice, ZoneType.Hand, rider);
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var made = t.In(t.Alice, ZoneType.Battlefield, source);

        await t.RunAsync(t.InMain(
            () => { Float(t, made, a => a.SpendRestriction is not null && a.ManaGenerated.ToString() == color); return LiveTable.Cast(paidByRider); },
            () => LiveTable.Cast(bears)));

        t.Problems.Should().BeEmpty();
        uncounterable[paidByRider.InstanceId].Should().BeTrue("the rider unit paid for it");
        uncounterable[bears.InstanceId].Should().BeFalse("the Forests paid for it");
    }

    [Theory]
    [InlineData("Lightning Strike", "Mountain", true)]
    [InlineData("Grizzly Bears", "Forest", false)]
    public async Task BoseijusUnit_MarksAnInstantItPays_AndNoOtherSpell(string spellName, string land, bool marked)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [spellName], Battlefield: ["Boseiju, Who Shelters All", land]),
            new Seat());
        var uncounterable = Uncounterable(t);
        var spell = t.In(t.Alice, ZoneType.Hand, spellName);
        var boseiju = t.In(t.Alice, ZoneType.Battlefield, "Boseiju, Who Shelters All");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(
            () => { Float(t, boseiju, _ => true); return LiveTable.Cast(spell); },
            () => null));

        t.Problems.Should().BeEmpty();
        uncounterable[spell.InstanceId].Should().Be(marked);
    }

    [Fact]
    public async Task BoseijusUnit_SpentOnAnAbility_MarksNoLaterSpell()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Boseiju, Who Shelters All", "Mind Stone", "Mountain"],
                Library: ["Island", "Island", "Island"]),
            new Seat());
        var uncounterable = Uncounterable(t);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var boseiju = t.In(t.Alice, ZoneType.Battlefield, "Boseiju, Who Shelters All");
        var stone = t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var draw = stone.Abilities.OfType<ActivatedAbility>().Single();
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(
            () => { Float(t, boseiju, _ => true); return new ActivateAbilityCommand(stone.InstanceId, draw.Id); },
            () => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        stone.Zone.Should().Be(ZoneType.Graveyard, "the ability was paid with Boseiju's mana and resolved");
        uncounterable[bolt.InstanceId].Should().BeFalse("Boseiju's mana was spent on the ability, not on the Bolt");
    }

    [Fact]
    public async Task ArenaExertUnitsSpentOnAnInstant_GiveNoLaterCreatureHaste()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Strike", "Grim Lavamancer"], Battlefield: ["Arena of Glory", "Mountain", "Mountain"]),
            new Seat());
        var arena = t.In(t.Alice, ZoneType.Battlefield, "Arena of Glory");
        var mountains = Named(t, ZoneType.Battlefield, "Mountain");
        var strike = t.In(t.Alice, ZoneType.Hand, "Lightning Strike");
        var creature = t.In(t.Alice, ZoneType.Hand, "Grim Lavamancer");
        bool? haste = null;
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(mountains[0].InstanceId, "R"),
            () => { Float(t, arena, a => a.ManaGenerated.Red == 2); return LiveTable.Cast(strike); },
            () => LiveTable.Cast(creature),
            () => { haste = ((Creature)creature).HasEffectiveKeyword("Haste"); return null; }));

        t.Problems.Should().BeEmpty();
        haste.Should().BeFalse("both exert units paid for the instant; the Mountain paid for the creature");
    }
}
