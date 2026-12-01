using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4120 — "exile … until this leaves the battlefield" in one ability, in real
/// games. The exile happens only while the source is the object its ability
/// triggered for (CR 610.3c, 400.7: a source flickered in response is a new
/// object, so the old ability exiles nothing); the card returns at once when
/// the source leaves (CR 610.3). The two-ability form (Oblivion Ring,
/// Tidehollow Sculler) is a different rule: its exile is for good when the
/// source has already left. (Source destroyed in response, one-ability form:
/// <see cref="AbilityResolvesWithoutItsSourceInAGameTests"/>.)
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ExileUntilSourceLeavesInAGameTests
{
    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Plains", "Island", "Island", "Island", "Island",
        "Swamp", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Mountain", "Mountain",
        "Forest", "Forest", "Forest", "Forest",
    ];

    private static bool TopIsAbilityOf(LiveTable t, ICard source) =>
        t.Facade.LiveStack.Top is ITriggeredAbility { Source: var s } && ReferenceEquals(s, source);

    [Fact]
    public async Task BanishingLight_LeavingLater_ReturnsTheCardAtOnce_UnderItsOwnersControl()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: Lands),
            new Seat(Hand: ["Disenchant"], Battlefield: [.. Lands, "Grizzly Bears"]));
        var light = t.In(t.Alice, ZoneType.Hand, "Banishing Light");
        var cast = false;
        var answered = false;
        int? promptsWhenItLeft = null, promptsWhenTheyReturned = null;

        GameCommand? Alice(PromptDto p)
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(light);
        }
        GameCommand? Bob(PromptDto p)
        {
            // Once the Bears are exiled and the stack is empty, destroy the Light.
            if (answered || t.StackCount > 0 || light.Zone != ZoneType.Battlefield) return null;
            if (!t.Bob.Zones.Exile.GetCards().Any(c => c.Name == "Grizzly Bears")) return null;
            answered = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(light.InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Disenchant"));
        }
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            lock (t.Prompts)
            {
                if (ReferenceEquals(e.Card, light) && e.FromZone == ZoneType.Battlefield) promptsWhenItLeft = t.Prompts.Count;
                if (e.Card.Name == "Grizzly Bears" && e.FromZone == ZoneType.Exile) promptsWhenTheyReturned = t.Prompts.Count;
            }
        });

        await t.RunAsync(Alice, Bob);

        t.Problems.Should().BeEmpty();
        answered.Should().BeTrue("the Bears were exiled while the Light stayed");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(light);
        t.Bob.Zones.Exile.GetCards().Should().BeEmpty();
        var bears = t.Bob.Zones.Battlefield.GetCards().Single(c => c.Name == "Grizzly Bears");
        ((Permanent)bears).Controller.Should().BeSameAs(t.Bob);
        promptsWhenItLeft.Should().NotBeNull();
        promptsWhenTheyReturned.Should().Be(promptsWhenItLeft,
            "the return happens at once, not as a triggered ability no one gets priority over (CR 610.3)");
    }

    /// <summary>CR 400.7 — Alice flickers Brain Maggot with Ephemerate while its
    /// enters ability waits. The old ability's source is gone (the Maggot that
    /// came back is a new object), so it exiles nothing; the new Maggot's own
    /// ability takes one card. Bob ends with one card exiled, not two.</summary>
    [Fact]
    public async Task BrainMaggot_FlickeredInResponse_ItsOldAbilityExilesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brain Maggot", "Ephemerate"], Battlefield: Lands),
            new Seat(Hand: ["Grizzly Bears", "Shock"], Battlefield: Lands));
        var maggot = t.In(t.Alice, ZoneType.Hand, "Brain Maggot");
        var ephemerate = t.In(t.Alice, ZoneType.Hand, "Ephemerate");
        var cast = false;
        var flickered = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!cast)
            {
                if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(maggot);
            }
            if (flickered || maggot.Zone != ZoneType.Battlefield || !TopIsAbilityOf(t, maggot)) return null;
            flickered = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(maggot.InstanceId);
            return LiveTable.Cast(ephemerate);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        flickered.Should().BeTrue();
        maggot.Zone.Should().Be(ZoneType.Battlefield, "Ephemerate returned it");
        t.Bob.Zones.Exile.GetCards().Should().ContainSingle(
            "only the returned Maggot's ability exiles; the first one's source left (CR 610.3c, 400.7)");
        t.Bob.Zones.Hand.GetCards().Should().ContainSingle();
    }

    /// <summary>The two-ability form exiles for good when its source has left
    /// before the enters ability resolves: the leaves ability has already
    /// resolved with nothing to return.</summary>
    [Theory]
    [InlineData("Oblivion Ring", "Disenchant", null)]
    [InlineData("Tidehollow Sculler", "Lightning Bolt", "Grizzly Bears")]
    public async Task TheTwoAbilityForm_StillExilesForGood_WhenItsSourceLeftInResponse(string name, string response, string? held)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: Lands),
            new Seat(Hand: [response, .. held is null ? [] : new[] { held }], Battlefield: [.. Lands, "Grizzly Bears"]));
        var card = t.In(t.Alice, ZoneType.Hand, name);
        var cast = false;
        var responded = false;

        GameCommand? Alice(PromptDto p)
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(card);
        }
        GameCommand? Bob(PromptDto p)
        {
            if (responded || card.Zone != ZoneType.Battlefield || !TopIsAbilityOf(t, card)) return null;
            responded = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(card.InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, response));
        }

        await t.RunAsync(Alice, Bob);

        t.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(card);
        t.Bob.Zones.Exile.GetCards().Select(c => c.Name).Should().ContainSingle()
            .Which.Should().Be("Grizzly Bears", "the enters ability exiles for good (two abilities, not CR 610.3c)");
    }

    /// <summary>Each step fires once, in order, when its condition holds.</summary>
    private sealed class Script
    {
        private readonly List<(Func<PromptDto, bool> When, Func<PromptDto, GameCommand?> Do)> _steps = new();
        public int Done { get; private set; }
        public Script Step(Func<PromptDto, bool> when, Func<PromptDto, GameCommand?> act) { _steps.Add((when, act)); return this; }
        public GameCommand? Run(PromptDto p)
        {
            if (Done >= _steps.Count || !_steps[Done].When(p)) return null;
            var c = _steps[Done].Do(p);
            if (c is not null) Done++;
            return c;
        }
    }

    private static bool MainEmpty(LiveTable t) => t.AliceTurn && t.IsMain && t.StackCount == 0;

    private static GameCommand Aimed(LiveTable t, ICard spell, params Guid[] targets)
    {
        t.PreferTargets.Clear();
        t.PreferTargets.AddRange(targets);
        return LiveTable.Cast(spell);
    }

    /// <summary>CR 400.7 / 603.3 — Brain Maggot's ability waits; Ephemerate
    /// flickers it, so the returned Maggot's ability goes above. Alice casts
    /// Lightning Bolt and Bob counters it. Removing the Bolt from the stack
    /// leaves the two firings as they were: the newer one still exiles a card,
    /// the older one none. Bob ends with exactly one card exiled.</summary>
    [Fact]
    public async Task BrainMaggot_FlickeredInResponse_ThenASpellAboveIsCountered_TheNewAbilityStillExiles()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brain Maggot", "Ephemerate", "Lightning Bolt"], Battlefield: Lands),
            new Seat(Hand: ["Counterspell", "Grizzly Bears", "Shock", "Llanowar Elves"], Battlefield: Lands));
        var maggot = t.In(t.Alice, ZoneType.Hand, "Brain Maggot");
        var ephemerate = t.In(t.Alice, ZoneType.Hand, "Ephemerate");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var counterspell = t.In(t.Bob, ZoneType.Hand, "Counterspell");
        int Firings() => t.Facade.LiveStack.GetAll().Count(o => o is ITriggeredAbility { Source: var s } && ReferenceEquals(s, maggot));
        var alice = new Script()
            .Step(_ => MainEmpty(t), _ => LiveTable.Cast(maggot))
            .Step(_ => t.AliceTurn && TopIsAbilityOf(t, maggot) && Firings() == 1, _ => Aimed(t, ephemerate, maggot.InstanceId))
            .Step(_ => t.AliceTurn && TopIsAbilityOf(t, maggot) && Firings() == 2, _ => Aimed(t, bolt, t.Bob.Id));
        var bob = new Script()
            .Step(_ => t.Facade.LiveStack.Top is Majik.Core.Spells.ISpell { Card.Name: "Lightning Bolt" },
                _ => { var bolted = (Majik.Core.Spells.ISpell)t.Facade.LiveStack.Top!; return Aimed(t, counterspell, bolted.Id, bolted.Card.InstanceId); });

        await t.RunAsync(alice.Run, bob.Run);

        t.Problems.Should().BeEmpty();
        alice.Done.Should().Be(3);
        bob.Done.Should().Be(1, "Bob countered the Bolt");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(20);
        t.Bob.Zones.Exile.GetCards().Should().ContainSingle(
            "the newer firing keeps its own source stamp across the counter: it exiles; the older one does not (CR 400.7)");
    }

    /// <summary>CR 610.3 — the return is made after the event, but not in the
    /// middle of the effect that caused it: Oblivion Stone destroys each
    /// nonland permanent, Banishing Light among them; the Bears come back after
    /// the destruction has finished, so they survive it.</summary>
    [Fact]
    public async Task OblivionStone_DestroysBanishingLight_TheBearsReturnAfterTheDestruction()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: [.. Lands, "Oblivion Stone"]),
            new Seat(Battlefield: [.. Lands, "Grizzly Bears"]));
        var light = t.In(t.Alice, ZoneType.Hand, "Banishing Light");
        var stone = t.In(t.Alice, ZoneType.Battlefield, "Oblivion Stone");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        GameCommand? Destroy(PromptDto p)
        {
            var abilities = (p.LegalActions?.ActivatableAbilities ?? [])
                .Where(x => x.PermanentInstanceId == stone.InstanceId && x.Kind == "Activated").ToList();
            var destroy = abilities.Count > 1 ? abilities[1] : abilities.FirstOrDefault();
            return destroy is null ? null : new ActivateAbilityCommand(destroy.PermanentInstanceId, destroy.AbilityId);
        }
        var alice = new Script()
            .Step(_ => MainEmpty(t), _ => Aimed(t, light, bears.InstanceId))
            .Step(_ => MainEmpty(t) && bears.Zone == ZoneType.Exile, Destroy);

        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        alice.Done.Should().Be(2);
        light.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears",
            "the Bears return once the Stone's ability has finished, so it does not destroy them");
    }

    /// <summary>As the Oblivion Stone case, for a sweeper spell that destroys
    /// through the graveyard move (Day of Judgment) and a creature source
    /// (Werefox Bodyguard). Wrath of God is refused by #4156 while it is on
    /// PartialTemplateBinds (#3939, #4201).</summary>
    [Theory]
    [InlineData("Day of Judgment")]
    public async Task ASweeper_DestroysWerefoxBodyguard_TheExiledCreatureSurvives(string sweeper)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Werefox Bodyguard", sweeper], Battlefield: [.. Lands, "Plains", "Plains", "Plains", "Plains"]),
            new Seat(Battlefield: [.. Lands, "Grizzly Bears"]));
        var fox = t.In(t.Alice, ZoneType.Hand, "Werefox Bodyguard");
        var sweep = t.In(t.Alice, ZoneType.Hand, sweeper);
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var alice = new Script()
            .Step(_ => MainEmpty(t), _ => Aimed(t, fox, bears.InstanceId))
            .Step(_ => MainEmpty(t) && bears.Zone == ZoneType.Exile, _ => LiveTable.Cast(sweep));

        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        alice.Done.Should().Be(2, "the Werefox exiled the Bears, then the sweeper was cast");
        fox.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears");
    }
}
