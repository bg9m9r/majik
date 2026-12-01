using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4252 — a triggered ability's targets, for every kind of trigger:
/// <list type="bullet">
///   <item>one that needs a target and has no legal choice is removed as it
///   would be put on the stack (CR 603.3d): it is never on the stack and
///   nothing is asked;</item>
///   <item>one whose every target has become illegal does not resolve
///   (CR 608.2b), so its "you may" is not asked.</item>
/// </list>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TriggerTargetLegalityInAGameTests
{
    private static readonly string[] SevenPlains =
        ["Plains", "Plains", "Plains", "Plains", "Plains", "Plains", "Plains"];

    private const string Emeria = "Emeria, the Sky Ruin";

    /// <summary>Whether a trigger of <paramref name="sourceName"/> was ever seen on the stack.</summary>
    private static Func<PromptDto, GameCommand?> Watch(LiveTable t, string sourceName, Action onSeen) => _ =>
    {
        if (t.Facade.LiveStack.Top is ITriggeredAbility { Source: Majik.Core.Cards.ICard c } && c.Name == sourceName) onSeen();
        return null;
    };

    private static IEnumerable<PromptDto> Asked(LiveTable t, string sourceName) =>
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id
            && (p.YesNoView?.SourceCardName == sourceName || (p.Label ?? "").Contains(sourceName, StringComparison.Ordinal)));

    [Fact]
    public async Task BrutalCathar_NoOpposingCreature_ItsTriggerIsNeverOnTheStack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brutal Cathar"], Battlefield: ["Plains", "Plains", "Plains"]),
            new Seat());
        var cathar = t.In(t.Alice, ZoneType.Hand, "Brutal Cathar");
        var seen = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cathar)), bob: Watch(t, "Brutal Cathar", () => seen = true));

        t.Problems.Should().BeEmpty();
        cathar.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().BeFalse("\"exile target creature an opponent controls\" with no such creature is removed (CR 603.3d)");
        Asked(t, "Brutal Cathar").Should().BeEmpty("a removed trigger asks nothing");
    }

    [Fact]
    public async Task Emeria_NoCreatureCardInTheGraveyard_NoTrigger_NoQuestion()
    {
        var t = LiveTable.Create(new Seat(Battlefield: [Emeria, .. SevenPlains]), new Seat());
        var seen = false;

        await t.RunAsync(_ => null, bob: Watch(t, Emeria, () => seen = true), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        seen.Should().BeFalse("no creature card in Alice's graveyard: no legal target (CR 603.3d)");
        Asked(t, Emeria).Should().BeEmpty("a removed trigger asks nothing, not even its \"you may\"");
    }

    [Fact]
    public async Task Emeria_TargetExiledInResponse_ItsYouMayIsNotAsked()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Emeria, .. SevenPlains], Graveyard: ["Grizzly Bears"]),
            new Seat(Hand: ["Surgical Extraction"], Battlefield: ["Swamp"]));
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var extraction = t.In(t.Bob, ZoneType.Hand, "Surgical Extraction");
        var responded = false;

        await t.RunAsync(_ => null, bob: _ =>
        {
            if (responded || t.Facade.LiveStack.Top is not ITriggeredAbility { Source: Majik.Core.Cards.ICard c } || c.Name != Emeria)
                return null;
            responded = true;
            return LiveTable.Cast(extraction);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue("Emeria's upkeep trigger targeted Grizzly Bears and Bob responded");
        bears.Zone.Should().Be(ZoneType.Exile);
        Asked(t, Emeria).Where(p => p.YesNoView != null)
            .Should().BeEmpty("its only target is gone, so it does not resolve (CR 608.2b) and nothing is asked");
    }
    // "Up to one" asks for no target (CR 115.1a, 601.2c), so having no
    // candidate is not "no legal choice": the trigger is put on the stack and
    // does the rest of its text. Sword of Light and Shadow, with no creature
    // card in Alice's graveyard: she still gains 3 life.
    [Fact]
    public async Task SwordOfLightAndShadow_NoCreatureCardToReturn_StillGains3()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Plains", "Plains", "Grizzly Bears", "Sword of Light and Shadow"]), new Seat());
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var sword = t.In(t.Alice, ZoneType.Battlefield, "Sword of Light and Shadow");
        t.PreferTargets.Add(bears.InstanceId);
        t.Attack.Add(bears.InstanceId);
        var equipped = false;

        await t.RunAsync(p =>
        {
            if (equipped || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var equip = p.LegalActions?.ActivatableAbilities?.FirstOrDefault(a => a.PermanentInstanceId == sword.InstanceId);
            if (equip is null) return null;
            equipped = true;
            return new ActivateAbilityCommand(sword.InstanceId, equip.AbilityId);
        });

        t.Problems.Should().BeEmpty();
        equipped.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty();
        t.Bob.LifeTotal.Should().BeLessThan(20, "the equipped Bears dealt combat damage");
        t.Alice.LifeTotal.Should().Be(23, "an \"up to one\" trigger with no candidate still resolves: \"you gain 3 life\"");
    }
    private static readonly string[] ArcboundLands = ["Forest", "Forest", "Forest", "Mountain", "Mountain", "Mountain"];

    // Modular (CR 702.43a): "When this creature dies, you may put its +1/+1
    // counters on target artifact creature." Arcbound Worker dies alone: no
    // artifact creature to target, so the trigger is removed (CR 603.3d).
    [Fact]
    public async Task ArcboundWorker_DiesAlone_NoTrigger_NoQuestion()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Arcbound Worker", "Lightning Bolt"], Battlefield: ArcboundLands),
            new Seat());
        var worker = t.In(t.Alice, ZoneType.Hand, "Arcbound Worker");
        t.PreferTargets.Add(worker.InstanceId);
        var seen = false;

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(worker), () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt"))),
            bob: Watch(t, "Arcbound Worker", () => seen = true));

        t.Problems.Should().BeEmpty();
        worker.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().BeFalse("no artifact creature to target: the modular trigger is removed (CR 603.3d)");
        Asked(t, "Arcbound Worker").Should().BeEmpty("a removed trigger asks nothing");
    }

    // Its only target, Ornithopter, is bolted in response: the trigger does
    // not resolve (CR 608.2b) and its "you may" is not asked.
    [Fact]
    public async Task ArcboundWorker_TargetBoltedInResponse_ItsYouMayIsNotAsked()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Arcbound Worker", "Lightning Bolt"], Battlefield: [.. ArcboundLands, "Ornithopter"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var worker = t.In(t.Alice, ZoneType.Hand, "Arcbound Worker");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var bobsBolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(worker.InstanceId);
        t.PreferTargets.Add(thopter.InstanceId);
        var responded = false;

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(worker), () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt"))),
            bob: _ =>
            {
                if (responded || t.Facade.LiveStack.Top is not ITriggeredAbility { Source: Majik.Core.Cards.ICard c } || c.Name != "Arcbound Worker")
                    return null;
                responded = true;
                return LiveTable.Cast(bobsBolt);
            });

        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue("the modular trigger targeted Ornithopter and Bob responded");
        thopter.Zone.Should().Be(ZoneType.Graveyard);
        Asked(t, "Arcbound Worker").Where(p => p.YesNoView != null)
            .Should().BeEmpty("its only target is gone, so it does not resolve (CR 608.2b) and nothing is asked");
    }
}
