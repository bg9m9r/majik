using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Real-game proofs, with deck-built cards cast or played through the
/// dispatcher, of two Yawg deck lines:
/// <list type="bullet">
/// <item>Yawgmoth, Thran Physician line 2: "Pay 1 life, Sacrifice another
/// creature: Put a -1/-1 counter on up to one target creature and draw a card."</item>
/// <item>Overgrown Tomb line 1: "As this land enters, you may pay 2 life. If you
/// don't, it enters tapped." (CR 614.12, 305.7 shock land replacement)</item>
/// </list>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class YawgmothAndShockLandLinesInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";

    private static Guid SacrificeAbilityId(Permanent yawgmoth) =>
        yawgmoth.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.Any(c => c is SacrificeAnotherCreatureCost)).Id;

    private static Permanent? OnBattlefield(Majik.Core.Players.Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == name);

    /// <summary>
    /// "Sacrifice another creature" (CR 109.1, 701.16a): Yawgmoth is cast and
    /// alone on Alice's side (Bob has a creature); its ability is never offered.
    /// </summary>
    [Fact]
    [DeckValidation.Validates(Yawgmoth, 2)]
    public async Task Yawgmoth_WithNoOtherCreatureOfYours_IsNotActivatable()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { Yawgmoth }, Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp", "Swamp", "Swamp" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var card = t.In(t.Alice, ZoneType.Hand, Yawgmoth);
        var cast = false;
        var promptsWithYawgmothOut = 0;
        var offered = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (OnBattlefield(t.Alice, Yawgmoth) is { } y)
            {
                promptsWithYawgmothOut++;
                var id = SacrificeAbilityId(y);
                if (p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) == true) offered = true;
                // Offered or not, try it: nothing may happen.
                if (promptsWithYawgmothOut == 1) return new ActivateAbilityCommand(y.InstanceId, id);
            }
            return null;
        }

        await t.RunAsync(Alice);

        OnBattlefield(t.Alice, Yawgmoth).Should().NotBeNull("Yawgmoth was cast and resolved");
        promptsWithYawgmothOut.Should().BeGreaterThan(0);
        offered.Should().BeFalse("Yawgmoth cannot be its own sacrifice, and Bob's creature is not Alice's to sacrifice");
        // The activation sent anyway does nothing: no cost is paid, nothing
        // is sacrificed, nothing is drawn.
        t.Alice.LifeTotal.Should().Be(20, "no cost was paid");
        OnBattlefield(t.Alice, Yawgmoth).Should().NotBeNull("Yawgmoth is not its own sacrifice");
        OnBattlefield(t.Bob, "Craw Wurm").Should().NotBeNull("Bob's creature is not Alice's to sacrifice");
        t.Alice.Zones.Hand.Count.Should().Be(0, "no card was drawn");
    }

    /// <summary>
    /// The cost and effect: 1 life, another creature sacrificed (Yawgmoth is not
    /// offered as its own fodder), a -1/-1 counter on the chosen creature (one of
    /// Alice's own or one of Bob's), and a card drawn.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [DeckValidation.Validates(Yawgmoth, 2)]
    public async Task Yawgmoth_PaysLife_SacrificesAnother_PutsTheCounter_AndDraws(bool onOwnCreature)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { Yawgmoth },
                Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp", "Grizzly Bears", "Centaur Courser" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var card = t.In(t.Alice, ZoneType.Hand, Yawgmoth);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var courser = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Centaur Courser");
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        var target = onOwnCreature ? courser : wurm;
        // The sacrifice is Grizzly Bears; the counter goes on the target.
        t.PreferNames.Add("Grizzly Bears");
        var cast = false;
        var activated = false;
        var handBefore = -1;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (activated || OnBattlefield(t.Alice, Yawgmoth) is not { } y) return null;
            var id = SacrificeAbilityId(y);
            if (p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) != true) return null;
            activated = true;
            handBefore = t.Alice.Zones.Hand.Count;
            return new ActivateAbilityCommand(y.InstanceId, id);
        }

        // Targets are chosen before costs are paid (CR 602.2b, 601.2c-h), so
        // the target is preferred only at the target prompt: a ChoiceCommand
        // (the sacrifice) orders PreferTargets first, which must not pick it.
        using var watch = t.Facade.SubscribePrompts(p =>
        {
            if (p.PlayerId != t.Alice.Id) return;
            if (p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            {
                lock (t.PreferTargets) { t.PreferTargets.Clear(); t.PreferTargets.Add(target.InstanceId); }
            }
            else if (p.ExpectedKinds.Contains(nameof(ChoiceCommand)))
            {
                lock (t.PreferTargets) t.PreferTargets.Clear();
            }
        });

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue("Yawgmoth was cast and its ability activated");

        // The sacrifice choice: Alice's other creatures, never Yawgmoth itself.
        var sacrifice = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChoiceCommand)))
            .Select(p => (p.ChoiceOptions?.Select(o => o.Label) ?? (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.Name)).ToList())
            .ToList();
        sacrifice.Should().ContainSingle("one sacrifice was chosen");
        sacrifice[0].Should().BeEquivalentTo(new[] { "Grizzly Bears", "Centaur Courser" },
            "Yawgmoth sacrifices another creature: not itself, and not Bob's");

        // The target choice: any creature, Yawgmoth's own side and Bob's.
        var targets = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            .Select(p => (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList()).ToList();
        targets.Should().ContainSingle();
        targets[0].Should().Contain(new[] { courser.InstanceId, wurm.InstanceId });

        bears.Zone.Should().Be(ZoneType.Graveyard, "Grizzly Bears was sacrificed");
        OnBattlefield(t.Alice, Yawgmoth).Should().NotBeNull();
        t.Alice.LifeTotal.Should().Be(19, "the cost paid 1 life");
        target.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1, "the -1/-1 counter went on the chosen creature");
        (onOwnCreature ? wurm : courser).Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0);
        target.GetEffectiveToughness().Should().Be(onOwnCreature ? 2 : 3);
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1, "Alice drew a card");
    }

    /// <summary>
    /// "Up to one target creature" with no target chosen (CR 115.1b): the cost
    /// is still paid, no -1/-1 counter is put anywhere, and Alice draws.
    /// </summary>
    [Fact]
    [DeckValidation.Validates(Yawgmoth, 2)]
    public async Task Yawgmoth_WithNoTargetChosen_StillPaysSacrificesAndDraws()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { Yawgmoth },
                Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp", "Grizzly Bears", "Centaur Courser" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var card = t.In(t.Alice, ZoneType.Hand, Yawgmoth);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var courser = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Centaur Courser");
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        t.PreferNames.Add("Grizzly Bears");
        t.DeclineTargets = true;
        var cast = false;
        var activated = false;
        var handBefore = -1;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (activated || OnBattlefield(t.Alice, Yawgmoth) is not { } y) return null;
            var id = SacrificeAbilityId(y);
            if (p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) != true) return null;
            activated = true;
            handBefore = t.Alice.Zones.Hand.Count;
            return new ActivateAbilityCommand(y.InstanceId, id);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)),
            "Alice was asked for up to one target and chose none");
        bears.Zone.Should().Be(ZoneType.Graveyard, "the sacrifice is paid with no target chosen");
        t.Alice.LifeTotal.Should().Be(19, "the 1 life is paid with no target chosen");
        var y2 = OnBattlefield(t.Alice, Yawgmoth)!;
        foreach (var c in new[] { y2, courser, wurm })
            c.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0, $"no -1/-1 counter is put on {c.Name}");
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1, "Alice drew a card");
    }

    /// <summary>
    /// #4921, the game the client's full-game test reported (Yawg against Burn,
    /// seed 3): Young Wolf is sacrificed to Yawgmoth and "No target" is the
    /// answer. Every counter put on anything from the activation until the stack
    /// is empty is recorded by kind and permanent.
    /// </summary>
    [Fact]
    [DeckValidation.Validates(Yawgmoth, 2)]
    public async Task Yawgmoth_NoTarget_SacrificingYoungWolf_PutsNoMinusCounterAnywhere()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { Yawgmoth },
                Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp", "Young Wolf", "Centaur Courser" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var card = t.In(t.Alice, ZoneType.Hand, Yawgmoth);
        t.PreferNames.Add("Young Wolf");
        t.DeclineTargets = true;
        var counters = new List<string>();
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CounterAddedEvent>(e =>
        {
            lock (counters) counters.Add($"{e.Amount} {e.CounterType.Name} on {e.Target.Name}");
        });
        var cast = false;
        var activated = false;
        var handBefore = -1;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (activated || OnBattlefield(t.Alice, Yawgmoth) is not { } y) return null;
            var id = SacrificeAbilityId(y);
            if (p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) != true) return null;
            activated = true;
            handBefore = t.Alice.Zones.Hand.Count;
            return new ActivateAbilityCommand(y.InstanceId, id);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        var asked = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).ToList();
        asked.Should().ContainSingle("Alice is asked once, for up to one target creature")
            .Which.TargetsView!.MinTargets.Should().Be(0, "\"up to one\" may be answered with no target (CR 115.1b)");
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1, "the rest of the ability resolves: Alice drew a card");
        counters.Should().NotContain(c => c.Contains(CounterType.MinusOneMinusOne.Name),
            "no target was chosen, so no -1/-1 counter is put on anything (CR 601.2c, 608.2b)");
        foreach (var c in t.Alice.Zones.Battlefield.GetCards().Concat(t.Bob.Zones.Battlefield.GetCards()).OfType<Permanent>())
            c.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0, $"no -1/-1 counter is on {c.Name}");
        // The only counter of the activation is Young Wolf's own: undying
        // returns it with a +1/+1 counter (CR 702.93a).
        counters.Should().Equal($"1 {CounterType.PlusOnePlusOne.Name} on Young Wolf");
    }

    /// <summary>
    /// Overgrown Tomb played from hand: Alice is asked; paying 2 life lets it
    /// enter untapped and tap for Llanowar Elves at once; declining keeps her
    /// life and it enters tapped, so the Elves are not castable.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [DeckValidation.Validates("Overgrown Tomb", 1)]
    public async Task OvergrownTomb_Played_AsksToPay2Life_OrEntersTapped(bool pay)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Overgrown Tomb", "Llanowar Elves" }), new Seat());
        t.YesNoAnswer = pay;
        var tomb = t.In(t.Alice, ZoneType.Hand, "Overgrown Tomb");
        var elves = t.In(t.Alice, ZoneType.Hand, "Llanowar Elves");
        var played = false;
        bool? elvesCastable = null;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!played) { played = true; return new PlayLandCommand(tomb.InstanceId); }
            if (elvesCastable is null && tomb.Zone == ZoneType.Battlefield)
            {
                elvesCastable = p.LegalActions?.CastableCardIds?.Contains(elves.InstanceId) == true;
                if (elvesCastable == true) return LiveTable.Cast(elves);
            }
            return null;
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id
                && (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)) || p.ChoiceView != null && p.ChoiceView.Kind == "YesNo"),
            "Alice is asked whether to pay 2 life as the land enters");
        var onField = OnBattlefield(t.Alice, "Overgrown Tomb");
        onField.Should().NotBeNull("Overgrown Tomb was played");
        elvesCastable.Should().Be(pay, pay
            ? "paid: the land entered untapped and taps for green at once"
            : "declined: the land entered tapped");
        t.Alice.LifeTotal.Should().Be(pay ? 18 : 20);
        if (pay)
        {
            OnBattlefield(t.Alice, "Llanowar Elves").Should().NotBeNull("the Elves were cast with the Tomb's mana");
            onField!.IsTapped.Should().BeTrue("the Tomb was tapped for the Elves");
        }
        else
        {
            onField!.IsTapped.Should().BeTrue("the Tomb entered tapped");
            elves.Zone.Should().Be(ZoneType.Hand);
        }
    }
}
