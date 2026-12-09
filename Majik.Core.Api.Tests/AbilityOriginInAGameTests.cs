using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.LayerMatrix;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5351 — a card snapshot says, for every keyword and every ability, whether
/// it is native to the card or added by an effect, and which card added it. One
/// answer from the layer system (CR 613.1f): native is the object's copiable
/// values (printed, or copied, CR 707.2); anything else is added, with the
/// source object of the effect (a copy effect's exceptions too, CR 707.9b).
/// Real games through the facade; the client shows what is added in blue
/// (majik.client#267).
/// </summary>
[Trait("Category", "LayerMatrix")]
public sealed class AbilityOriginInAGameTests
{
    private static KeywordDto Keyword(CardSnapshotDto card, string name) =>
        card.KeywordDetails!.Single(k => k.Name == name);

    private static void Native(KeywordDto k) =>
        (k.Added, k.AddedByCardId, k.AddedByCardName).Should().Be((false, (Guid?)null, (string?)null), $"{k.Name} is native");

    private static void AddedBy(KeywordDto k, ICard by) =>
        (k.Added, k.AddedByCardId, k.AddedByCardName).Should().Be((true, (Guid?)by.InstanceId, (string?)by.Name), $"{k.Name} is added by {by.Name}");

    [Fact]
    public async Task AKeywordAnEquipmentGives_IsAddedByIt_AndOnePrintedAndGrantedIsNative()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Swiftfoot Boots", "Goblin Guide", "Grizzly Bears", "Mountain"]),
            new Seat());
        var boots = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Swiftfoot Boots");
        var guide = t.In(t.Alice, ZoneType.Battlefield, "Goblin Guide");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        CardSnapshotDto? before = null, guideAfter = null, bearsAfter = null;

        await t.RunAsync(Look.InMain(t,
            () => { before = Look.At(t, guide); t.TargetOrder.Enqueue(guide.InstanceId); return Equip(boots); },
            () => { guideAfter = Look.At(t, guide); bearsAfter = Look.At(t, bears); return null; }));

        t.Problems.Should().BeEmpty();
        before!.KeywordDetails.Should().ContainSingle().Which.Name.Should().Be("Haste");
        Native(Keyword(before, "Haste"));

        guideAfter!.Keywords.Should().BeEquivalentTo("Haste", "Hexproof");
        Native(Keyword(guideAfter, "Haste")); // printed and granted: native
        AddedBy(Keyword(guideAfter, "Hexproof"), boots);
        bearsAfter!.KeywordDetails.Should().BeEmpty("the equipment is on the other creature");
    }

    [Fact]
    public async Task AGroupGrantOfATriggeredAbility_IsAddedByItsPermanent_AndTheBearersOwnAreNative()
    {
        // "All artifacts have 'At the beginning of your upkeep, sacrifice this artifact unless you pay {1}.'"
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kataki, War's Wage", "Mind Stone"]),
            new Seat());
        var kataki = t.In(t.Alice, ZoneType.Battlefield, "Kataki, War's Wage");
        var stone = t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        CardSnapshotDto? stoneShown = null, katakiShown = null;

        await t.RunAsync(Look.InMain(t, () => { stoneShown = Look.At(t, stone); katakiShown = Look.At(t, kataki); return null; }));

        t.Problems.Should().BeEmpty();
        var given = stoneShown!.Abilities.Where(a => a.Kind == "Triggered").ToList();
        given.Should().ContainSingle("the upkeep trigger Kataki gives every artifact").Which.Should()
            .BeEquivalentTo(new { Added = true, AddedByCardId = (Guid?)kataki.InstanceId, AddedByCardName = "Kataki, War's Wage" },
                o => o.ExcludingMissingMembers());
        stoneShown.Abilities.Where(a => a.Kind != "Triggered").Should().OnlyContain(a => !a.Added, "what Mind Stone prints is its own");
        katakiShown!.Abilities.Should().OnlyContain(a => !a.Added && a.AddedByCardId == null && a.AddedByCardName == null);
    }

    [Fact]
    public async Task GainsUntilEndOfTurn_IsAddedByTheSpell_AndIsGoneNextTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Crash Through"], Battlefield: ["Serra Angel", "Mountain"]),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, "Crash Through");
        var angel = t.In(t.Alice, ZoneType.Battlefield, "Serra Angel");
        CardSnapshotDto? before = null, during = null, later = null;
        var castOn = 0;

        await t.RunAsync(p =>
        {
            if (!Look.Ready(t, p) || t.StackCount > 0) return null;
            if (before is null)
            {
                if (!t.AliceTurn || !t.IsMain) return null;
                before = Look.At(t, angel);
                castOn = t.Facade.CurrentTurn;
                return LiveTable.Cast(spell);
            }
            if (during is null) { during = Look.At(t, angel); return null; }
            if (t.Facade.CurrentTurn > castOn) later ??= Look.At(t, angel);
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        before!.Keywords.Should().BeEquivalentTo("Flying", "Vigilance");
        before.KeywordDetails!.Should().OnlyContain(k => !k.Added);

        during!.Keywords.Should().Contain("Trample");
        AddedBy(Keyword(during, "Trample"), spell);
        Native(Keyword(during, "Flying"));
        Native(Keyword(during, "Vigilance"));

        later.Should().NotBeNull("Alice got priority on a later turn");
        later!.Keywords.Should().BeEquivalentTo("Flying", "Vigilance");
        later.KeywordDetails!.Should().OnlyContain(k => !k.Added, "the grant ended with the turn");
    }

    [Fact]
    public async Task ACounterThatGivesAKeyword_IsAddedByThePermanentThatHasIt()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears"]), new Seat());
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        bears.Counters.Add(new CounterType("Flying"), 1);
        CardSnapshotDto? shown = null;

        await t.RunAsync(Look.InMain(t, () => { shown = Look.At(t, bears); return null; }));

        t.Problems.Should().BeEmpty();
        shown!.Keywords.Should().Equal("Flying");
        AddedBy(Keyword(shown, "Flying"), bears);
    }

    [Fact]
    public async Task ACopyHasWhatItCopiedAsItsOwn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Phantasmal Image"], Battlefield: ["Island", "Island", "Serra Angel"]),
            new Seat());
        var image = t.In(t.Alice, ZoneType.Hand, "Phantasmal Image");
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == "Serra Angel").Id]);
        };
        CardSnapshotDto? shown = null;

        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(image),
            () => { shown = Look.At(t, image); return null; }));

        t.Problems.Should().BeEmpty();
        shown!.Keywords.Should().BeEquivalentTo("Flying", "Vigilance");
        shown.KeywordDetails!.Should().OnlyContain(k => !k.Added, "a copy's copied keywords are its own (CR 707.2)");
    }

    [Fact]
    public async Task AStolenCreature_KeepsItsOwnAbilitiesAsNative()
    {
        var t = LiveTable.Create(new Seat(), new Seat(Battlefield: ["Serra Angel"]));
        var angel = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Serra Angel");
        t.Facade.Game.Services.Effects.Register(Majik.Core.Effects.ControlEffects.Gain(angel, t.Alice));
        CardSnapshotDto? stolen = null;

        await t.RunAsync(Look.InMain(t, () => { stolen = Look.At(t, angel); return null; }));

        t.Problems.Should().BeEmpty();
        angel.Controller.Should().BeSameAs(t.Alice, "an effect gave Alice control (CR 613.1b)");
        stolen!.Keywords.Should().BeEquivalentTo("Flying", "Vigilance");
        stolen.KeywordDetails!.Should().OnlyContain(k => !k.Added, "control changes no copiable value");
        stolen.Abilities.Should().OnlyContain(a => !a.Added);
    }

    [Fact]
    public async Task AnAbilityAGrantingPermanentGives_IsAddedByIt_AndTheBearersOwnAreNative()
    {
        const string cauldron = "Agatha's Soul Cauldron";
        var t = LiveTable.Create(
            new Seat(Battlefield: [cauldron, "Badgermole Cub", "Swamp"], Graveyard: ["Walking Ballista"]),
            new Seat());
        var cub = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Badgermole Cub");
        var granter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, cauldron);
        var ballista = t.In(t.Alice, ZoneType.Graveyard, "Walking Ballista");
        IReadOnlyList<AbilityDto>? shown = null;

        await t.RunAsync(Look.InMain(t,
            () =>
            {
                t.TargetOrder.Enqueue(ballista.InstanceId);
                t.TargetOrder.Enqueue(cub.InstanceId);
                var exile = granter.Abilities.OfType<ActivatedAbility>().First(a => a.GrantedFrom is null);
                return new ActivateAbilityCommand(granter.InstanceId, exile.Id);
            },
            () => { shown = Look.At(t, cub).Abilities; return null; }));

        t.Problems.Should().BeEmpty();
        var granted = shown!.Where(a => a.GrantedFromCardName == "Walking Ballista").ToList();
        granted.Should().HaveCount(2, "Walking Ballista's two activated abilities");
        granted.Should().OnlyContain(a => a.Added && a.AddedByCardId == granter.InstanceId && a.AddedByCardName == cauldron);
        shown!.Where(a => a.GrantedFromCardName is null).Should().OnlyContain(a => !a.Added,
            "what the Cub prints is its own");
    }

    private static ActivateAbilityCommand Equip(Permanent equipment) =>
        new(equipment.InstanceId, equipment.Abilities.OfType<ActivatedAbility>().First().Id);
}
