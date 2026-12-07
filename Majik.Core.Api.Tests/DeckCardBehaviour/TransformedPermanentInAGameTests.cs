using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4417 — a transforming double-faced permanent with its back face up has
/// only the back face's characteristics (CR 712.8e): name, types, colours,
/// abilities, power and toughness. Its mana value is still the front face's.
/// Anywhere else, and front face up, it has the front face's (CR 712.8a,
/// 712.8d). Real games through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TransformedPermanentInAGameTests
{
    private const string Delver = "Delver of Secrets";
    private const string Aberration = "Insectile Aberration";
    private const string Student = "Tamiyo, Inquisitive Student";
    private const string Scholar = "Tamiyo, Seasoned Scholar";
    private const string Cauldron = "Agatha's Soul Cauldron";

    /// <summary>A library of instants, so Delver's upkeep always reveals one.</summary>
    private static string[] Instants => Enumerable.Repeat("Lightning Bolt", 20).ToArray();

    private static CardSnapshotDto Shown(LiveTable t, ICard card) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards.Concat(p.Graveyard.Cards).Concat(p.Hand.Cards))
            .Single(c => c.InstanceId == card.InstanceId);

    /// <summary>Alice casts Delver on turn 1; it transforms at her turn-3
    /// upkeep, and <paramref name="then"/> runs from that main phase on.</summary>
    private static Func<PromptDto, GameCommand?> DelverThen(LiveTable t, ICard delver, Func<PromptDto, GameCommand?> then)
    {
        var cast = false;
        return p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(delver); }
            return delver is Card { MdfcState.IsBackFace: true } ? then(p) : null;
        };
    }

    [Fact]
    public async Task TransformedDelver_IsShownAsInsectileAberration()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Delver], Battlefield: ["Island"], Library: Instants, Wastes: 0),
            new Seat());
        var delver = t.In(t.Alice, ZoneType.Hand, Delver);
        CardSnapshotDto? front = null, back = null;

        await t.RunAsync(DelverThen(t, delver, _ => { back ??= Shown(t, delver); return null; }), p =>
        {
            if (front is null && delver.Zone == ZoneType.Battlefield) front = Shown(t, delver);
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        front.Should().NotBeNull();
        front!.Name.Should().Be(Delver);
        front.Subtypes.Should().BeEquivalentTo("Human", "Wizard");
        back.Should().NotBeNull("Delver transformed at the turn-3 upkeep");
        back!.Name.Should().Be(Aberration);
        back.Types.Should().Equal("Creature");
        back.Subtypes.Should().BeEquivalentTo("Human", "Insect");
        back.Colors.Should().Equal("Blue");
        (back.Power, back.Toughness).Should().Be((3, 2));
        back.Keywords.Should().Equal("Flying");
        back.ManaCost.Should().BeEmpty("the back face has no mana cost");
        back.ManaValue.Should().Be(1, "CR 712.8e: the front face's mana value");
        back.Abilities.Should().NotContain(a => a.Kind == "Triggered", "the upkeep trigger is the front face's");

        delver.Name.Should().Be(Aberration);
        CardNames.Of(delver).Should().Equal(Aberration);
    }

    [Theory]
    [InlineData("Lightning Bolt", "Mountain", ZoneType.Graveyard)]
    [InlineData("Unsummon", "Island", ZoneType.Hand)]
    public async Task TransformedDelver_LeavingTheBattlefield_IsDelverOfSecretsAgain(string spell, string land, ZoneType to)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Delver, spell], Battlefield: ["Island", land], Library: Instants, Wastes: 0),
            new Seat());
        var delver = t.In(t.Alice, ZoneType.Hand, Delver);
        var removal = t.In(t.Alice, ZoneType.Hand, spell);
        t.PreferTargets.Add(delver.InstanceId);
        var sent = false;
        CardSnapshotDto? after = null;

        var script = DelverThen(t, delver, _ =>
        {
            if (sent) return null;
            sent = true;
            return LiveTable.Cast(removal);
        });

        await t.RunAsync(p =>
        {
            if (sent && after is null && delver.Zone == to) after = Shown(t, delver);
            return script(p);
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull();
        after!.Name.Should().Be(Delver);
        after.Subtypes.Should().BeEquivalentTo("Human", "Wizard");
        after.ManaCost.Should().Be("{U}");
        delver.Name.Should().Be(Delver);
        ((Card)delver).MdfcState!.IsBackFace.Should().BeFalse();
    }

    [Theory]
    [InlineData(Aberration, false)]
    [InlineData(Delver, true)]
    public async Task PithingNeedle_StopsTheTransformedPermanentByItsBackFaceNameOnly(string named, bool offered)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Delver, "Pithing Needle"], Battlefield: ["Island", "Wastes", Cauldron],
                Graveyard: ["Walking Ballista"], Library: Instants, Wastes: 0),
            new Seat());
        var delver = t.In(t.Alice, ZoneType.Hand, Delver);
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, Cauldron);
        var ballista = t.In(t.Alice, ZoneType.Graveyard, "Walking Ballista");
        t.PreferNames.Add(named);
        var step = 0;
        bool? pingOffered = null;

        await t.RunAsync(DelverThen(t, delver, p =>
        {
            switch (step)
            {
                case 0:
                    step++;
                    return LiveTable.Cast(needle);
                case 1:
                    step++;
                    // Delver gets a +1/+1 counter, and so Walking Ballista's abilities.
                    t.TargetOrder.Enqueue(ballista.InstanceId);
                    t.TargetOrder.Enqueue(delver.InstanceId);
                    var exile = p.LegalActions!.ActivatableAbilities.First(a => a.PermanentInstanceId == cauldron.InstanceId);
                    return new ActivateAbilityCommand(cauldron.InstanceId, exile.AbilityId);
                default:
                    // "Remove a +1/+1 counter: deals 1 damage": needs no mana.
                    pingOffered ??= p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == delver.InstanceId);
                    return null;
            }
        }), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        needle.Zone.Should().Be(ZoneType.Battlefield);
        ballista.Zone.Should().Be(ZoneType.Exile);
        pingOffered.Should().Be(offered);
    }

    [Fact]
    public async Task LegendRule_ReadsTheFaceThatIsUp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Student, "Concentrate", "Concentrate"],
                Battlefield: [Student, .. Enumerable.Repeat("Island", 10)]),
            new Seat());
        var students = t.Alice.Zones.Battlefield.GetCards().Concat(t.Alice.Zones.Hand.GetCards())
            .Where(c => c.Name == Student).ToList();
        var draws = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Concentrate").ToList();
        (string, string)? bothInPlay = null;
        var step = 0;
        var bobHadATurn = false;
        t.Observe = _ => bobHadATurn |= !t.AliceTurn;

        await t.RunAsync(_ =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0:
                    step = 1;
                    return LiveTable.Cast(draws[0]);   // the third card drawn: transform
                case 1:
                    step = 2;
                    return LiveTable.Cast(students[1]);
                case 2 when students.All(s => s.Zone == ZoneType.Battlefield):
                    // CR 704.5j — different names, so both stay.
                    bothInPlay = (students[0].Name, students[1].Name);
                    step = 3;
                    return null;
                case 3 when bobHadATurn:
                    step = 4;
                    return LiveTable.Cast(draws[1]);   // her third card this turn
                default:
                    return null;
            }
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        bothInPlay.Should().Be((Scholar, Student));
        // Both are now Tamiyo, Seasoned Scholar: one goes, and is the front card again.
        students.Count(s => s.Zone == ZoneType.Battlefield).Should().Be(1);
        students.Single(s => s.Zone == ZoneType.Battlefield).Name.Should().Be(Scholar);
        students.Single(s => s.Zone == ZoneType.Graveyard).Name.Should().Be(Student);
        var shown = Shown(t, students.Single(s => s.Zone == ZoneType.Battlefield));
        shown.Types.Should().Equal("Planeswalker");
        shown.Subtypes.Should().Equal("Tamiyo");
        shown.Supertypes.Should().Equal("Legendary");
        shown.Colors.Should().BeEquivalentTo("Blue", "Green");
        shown.Loyalty.Should().Be(2);
        (shown.Power, shown.Toughness).Should().Be(((int?)null, (int?)null));
        shown.Keywords.Should().BeEmpty("flying is the front face's");
    }

    [Fact]
    public async Task EchoingTruth_SameName_IsTheNameOfTheFaceThatIsUp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Delver, "Echoing Truth"], Battlefield: ["Island", "Island", "Island"],
                Library: Instants, Wastes: 0),
            new Seat(Hand: [Delver], Battlefield: ["Island"]));
        var delver = t.In(t.Alice, ZoneType.Hand, Delver);
        var truth = t.In(t.Alice, ZoneType.Hand, "Echoing Truth");
        var theirs = t.In(t.Bob, ZoneType.Hand, Delver); // Bob's library is Wastes: his stays a Delver
        t.PreferTargets.Add(delver.InstanceId);
        var sent = false;
        var bobCast = false;

        await t.RunAsync(DelverThen(t, delver, _ =>
        {
            if (sent) return null;
            sent = true;
            return LiveTable.Cast(truth);
        }), _ =>
        {
            if (bobCast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            bobCast = true;
            return LiveTable.Cast(theirs);
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        delver.Zone.Should().Be(ZoneType.Hand);
        theirs.Zone.Should().Be(ZoneType.Battlefield, "it is named Delver of Secrets, not Insectile Aberration");
    }
}
