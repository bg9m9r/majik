using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3731. A split card's half, a fused split card and an adventure on the
/// stack have only that spell's characteristics (CR 709.3a, 709.4d, 715.3b):
/// its name, mana cost and mana value, colours and types. Off the stack a
/// split card's mana value is both halves' combined (CR 709.4b). Cost
/// increases apply to every one of these casts (CR 601.2f). Real games:
/// deck-built cards through <see cref="GameFacade"/>, both seats scripted.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SplitAndAdventureCharacteristicsInAGameTests
{
    /// <summary>Alice casts <paramref name="card"/> by the option labelled
    /// <paramref name="label"/> once, in her main phase with an empty stack.</summary>
    private sealed class AliceCasts(LiveTable t, ICard card, string label)
    {
        public bool Sent { get; private set; }
        public HashSet<string> Seen { get; } = new();
        public List<string> StackSeen { get; } = new();

        public GameCommand? Next(PromptDto p)
        {
            Record(t, StackSeen);
            if (p.LegalActions?.CastOptions is not { } options) return null;
            foreach (var o in options.Where(o => o.CardInstanceId == card.InstanceId)) Seen.Add($"{o.Kind}|{o.Label}|{o.ManaCost}");
            if (Sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var option = options.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Label == label);
            if (option is null) return null;
            Sent = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        }
    }

    /// <summary>The stack as each seat's snapshot describes it.</summary>
    private static void Record(LiveTable t, List<string> seen)
    {
        foreach (var viewer in new[] { t.Alice, t.Bob })
            foreach (var entry in t.Facade.GetStateFor(viewer.Id)!.Stack)
                seen.Add($"{(viewer == t.Alice ? "Alice" : "Bob")}:{entry.Description}");
    }

    /// <summary>Bob answers Alice's spell (the only object on the stack)
    /// with <paramref name="counter"/>'s normal cast, when it is offered.</summary>
    private sealed class BobResponds(LiveTable t, ICard counter)
    {
        public bool Offered { get; private set; }
        public bool Sent { get; private set; }

        public GameCommand? Next(PromptDto p)
        {
            if (t.StackCount != 1 || t.Facade.LiveStack.Top is not Majik.Core.Spells.ISpell spell
                || !ReferenceEquals(spell.Controller, t.Alice)) return null;
            var option = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == counter.InstanceId && o.Kind == "Normal");
            if (option is null) return null;
            Offered = true;
            if (Sent) return null;
            Sent = true;
            return new CastSpellCommand(counter.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        }
    }

    private static readonly string[] TwoIslands = { "Island", "Island" };

    [Fact]
    public async Task EssenceScatter_IsNotOffered_AgainstPettyTheft()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Brazen Borrower" }, Battlefield: TwoIslands),
            new Seat(Hand: new[] { "Essence Scatter" }, Battlefield: new[] { "Island", "Island", "Grizzly Bears" }));
        var borrower = t.In(t.Alice, ZoneType.Hand, "Brazen Borrower");
        var scatter = t.In(t.Bob, ZoneType.Hand, "Essence Scatter");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var alice = new AliceCasts(t, borrower, "Cast Petty Theft (adventure)");
        var bob = new BobResponds(t, scatter);

        await t.RunAsync(alice.Next, bob.Next);

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue();
        bob.Offered.Should().BeFalse("Petty Theft is an instant spell, not a creature spell (CR 715.3b)");
        bears.Zone.Should().Be(ZoneType.Hand, "Petty Theft resolved");
        borrower.Zone.Should().Be(ZoneType.Exile);
        scatter.Zone.Should().Be(ZoneType.Hand);
    }

    [Theory]
    [InlineData("Negate", new[] { "Island", "Island" }, ZoneType.Graveyard)]
    [InlineData("Spell Pierce", new[] { "Island" }, ZoneType.Graveyard)]
    [InlineData("Force of Negation", new[] { "Island", "Island", "Island" }, ZoneType.Exile)]
    [InlineData("Dovin's Veto", new[] { "Island", "Plains" }, ZoneType.Graveyard)]
    [InlineData("Spell Snare", new[] { "Island" }, ZoneType.Graveyard)]
    public async Task NoncreatureCounterspells_CounterPettyTheft(string counterName, string[] bobLands, ZoneType countered)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Brazen Borrower" }, Battlefield: TwoIslands),
            new Seat(Hand: new[] { counterName }, Battlefield: bobLands.Append("Grizzly Bears").ToArray()));
        var borrower = t.In(t.Alice, ZoneType.Hand, "Brazen Borrower");
        var counter = t.In(t.Bob, ZoneType.Hand, counterName);
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var alice = new AliceCasts(t, borrower, "Cast Petty Theft (adventure)");
        var bob = new BobResponds(t, counter);

        await t.RunAsync(alice.Next, bob.Next);

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue();
        bob.Sent.Should().BeTrue($"{counterName} can target Petty Theft, a noncreature spell with mana value 2");
        bears.Zone.Should().Be(ZoneType.Battlefield, $"{counterName} countered Petty Theft");
        // CR 715.3d — only an adventure that resolves is exiled; a countered
        // one goes where the counterspell says (Force of Negation exiles it).
        borrower.Zone.Should().Be(countered);
        counter.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.ProvesKeywordMechanism("keyword trigger", "Monastery Swiftspear", "Prowess")]
    public async Task PettyTheft_TriggersProwess()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Brazen Borrower" }, Battlefield: new[] { "Island", "Island", "Monastery Swiftspear" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var borrower = t.In(t.Alice, ZoneType.Hand, "Brazen Borrower");
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        var alice = new AliceCasts(t, borrower, "Cast Petty Theft (adventure)");

        await t.RunAsync(alice.Next);

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue();
        alice.StackSeen.Should().Contain(s => s.StartsWith("Alice:Monastery Swiftspear"),
            "prowess triggers whenever its controller casts a noncreature spell: Petty Theft is an instant");
    }

    [Theory]
    [InlineData("Fire", new[] { "Island", "Island" }, "Cast Ice", "Ice")]
    [InlineData("Wear", new[] { "Plains" }, "Cast Tear", "Tear")]
    [InlineData("Wear", new[] { "Mountain", "Mountain", "Plains" }, "Cast Wear and Tear (fused)", "Wear // Tear")]
    [InlineData("Brazen Borrower", new[] { "Island", "Island" }, "Cast Petty Theft (adventure)", "Petty Theft")]
    public async Task TheStack_NamesTheSpellCast_ForBothSeats(string card, string[] lands, string label, string expected)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { card }, Battlefield: lands),
            new Seat(Battlefield: new[] { "Grizzly Bears", "Mind Stone", "Blood Moon" }));
        var c = t.In(t.Alice, ZoneType.Hand, card);
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, expected.StartsWith("Tear") ? "Blood Moon" : expected.StartsWith("Wear") ? "Mind Stone" : "Grizzly Bears").InstanceId);
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Blood Moon").InstanceId);
        var alice = new AliceCasts(t, c, label);
        var bobSeen = new List<string>();
        ObjectRef? spellObject = null;
        ObjectSnapshot? departedSpell = null;

        await t.RunAsync(p =>
        {
            ObserveNames();
            return alice.Next(p);
        }, p =>
        {
            ObserveNames();
            Record(t, bobSeen);
            return null;
        });

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue("offered: " + string.Join("; ", alice.Seen));
        var seen = alice.StackSeen.Concat(bobSeen).Distinct().ToList();
        seen.Should().Contain($"Alice:{expected}").And.Contain($"Bob:{expected}");
        seen.Should().OnlyContain(s => s.EndsWith(":" + expected), "the stack shows the spell cast, not the card's printed name");
        c.Name.Should().Be(Majik.Core.Game.SplitCards.For(c)?.Name ?? card,
            "off the stack the card is its whole self again: a split card has both names (CR 709.4a), an adventurer its own (CR 715.4)");
        departedSpell.Should().NotBeNull();
        departedSpell!.Names.ToList().Should().Equal(expected.Split(" // "), "last known information uses the names the spell had (CR 608.2h)");

        void ObserveNames()
        {
            if (c is Card { Zone: ZoneType.Stack } spell)
            {
                spellObject = spell.Ref;
                CardNames.Of(spell).Should().Equal(expected.Split(" // "));
            }
            else if (spellObject is { } reference)
            {
                departedSpell ??= t.Alice.Game!.Memory.Of(reference);
            }
        }
    }

    /// <summary>CR 709.3a, 709.4d, 715.3b, 202.3 — a counterspell that reads
    /// mana value reads the spell cast: Ice and Petty Theft have mana value
    /// 2 (Spell Snare counters them), Tear has 1 (Spell Snare has no legal
    /// target, Minor Misstep counters it), and fused Wear // Tear has both
    /// halves' combined 3 (CR 702.102c; Spell Snare has no legal target).
    /// A countered spell does nothing; an uncountered one resolves.</summary>
    [Theory]
    [InlineData("Spell Snare", "Fire", new[] { "Island", "Island" }, "Cast Ice", true)]
    [InlineData("Spell Snare", "Brazen Borrower", new[] { "Island", "Island" }, "Cast Petty Theft (adventure)", true)]
    [InlineData("Spell Snare", "Wear", new[] { "Plains" }, "Cast Tear", false)]
    [InlineData("Spell Snare", "Wear", new[] { "Mountain", "Mountain", "Plains" }, "Cast Wear and Tear (fused)", false)]
    [InlineData("Minor Misstep", "Wear", new[] { "Plains" }, "Cast Tear", true)]
    public async Task ManaValueCounterspells_ReadTheHalfCast(string counterName, string card, string[] lands, string label, bool counters)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { card }, Battlefield: lands),
            new Seat(Hand: new[] { counterName }, Battlefield: new[] { "Island", "Grizzly Bears", "Mind Stone", "Blood Moon" }));
        var c = t.In(t.Alice, ZoneType.Hand, card);
        var counter = t.In(t.Bob, ZoneType.Hand, counterName);
        var bears = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bloodMoon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        var mindStone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        t.PreferTargets.Add(label.Contains("Tear") ? mindStone.InstanceId : bears.InstanceId);
        t.PreferTargets.Add(bloodMoon.InstanceId);
        var alice = new AliceCasts(t, c, label);
        var bob = new BobResponds(t, counter);

        await t.RunAsync(alice.Next, bob.Next);

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue("offered: " + string.Join("; ", alice.Seen));
        bob.Sent.Should().Be(counters, counters
            ? $"{counterName} can target {label[5..]} by the mana value of the spell cast"
            : $"{label[5..]} has a mana value {counterName} cannot target");
        counter.Zone.Should().Be(counters ? ZoneType.Graveyard : ZoneType.Hand);
        // The spell's own effect happened exactly when it was not countered.
        bool resolved = label switch
        {
            "Cast Ice" => bears.IsTapped,
            "Cast Petty Theft (adventure)" => bears.Zone == ZoneType.Hand,
            _ => bloodMoon.Zone != ZoneType.Battlefield,
        };
        resolved.Should().Be(!counters, counters ? $"{counterName} countered it" : "it resolved");
    }

    /// <summary>CR 709.3a / 105.2 — on the stack each half has its own colour
    /// only: Fire is red, Ice is blue, the fused Wear // Tear red and white,
    /// Petty Theft blue (CR 715.3b).</summary>
    [Theory]
    [InlineData("Fire", new[] { "Mountain", "Mountain" }, "Cast Fire", "Red")]
    [InlineData("Fire", new[] { "Island", "Island" }, "Cast Ice", "Blue")]
    [InlineData("Wear", new[] { "Mountain", "Mountain", "Plains" }, "Cast Wear and Tear (fused)", "White,Red")]
    [InlineData("Brazen Borrower", new[] { "Island", "Island" }, "Cast Petty Theft (adventure)", "Blue")]
    public async Task OnTheStack_TheSpellHasItsOwnColours(string name, string[] lands, string label, string expected)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { name }, Battlefield: lands),
            new Seat(Battlefield: new[] { "Grizzly Bears", "Mind Stone", "Blood Moon" }));
        var card = t.In(t.Alice, ZoneType.Hand, name);
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Mind Stone").InstanceId);
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Blood Moon").InstanceId);
        var alice = new AliceCasts(t, card, label);
        var colours = new List<string>();

        await t.RunAsync(p =>
        {
            if (card.Zone == ZoneType.Stack)
                colours.Add(string.Join(",", CardColors.GetColors(card).OrderBy(c => c).Select(c => c.ToString())));
            return alice.Next(p);
        });

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue();
        colours.Should().NotBeEmpty().And.OnlyContain(c => c == expected);
    }

    /// <summary>CR 709.4b — off the stack, Fire // Ice has mana value 4, so
    /// Inquisition of Kozilek (mana value 3 or less) cannot take it.</summary>
    [Fact]
    public async Task InHand_ASplitCardsManaValue_IsBothHalves()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Inquisition of Kozilek" }, Battlefield: new[] { "Swamp" }),
            new Seat(Hand: new[] { "Fire", "Grizzly Bears" }));
        var inquisition = t.In(t.Alice, ZoneType.Hand, "Inquisition of Kozilek");
        var fire = t.In(t.Bob, ZoneType.Hand, "Fire");
        var bears = t.In(t.Bob, ZoneType.Hand, "Grizzly Bears");
        var alice = new AliceCasts(t, inquisition, "Cast Inquisition of Kozilek");

        ((Card)fire).ManaCostValue.TotalValue.Should().Be(4);
        await t.RunAsync(alice.Next, _ => null);

        t.Problems.Should().BeEmpty();
        alice.Sent.Should().BeTrue("offered: " + string.Join("; ", alice.Seen));
        t.Prompts.Where(p => p.RevealView is not null)
            .SelectMany(p => p.RevealView!.EligibleInstanceIds)
            .Should().NotContain(fire.InstanceId, "Fire // Ice has mana value 4 in a hand");
        fire.Zone.Should().Be(ZoneType.Hand);
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 601.2f — Thalia's tax applies to a split half, a fused
    /// split card and an adventure: each is offered only when its taxed cost
    /// can be paid, and the tax is paid.</summary>
    [Theory]
    [InlineData("Fire", new[] { "Island", "Island" }, new[] { "Island", "Island", "Island" }, "Cast Ice")]
    [InlineData("Wear", new[] { "Mountain", "Mountain", "Plains" }, new[] { "Mountain", "Mountain", "Plains", "Plains" }, "Cast Wear and Tear (fused)")]
    [InlineData("Brazen Borrower", new[] { "Island", "Island" }, new[] { "Island", "Island", "Island" }, "Cast Petty Theft (adventure)")]
    public async Task ThaliaTaxes_SplitHalves_FusedCasts_AndAdventures(string card, string[] untaxedLands, string[] taxedLands, string label)
    {
        foreach (var (lands, affordable) in new[] { (untaxedLands, false), (taxedLands, true) })
        {
            var t = LiveTable.Create(new Seat(Hand: new[] { card }, Battlefield: lands),
                new Seat(Battlefield: new[] { "Thalia, Guardian of Thraben", "Mind Stone", "Blood Moon" }));
            var c = t.In(t.Alice, ZoneType.Hand, card);
            t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Mind Stone").InstanceId);
            t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Blood Moon").InstanceId);
            var alice = new AliceCasts(t, c, label);

            await t.RunAsync(alice.Next);

            t.Problems.Should().BeEmpty();
            alice.Sent.Should().Be(affordable,
                $"with {lands.Length} lands, {label} costs {{1}} more under Thalia; offered: {string.Join("; ", alice.Seen)}");
            if (affordable)
                t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(p => p.IsTapped,
                    "the tax is paid with the last land");
        }
    }
}
