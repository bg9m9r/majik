using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4094: mana restricted to a spell (Cavern of Souls' coloured mana) never
/// pays a mana ability's cost (a filter land's {R/G}, a Signet's {1}), in the
/// offer, auto-pay, the prompt's list, a named payment or the activation
/// (CR 106.4, 106.6, 605.3a).
/// #4095: the prompt lists a source exactly when naming it, with some of the
/// others, is accepted, also when naming all of them is not (#3916).
/// Real games through <see cref="GameFacade"/>, deck-built cards, a remote seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class RestrictedManaAndCostedSourcesInAGameTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Cavern of Souls,Fire-Lit Thicket")]
    [InlineData("Cavern of Souls,Fire-Lit Thicket,Island")]
    public async Task CavernsCreatureMana_CannotPayAFilterLandsCost_SoTheTuskerIsNotOffered(string battlefield)
    {
        // Kalonian Tusker {G}{G}: the Thicket's {R/G} could be paid only with
        // Cavern's coloured mana, which may be spent only on a creature spell.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kalonian Tusker" }, Battlefield: battlefield.Split(',')), new Seat());
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(tusker.InstanceId);
            return null;
        }, maxTurns: 1);

        offered.Should().BeFalse("the Thicket's {R/G} cannot be paid with mana restricted to a creature spell (CR 106.4)");
        tusker.Zone.Should().Be(ZoneType.Hand);
    }

    [Theory]
    [InlineData("Cavern of Souls,Fire-Lit Thicket")]
    [InlineData("Cavern of Souls,Fire-Lit Thicket,Island")]
    public async Task CavernAndThicket_NamedForTheTusker_AreRefused_AndNotListed(string battlefield)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kalonian Tusker" }, Battlefield: battlefield.Split(',')), new Seat());
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");
        var cavern = t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        var thicket = t.In(t.Alice, ZoneType.Battlefield, "Fire-Lit Thicket");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { cavern.InstanceId, thicket.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tusker)), maxTurns: 1);

        var view = ManaPrompt(t);
        view.PayableSources.Should().BeEmpty("no set of these sources pays {G}{G}");
        view.AutoPayAvailable.Should().BeFalse();
        t.Problems.Should().Contain(p => p.StartsWith("ChooseManaCommand rejected"),
            "the Thicket's cost cannot be paid with Cavern's creature-only mana");
        tusker.Zone.Should().Be(ZoneType.Hand);
        ((Permanent)cavern).IsTapped.Should().BeFalse("a refused payment taps nothing");
        ((Permanent)thicket).IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task CavernThicketAndForest_ListsAllThree_ButRefusesCavernWithThicket()
    {
        // Cavern + Forest pays {G}{G}, and so does Forest + Thicket (the
        // Forest's {G} pays the {R/G}); Cavern + Thicket does not.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kalonian Tusker" },
            Battlefield: new[] { "Cavern of Souls", "Fire-Lit Thicket", "Forest" }), new Seat());
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");
        var cavern = t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        var thicket = t.In(t.Alice, ZoneType.Battlefield, "Fire-Lit Thicket");
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest");
        var answers = 0;
        t.ManaAnswer = _ => answers++ == 0
            ? new ChooseManaCommand(new[] { cavern.InstanceId, thicket.InstanceId })
            : new ChooseManaCommand(new[] { cavern.InstanceId, forest.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tusker)), maxTurns: 1);

        ManaPrompt(t).PayableSources!.Select(s => s.PermanentId)
            .Should().BeEquivalentTo(new[] { cavern.InstanceId, thicket.InstanceId, forest.InstanceId });
        t.Problems.Should().Contain(p => p.StartsWith("ChooseManaCommand rejected"));
        tusker.Zone.Should().NotBe(ZoneType.Hand, "Cavern and the Forest pay {G}{G}: " + string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task CavernsCreatureMana_AlreadyFloating_CannotPayTheThicketsCost_SoTheTuskerIsNotOffered()
    {
        // Cavern's {G} is in the pool before the Tusker is considered: the
        // offer must not count it towards the Thicket's {R/G} (it used to
        // pass the whole pool to the planner).
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kalonian Tusker" },
            Battlefield: new[] { "Cavern of Souls", "Fire-Lit Thicket", "Island" }), new Seat());
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");
        var cavern = t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        bool? offered = null;
        var floating = 0;
        var stage = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (stage == 0) { stage = 1; return new ActivateManaAbilityCommand(cavern.InstanceId, "G"); }
            if (stage == 1)
            {
                stage = 2;
                floating = t.Alice.ManaPool.Green;
                offered = p.LegalActions?.CastableCardIds.Contains(tusker.InstanceId);
            }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        floating.Should().Be(1, "Cavern's creature-only {G} is floating");
        offered.Should().BeFalse("the Thicket's {R/G} cannot be paid with the floating creature-only {G} (CR 106.4)");
        tusker.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task CavernsCreatureMana_AlreadyFloating_NamingTheThicketAlone_IsRefused()
    {
        // Cavern's {G} floats and pays one {G}; naming only the Thicket would
        // need the floating {G} for the Thicket's {R/G} as well. Refused; the
        // Forest is what can pay.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kalonian Tusker" },
            Battlefield: new[] { "Cavern of Souls", "Fire-Lit Thicket", "Forest" }), new Seat());
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");
        var cavern = t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        var thicket = t.In(t.Alice, ZoneType.Battlefield, "Fire-Lit Thicket");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { thicket.InstanceId });
        t.ManaAnswerAfterRefusal = _ => new CancelCastCommand();
        var stage = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (stage == 0) { stage = 1; return new ActivateManaAbilityCommand(cavern.InstanceId, "G"); }
            if (stage == 1) { stage = 2; return LiveTable.Cast(tusker); }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().Contain(p => p.StartsWith("ChooseManaCommand rejected"),
            "the Thicket's {R/G} cannot be paid with the floating creature-only {G}");
        ((Permanent)thicket).IsTapped.Should().BeFalse("a refused payment taps nothing");
        tusker.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task CavernsColourless_FeedsASignet_ForLightningBolt()
    {
        // Cavern's {C} has no restriction: it pays the Signet's {1}, the Signet
        // makes {B}{R}, and the {R} pays the Bolt.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Cavern of Souls", "Rakdos Signet" }), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var cavern = t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        var signet = t.In(t.Alice, ZoneType.Battlefield, "Rakdos Signet");
        t.PreferTargets.Add(t.Bob.Id);
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { cavern.InstanceId, signet.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);

        ManaPrompt(t).PayableSources!.Select(s => s.PermanentId)
            .Should().BeEquivalentTo(new[] { cavern.InstanceId, signet.InstanceId });
        t.Bob.LifeTotal.Should().Be(17, string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task WastesStarAndSignet_ForMindStone_ListWastesAndSignet_AndNamingThemPays()
    {
        // {2}: Wastes feeds the Signet ({B}{R}) and that pays. All three
        // together cannot pay (the Star and the Signet both need the one
        // Wastes), and the Star with the Wastes makes one mana.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Mind Stone" },
            Battlefield: new[] { "Wastes", "Chromatic Star", "Rakdos Signet" }), new Seat());
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        var signet = t.In(t.Alice, ZoneType.Battlefield, "Rakdos Signet");
        t.ManaAnswer = p => new ChooseManaCommand(p.ManaPayment!.PayableSources!.Select(s => s.PermanentId).ToList());

        await t.RunAsync(t.InMain(() => LiveTable.Cast(stone)), maxTurns: 1);

        ManaPrompt(t).PayableSources!.Select(s => s.PermanentId)
            .Should().BeEquivalentTo(new[] { wastes.InstanceId, signet.InstanceId });
        stone.Zone.Should().Be(ZoneType.Battlefield, "the listed sources pay {2}: " + string.Join("; ", t.Problems));
        t.In(t.Alice, ZoneType.Battlefield, "Chromatic Star").Should().NotBeNull("the Star was not used");
    }

    /// <summary>
    /// The guard (#3916, #4094, #4095): on boards with sources whose mana
    /// abilities cost mana, and with mana restricted to a spell, every subset
    /// of the permanents is named; a source is listed exactly when it is in
    /// some accepted subset (listed equals accepted, both ways).
    /// </summary>
    [Theory]
    [InlineData("Lightning Bolt", "{R}", "Chromatic Star,Wastes")]
    [InlineData("Lightning Bolt", "{R}", "Rakdos Signet,Wastes")]
    [InlineData("Kalonian Tusker", "{G}{G}", "Mountain,Fire-Lit Thicket")]
    [InlineData("Lightning Bolt", "{R}{R}", "Mountain,Rakdos Signet")]
    [InlineData("Lightning Bolt", "{R}{G}", "Wastes,Chromatic Star,Rakdos Signet")]
    [InlineData("Mind Stone", "{2}", "Wastes,Chromatic Star,Rakdos Signet")]
    [InlineData("Lightning Bolt", "{G}", "Wastes,Fire-Lit Thicket")]
    [InlineData("Lightning Bolt", "{U}", "Island,Rakdos Signet")]
    [InlineData("Lightning Bolt", "{R}", "Shimmering Grotto")]
    [InlineData("Lightning Bolt", "{W}", "Mountain,Fire-Lit Thicket,Wooded Bastion")]
    [InlineData("Lightning Bolt", "{R}", "Island,Rakdos Signet,Mountain")]
    [InlineData("Lightning Bolt", "{B}", "Swamp,Chromatic Star")]
    [InlineData("Lightning Bolt", "{3}", "Mountain,Fire-Lit Thicket,Chromatic Star")]
    [InlineData("Lightning Bolt", "{R}{R}", "Island,Island,Fire-Lit Thicket,Chromatic Star")]
    [InlineData("Lightning Bolt", "{B}{R}{B}{R}", "Wastes,Rakdos Signet,Rakdos Signet")]
    [InlineData("Lightning Bolt", "{R}{R}{R}", "Forest,Rakdos Signet,Fire-Lit Thicket")]
    [InlineData("Kalonian Tusker", "{G}{G}", "Cavern of Souls,Fire-Lit Thicket")]
    [InlineData("Kalonian Tusker", "{G}{G}", "Cavern of Souls,Fire-Lit Thicket,Forest")]
    [InlineData("Kalonian Tusker", "{G}{G}", "Cavern of Souls,Fire-Lit Thicket,Island")]
    [InlineData("Lightning Bolt", "{R}", "Cavern of Souls,Rakdos Signet")]
    [InlineData("Kalonian Tusker", "{B}", "Cavern of Souls,Rakdos Signet")]
    [InlineData("Grizzly Bears", "{1}{G}", "Cavern of Souls,Cavern of Souls,Rakdos Signet,Chromatic Star")]
    [InlineData("Kalonian Tusker", "{G}{G}", "Cavern of Souls,Wooded Bastion,Wastes")]
    [InlineData("Lightning Bolt", "{G}{R}", "Forest,Mountain,Island")]
    public void EverySubset_IsListedExactlyWhenAccepted(string spell, string cost, string battlefield)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { spell }, Battlefield: battlefield.Split(',')), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var spend = ManaSpendContext.ForProspectiveCast(card, t.Alice);
        var resolver = new ManaPaymentResolver(t.Facade.ContinuousEffects);
        var c = ManaCost.Parse(cost);
        var perms = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Cast<ICard>().ToList();

        var listed = resolver.OptionsFor(t.Alice, c, spend, exclude: null, autoAvailable: false).Sources.Select(s => s.Source).ToList();
        var accepted = new List<List<ICard>>();
        for (var mask = 1; mask < (1 << perms.Count); mask++)
        {
            var named = perms.Where((_, i) => (mask & (1 << i)) != 0).ToList();
            if (resolver.ProblemWith(t.Alice, c, named, spend, null, spell) is null) accepted.Add(named);
        }
        var inAccepted = accepted.SelectMany(a => a).Distinct().ToList();
        string Names(IEnumerable<ICard> cs) => string.Join("+", cs.Select(x => x.Name));
        output.WriteLine($"listed=[{Names(listed)}] accepted={string.Join(" | ", accepted.Select(Names))}");

        listed.Should().OnlyContain(l => inAccepted.Contains(l), "a listed source is in some accepted set (#3916)");
        inAccepted.Should().OnlyContain(a => listed.Contains(a), "a source in an accepted set is listed (#4095)");
    }

    private static ManaPaymentViewDto ManaPrompt(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Select(p => p.ManaPayment).OfType<ManaPaymentViewDto>().First();
    }
}
