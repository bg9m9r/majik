using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4343 — a player can back out of an activation at its targets and X prompts
/// (CR 602.2b: they come before any cost is paid; CR 732.1: the game returns to
/// the moment before the activation), with the same <c>CancelCastCommand</c> a
/// cast uses. Nothing is paid, tapped or put on the stack, and the same
/// priority prompt returns. Prompts of a triggered ability never offer it.
/// There is no modal activated ability in the pool whose mode is chosen at
/// activation (ActivationPipeline: "choose mode, TODO"), so no mode test.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CancelActivationInAGameTests
{
    private static bool Has(PromptDto p, string kind) => p.ExpectedKinds.Contains(kind);

    private static List<string> WatchEvents(LiveTable t)
    {
        var seen = new List<string>();
        t.Facade.Subscribe(e => { lock (seen) seen.Add(e.Type); });
        return seen;
    }

    /// <summary>The first prompt after <paramref name="cancelled"/> that is Alice's priority.</summary>
    private static PromptDto NextPriority(LiveTable t, PromptDto cancelled)
    {
        lock (t.Prompts)
        {
            return t.Prompts.SkipWhile(p => !ReferenceEquals(p, cancelled)).Skip(1)
                .First(p => Has(p, nameof(PassPriorityCommand)));
        }
    }

    [Fact]
    public async Task Cauldron_CancelledAtItsTargetPrompt_WithTheOnlyTargetInTheOpponentsGraveyard_RewindsTheActivation()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var cauldron = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var bobBears = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        var ability = cauldron.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        var events = WatchEvents(t);
        t.CancelAt = p => Has(p, nameof(ChooseTargetsCommand));

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(cauldron.InstanceId, ability.Id)));

        t.Problems.Should().BeEmpty();
        PromptDto targets;
        lock (t.Prompts) targets = t.Prompts.First(p => Has(p, nameof(ChooseTargetsCommand)));
        targets.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "CR 602.2b — nothing is paid yet, so the player can back out");
        targets.Candidates!.Select(c => c.InstanceId).Should().Contain(bobBears.InstanceId);
        cauldron.IsTapped.Should().BeFalse("CR 732.1 — {T} was never paid");
        bobBears.Zone.Should().Be(ZoneType.Graveyard, "nothing was exiled");
        t.StackCount.Should().Be(0);
        lock (events) events.Should().NotContain(e => e.Contains("AbilityActivated"), "no event says it was activated");
        var again = NextPriority(t, targets);
        again.PlayerId.Should().Be(t.Alice.Id, "a cancelled activation does not pass priority");
        again.ExpectedKinds.Should().Contain(nameof(ActivateAbilityCommand));
        again.LegalActions!.ActivatableAbilities.Should().Contain(a => a.PermanentInstanceId == cauldron.InstanceId,
            "the same priority prompt returns, the Cauldron still offered");
    }

    [Fact]
    public async Task AnXActivation_CancelledAtItsXPrompt_PaysAndTapsNothing()
    {
        // Tameshi: "{X}{W}, Return a land you control to its owner's hand: ..."
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Tameshi, Reality Architect", "Plains", "Plains", "Plains"], Graveyard: ["Pithing Needle"]),
            new Seat());
        var tameshi = t.In(t.Alice, ZoneType.Battlefield, "Tameshi, Reality Architect");
        var needle = t.In(t.Alice, ZoneType.Graveyard, "Pithing Needle");
        var ability = tameshi.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        t.PreferTargets.Add(needle.InstanceId);
        var events = WatchEvents(t);
        t.CancelAt = p => Has(p, nameof(ChooseXCommand));

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(tameshi.InstanceId, ability.Id)));

        t.Problems.Should().BeEmpty();
        PromptDto x;
        lock (t.Prompts) x = t.Prompts.First(p => Has(p, nameof(ChooseXCommand)));
        x.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "an activation's X prompt can be cancelled");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "X is chosen before anything is paid");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().HaveCount(3, "no land was returned");
        needle.Zone.Should().Be(ZoneType.Graveyard);
        t.StackCount.Should().Be(0);
        lock (events) events.Should().NotContain(e => e.Contains("AbilityActivated"));
        NextPriority(t, x).PlayerId.Should().Be(t.Alice.Id);
    }

    [Fact]
    public async Task ALoyaltyActivation_CancelledAtItsTargetPrompt_KeepsItsLoyaltyAndItsOncePerTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Liliana of the Veil"], Battlefield: ["Swamp", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Llanowar Elves"]));
        var liliana = t.In(t.Alice, ZoneType.Hand, "Liliana of the Veil");
        t.CancelAt = p => Has(p, nameof(ChooseTargetsCommand));

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(liliana),
            () =>
            {
                var minus2 = ((Planeswalker)liliana).EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == -2);
                return new ActivateLoyaltyAbilityCommand(liliana.InstanceId, minus2.Id);
            }));

        t.Problems.Should().BeEmpty();
        PromptDto targets;
        lock (t.Prompts) targets = t.Prompts.First(p => Has(p, nameof(ChooseTargetsCommand)));
        targets.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        ((Planeswalker)liliana).Loyalty.Should().Be(3, "the loyalty cost was never paid");
        t.In(t.Bob, ZoneType.Battlefield, "Llanowar Elves").Should().NotBeNull();
        NextPriority(t, targets).ExpectedKinds.Should().Contain(nameof(ActivateLoyaltyAbilityCommand));
    }

    [Fact]
    public async Task ALoyaltyActivation_CancelledOnce_CanBeActivatedAgainThatTurn()
    {
        // CR 606.3 — the once-per-turn mark is made when the loyalty cost is
        // paid, which a cancelled activation never reaches.
        var t = LiveTable.Create(
            new Seat(Hand: ["Liliana of the Veil"], Battlefield: ["Swamp", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Llanowar Elves"]));
        var liliana = t.In(t.Alice, ZoneType.Hand, "Liliana of the Veil");
        var cancelled = 0;
        t.CancelAt = p => Has(p, nameof(ChooseTargetsCommand)) && cancelled++ == 0;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(liliana),
            () =>
            {
                var minus2 = ((Planeswalker)liliana).EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == -2);
                return new ActivateLoyaltyAbilityCommand(liliana.InstanceId, minus2.Id);
            },
            () =>
            {
                var minus2 = ((Planeswalker)liliana).EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == -2);
                return new ActivateLoyaltyAbilityCommand(liliana.InstanceId, minus2.Id);
            }));

        t.Problems.Should().BeEmpty();
        cancelled.Should().BeGreaterThan(0);
        ((Planeswalker)liliana).Loyalty.Should().Be(1, "the second activation after the cancel paid -2 once");
    }

    [Fact]
    public async Task ATriggeredAbilitysTargetPrompt_NeverOffersCancel()
    {
        // Badgermole Cub: "When this creature enters, earthbend 1" (target land you control).
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub"], Battlefield: ["Forest", "Forest", "Forest"]),
            new Seat());
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cub)));

        t.Problems.Should().BeEmpty();
        List<PromptDto> prompts;
        lock (t.Prompts) prompts = t.Prompts.Where(p => Has(p, nameof(ChooseTargetsCommand))).ToList();
        prompts.Should().NotBeEmpty("the enters trigger asks for its target");
        prompts.Should().OnlyContain(p => !Has(p, nameof(CancelCastCommand)), "a triggered ability's targets are not an activation (CR 603.3d)");
    }
}
