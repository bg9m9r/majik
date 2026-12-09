using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3640. Split cards (CR 709) and adventurer cards (CR 715) in a real game:
/// deck-built cards through <see cref="GameFacade"/>, Alice a remote seat. A
/// split card offers each half as a cast option (and, with fuse, both
/// halves, CR 702.102); an adventurer card offers its adventure, which exiles
/// the card on resolution, and the creature is then cast from exile.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SplitAndAdventureCastsInAGameTests
{
    /// <summary>Alice's script: in her main phase with an empty stack, send
    /// each step once, in order, when its card has the named option.</summary>
    private sealed class CastByOption(LiveTable t, params (ICard Card, string Label)[] steps)
    {
        private int _next;
        public List<string> Sent { get; } = new();
        public HashSet<string> Seen { get; } = new();

        public GameCommand? Next(PromptDto p)
        {
            if (p.PlayerId != t.Alice.Id || p.LegalActions?.CastOptions is not { } options) return null;
            foreach (var o in options) Seen.Add($"{o.Kind}|{o.Label}|{o.ManaCost}");
            if (_next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var (card, label) = steps[_next];
            var option = options.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Label == label);
            if (option is null) return null;
            _next++;
            Sent.Add(label);
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        }
    }

    private static async Task<CastByOption> Run(LiveTable t, params (ICard, string)[] steps)
    {
        var script = new CastByOption(t, steps);
        await t.RunAsync(script.Next);
        t.Problems.Should().BeEmpty();
        script.Sent.Should().HaveCount(steps.Length, "every cast should be offered: " + string.Join("; ", script.Seen));
        return script;
    }

    [Fact]
    public async Task FireIce_OffersEachHalf_AsACastOption()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Fire" }, Battlefield: new[] { "Mountain", "Island" }), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, "Fire");
        var script = new CastByOption(t);
        await t.RunAsync(script.Next);

        script.Seen.Should().Contain("SplitHalf|Cast Fire|{1}{R}");
        script.Seen.Should().Contain("SplitHalf|Cast Ice|{1}{U}");
        script.Seen.Should().NotContain(s => s.StartsWith("Normal|"), "a split card is cast as one of its halves (CR 709.3)");
        script.Seen.Should().NotContain(s => s.StartsWith("Fuse|"), "Fire // Ice has no fuse");
        card.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task Fire_DealsTwoDamage()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Fire" }, Battlefield: new[] { "Mountain", "Mountain" }), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, "Fire");

        await Run(t, (card, "Cast Fire"));

        t.Bob.LifeTotal.Should().Be(18, "Fire deals 2 damage divided as you choose among one or two targets");
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task Ice_TapsAPermanent_AndDrawsACard()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Fire" }, Battlefield: new[] { "Island", "Island" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var card = t.In(t.Alice, ZoneType.Hand, "Fire");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);

        await Run(t, (card, "Cast Ice"));

        ((Permanent)bears).IsTapped.Should().BeTrue("Ice taps target permanent");
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(1, "Ice draws a card");
        card.Zone.Should().Be(ZoneType.Graveyard, "the split card goes to the graveyard as one card");
        t.Bob.LifeTotal.Should().Be(20, "Fire was not cast");
    }

    [Fact]
    public async Task WearTear_Fused_DestroysTheArtifactAndTheEnchantment()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Wear" }, Battlefield: new[] { "Mountain", "Mountain", "Plains" }),
            new Seat(Battlefield: new[] { "Mind Stone", "Blood Moon" }));
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        var moon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        t.PreferTargets.AddRange(new[] { stone.InstanceId, moon.InstanceId });

        var script = await Run(t, (card, "Cast Wear and Tear (fused)"));

        script.Seen.Should().Contain("SplitHalf|Cast Wear|{1}{R}");
        script.Seen.Should().Contain("SplitHalf|Cast Tear|{W}");
        script.Seen.Should().Contain("Fuse|Cast Wear and Tear (fused)|{1}{W}{R}");
        stone.Zone.Should().Be(ZoneType.Graveyard, "Wear destroys target artifact");
        moon.Zone.Should().Be(ZoneType.Graveyard, "Tear destroys target enchantment");
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task BrazenBorrower_PettyTheft_ThenTheBorrowerIsCastFromExile()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Brazen Borrower" }, Battlefield: new[] { "Island", "Island", "Island", "Island", "Island" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var borrower = t.In(t.Alice, ZoneType.Hand, "Brazen Borrower");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");

        var script = await Run(t, (borrower, "Cast Petty Theft (adventure)"), (borrower, "Cast Brazen Borrower from exile for {1}{U}{U}"));

        script.Seen.Should().Contain("Adventure|Cast Petty Theft (adventure)|{1}{U}");
        script.Seen.Should().Contain("Normal|Cast Brazen Borrower|{1}{U}{U}");
        bears.Zone.Should().Be(ZoneType.Hand, "Petty Theft returns target nonland permanent an opponent controls");
        borrower.Zone.Should().Be(ZoneType.Battlefield, "the Borrower is cast from exile after its adventure (CR 715.3d)");
    }

    [Fact]
    public async Task BrazenBorrower_AfterPettyTheft_IsInExile()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Brazen Borrower" }, Battlefield: new[] { "Island", "Island" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var borrower = t.In(t.Alice, ZoneType.Hand, "Brazen Borrower");

        await Run(t, (borrower, "Cast Petty Theft (adventure)"));

        borrower.Zone.Should().Be(ZoneType.Exile, "an adventure goes to exile as it resolves (CR 715.3d)");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Brazen Borrower");
    }

    [Fact]
    public async Task BonecrusherGiant_Stomp_DealsTwoDamage()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Bonecrusher Giant" }, Battlefield: new[] { "Mountain", "Mountain" }), new Seat());
        var giant = t.In(t.Alice, ZoneType.Hand, "Bonecrusher Giant");

        var script = await Run(t, (giant, "Cast Stomp (adventure)"));

        script.Seen.Should().Contain("Adventure|Cast Stomp (adventure)|{1}{R}");
        t.Bob.LifeTotal.Should().Be(18, "Stomp deals 2 damage to any target");
        giant.Zone.Should().Be(ZoneType.Exile);
    }
    /// <summary>
    /// A split card whose halves have no live definition (Boom // Bust,
    /// listed in UnsupportedSpells.SplitHalves) offers neither half, and a
    /// remote cast of it is refused.
    /// </summary>
    [Fact]
    public async Task ASplitHalfWithoutADefinition_IsNotOffered_AndARemoteCastIsRefused()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Boom // Bust" },
            Battlefield: new[] { "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain" }),
            new Seat(Battlefield: new[] { "Plains" }));
        var card = t.In(t.Alice, ZoneType.Hand, "Boom // Bust");
        var offered = new HashSet<string>();
        var sent = false;
        await t.RunAsync(p =>
        {
            foreach (var o in p.LegalActions?.CastOptions ?? Array.Empty<CastOptionDto>())
                if (o.CardInstanceId == card.InstanceId) offered.Add(o.Label);
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, "split-left");
        });

        offered.Should().BeEmpty("neither half of Boom // Bust has a definition yet");
        t.Problems.Should().ContainSingle(m => m.Contains("rejected") && m.Contains("not supported yet"));
        card.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task MosswoodDreadknight_IsCastForOneAndGreen_FromTheHand()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Mosswood Dreadknight" }, Battlefield: new[] { "Forest", "Wastes" }), new Seat());
        var knight = t.In(t.Alice, ZoneType.Hand, "Mosswood Dreadknight");

        var script = await Run(t, (knight, "Cast Mosswood Dreadknight"));

        script.Seen.Should().Contain("Normal|Cast Mosswood Dreadknight|{1}{G}", "the card prints {1}{G}");
        knight.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped).Should().Be(2, "{1}{G} was paid");
    }

    [Fact]
    public async Task MosswoodDreadknight_DreadWhispers_ThenTheKnightIsCastFromExileForOneAndGreen()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Mosswood Dreadknight" },
            Battlefield: new[] { "Swamp", "Wastes", "Forest", "Wastes" }, Library: new[] { "Grizzly Bears", "Craw Wurm" }), new Seat());
        var knight = t.In(t.Alice, ZoneType.Hand, "Mosswood Dreadknight");

        var script = await Run(t, (knight, "Cast Dread Whispers (adventure)"), (knight, "Cast Mosswood Dreadknight from exile for {1}{G}"));

        script.Seen.Should().Contain("Adventure|Cast Dread Whispers (adventure)|{1}{B}");
        knight.Zone.Should().Be(ZoneType.Battlefield, "the knight is cast from exile after its adventure (CR 715.3d)");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped).Should().Be(4, "{1}{B} and then {1}{G} were paid");
    }
    /// <summary>Dread Whispers: "You draw a card and you lose 1 life." A draw
    /// (CR 121.1), so it goes through the draw primitive; the only draw of the
    /// starting player's first turn (CR 103.8a).</summary>
    [Fact]
    public async Task DreadWhispers_DrawsACard_AndYouLoseOneLife()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Mosswood Dreadknight" },
            Battlefield: new[] { "Swamp", "Wastes" }, Library: new[] { "Grizzly Bears", "Craw Wurm" }), new Seat());
        var knight = t.In(t.Alice, ZoneType.Hand, "Mosswood Dreadknight");
        var library = t.Alice.Zones.Library.Count;
        var life = t.Alice.LifeTotal;

        await Run(t, (knight, "Cast Dread Whispers (adventure)"));

        knight.Zone.Should().Be(ZoneType.Exile, "an adventure resolves into exile (CR 715.4)");
        t.Alice.Zones.Hand.Count.Should().Be(1, "one card drawn");
        t.Alice.Zones.Library.Count.Should().Be(library - 1);
        t.Alice.LifeTotal.Should().Be(life - 1, "you lose 1 life");
    }

    /// <summary>The draw is replaceable (CR 614.1a): with Stinkweed Imp in the
    /// graveyard, Alice is asked to dredge it (CR 702.52a).</summary>
    [Fact]
    public async Task DreadWhispers_TheDraw_CanBeDredged()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Mosswood Dreadknight" },
            Battlefield: new[] { "Swamp", "Wastes" }, Graveyard: new[] { "Stinkweed Imp" }, Wastes: 6), new Seat());
        var knight = t.In(t.Alice, ZoneType.Hand, "Mosswood Dreadknight");
        var imp = t.In(t.Alice, ZoneType.Graveyard, "Stinkweed Imp");
        var life = t.Alice.LifeTotal;

        await Run(t, (knight, "Cast Dread Whispers (adventure)"));

        t.Prompts.Should().Contain(p => p.YesNoView != null && p.YesNoView.Question.StartsWith("Dredge", StringComparison.Ordinal),
            "Dread Whispers' draw is offered to dredge");
        imp.Zone.Should().Be(ZoneType.Hand, "dredged instead of drawing");
        t.Alice.LifeTotal.Should().Be(life - 1, "the life loss does not depend on the draw");
    }
}

