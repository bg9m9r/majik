using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4023 / #3949 — a mana ability whose cost is more than {T} (life, mana,
/// a counter, energy, another permanent) declares that cost, and the mana
/// prompt's list, auto-pay and payment all read it (CR 605.1, 601.2g-h,
/// 119.4, 107.4e). Real games through <see cref="GameFacade"/>, deck-built
/// cards, a remote seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaAbilityCostsInAGameTests
{
    [Fact]
    public async Task SunbakedCanyon_IsListedWithItsLifeCost_AndAutoPayPaysTheLife()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Sunbaked Canyon" }), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var canyon = t.In(t.Alice, ZoneType.Battlefield, "Sunbaked Canyon");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);

        var view = ManaPrompt(t);
        var listed = view.PayableSources!.Should().ContainSingle().Subject;
        listed.PermanentId.Should().Be(canyon.InstanceId);
        listed.CostNote.Should().Be("Pays 1 life");
        listed.SpendsPermanent.Should().BeFalse();
        view.AutoPayAvailable.Should().BeTrue("paying 1 of 20 life is not lethal");
        t.Bob.LifeTotal.Should().Be(17, string.Join("; ", t.Problems));
        t.Alice.LifeTotal.Should().Be(19, "the Canyon's life was paid once");
    }

    [Theory]
    [InlineData("Sunbaked Canyon")]
    [InlineData("Mana Confluence")]
    public async Task ALifePayingSource_AtOneLife_IsNotAutoPaid_AndTheReasonNamesIt(string land)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { land }), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var source = t.In(t.Alice, ZoneType.Battlefield, land);
        t.Alice.LoseLife(19);
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);

        var view = ManaPrompt(t);
        view.AutoPayAvailable.Should().BeFalse("paying the last life is the player's choice, not auto-pay's (CR 119.4)");
        view.AutoPayUnavailableReason!.Kind.Should().Be("WouldPayLastLife");
        view.AutoPayUnavailableReason.PermanentIds.Should().Equal(source.InstanceId);
        view.AutoPayUnavailableReason.Text.Should().Be($"Auto-pay will not pay your last life for {land}; name it to pay with it.");
        bolt.Zone.Should().Be(ZoneType.Hand, "the table's empty answer was refused and the cast cancelled");
        t.Alice.LifeTotal.Should().Be(1);
    }

    [Fact]
    public async Task ALifePayingSource_AtOneLife_NamedByThePlayer_PaysTheLastLife()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Mana Confluence" }), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var confluence = t.In(t.Alice, ZoneType.Battlefield, "Mana Confluence");
        t.Alice.LoseLife(19);
        t.PreferTargets.Add(t.Bob.Id);
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { confluence.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);

        bolt.Zone.Should().NotBe(ZoneType.Hand, "the named Confluence paid {R} and the bolt was cast: " + string.Join("; ", t.Problems));
        t.Alice.LifeTotal.Should().Be(0, "she paid her last life (CR 119.4)");
        t.Bob.LifeTotal.Should().Be(20, "she lost at state-based actions before the bolt resolved (CR 704.5a)");
    }

    [Fact]
    public async Task FireLitThicketAlone_CannotPayBurningTreeEmissary()
    {
        // {R/G}{R/G}: the Thicket makes {C} with {T}, or two mana for {R/G} and
        // {T}; alone it adds one mana net, so it cannot pay two.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Burning-Tree Emissary" }, Battlefield: new[] { "Fire-Lit Thicket" }), new Seat());
        var morph = t.In(t.Alice, ZoneType.Hand, "Burning-Tree Emissary");
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(morph.InstanceId);
            return null;
        }, maxTurns: 1);

        offered.Should().BeFalse("one land makes one mana net, and Burning-Tree Emissary costs two");
        morph.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task FireLitThicket_WithAMountain_PaysBurningTreeEmissary_ThroughItsFilter()
    {
        // The Mountain's {R} pays the Thicket's {R/G}; the Thicket adds {R}{G},
        // which pays {R/G}{R/G}. Listed with its cost.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Burning-Tree Emissary" }, Battlefield: new[] { "Fire-Lit Thicket", "Mountain" },
            Library: new[] { "Wastes", "Wastes", "Wastes" }), new Seat());
        var morph = t.In(t.Alice, ZoneType.Hand, "Burning-Tree Emissary");
        var thicket = t.In(t.Alice, ZoneType.Battlefield, "Fire-Lit Thicket");
        var mountain = t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        t.ManaAnswer = p => new ChooseManaCommand(p.ManaPayment!.PayableSources!.Select(s => s.PermanentId).ToList());

        await t.RunAsync(t.InMain(() => LiveTable.Cast(morph)), maxTurns: 1);

        var view = ManaPrompt(t);
        view.PayableSources!.Select(s => s.PermanentId).Should().BeEquivalentTo(new[] { thicket.InstanceId, mountain.InstanceId });
        morph.Zone.Should().Be(ZoneType.Battlefield, "Burning-Tree Emissary was cast and resolved: " + string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task WoodedBastion_WithTwoIslands_CannotPayKitchenFinks()
    {
        // {1}{G/W}{G/W}: the Islands' {U} cannot pay the Bastion's {G/W}, so the
        // Bastion makes only {C}; {C}{U}{U} does not pay it.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kitchen Finks" }, Battlefield: new[] { "Wooded Bastion", "Island", "Island" }), new Seat());
        var finks = t.In(t.Alice, ZoneType.Hand, "Kitchen Finks");
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(finks.InstanceId);
            return null;
        }, maxTurns: 1);

        offered.Should().BeFalse("the Bastion's filter needs {G} or {W}, which the Islands do not make (CR 107.4e)");
    }

    [Fact]
    public async Task IslandAndDimirSignet_AutoPayPsychicFrog_TheIslandPayingTheSignet()
    {
        // {U}{B}: the Island's {U} pays the Signet's {1}; the Signet adds {U}{B}.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Psychic Frog" }, Battlefield: new[] { "Island", "Dimir Signet" }), new Seat());
        var frog = t.In(t.Alice, ZoneType.Hand, "Psychic Frog");
        var island = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Island");
        var signet = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Dimir Signet");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(frog)), maxTurns: 1);

        frog.Zone.Should().Be(ZoneType.Battlefield, "the Signet's cost was paid by the Island: " + string.Join("; ", t.Problems));
        island.IsTapped.Should().BeTrue();
        signet.IsTapped.Should().BeTrue();
        ManaPrompt(t).PayableSources!.Single(s => s.PermanentId == signet.InstanceId).CostNote
            .Should().Be("Costs {1} from your mana pool");
    }

    [Fact]
    public async Task MountainAndFireLitThicket_AutoPayKalonianTusker_ThroughTheFilter()
    {
        // {G}{G}: the Mountain's {R} pays the Thicket's {R/G}, which adds {G}{G}.
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kalonian Tusker" }, Battlefield: new[] { "Mountain", "Fire-Lit Thicket" }), new Seat());
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tusker)), maxTurns: 1);

        tusker.Zone.Should().Be(ZoneType.Battlefield, "the filter turned {R} into {G}{G}: " + string.Join("; ", t.Problems));
        t.Alice.ManaPool.Total.Should().Be(0);
    }

    [Theory]
    [InlineData("Badgermole Cub")]   // {1}{G}
    [InlineData("Garruk's Companion")] // {G}{G}
    public async Task WoodedBastion_FedOnlyByAnIsland_IsNotAFilterForGreen(string creature)
    {
        // CR 107.4e — the Island's {U} cannot pay {G/W}, so the Bastion makes
        // only {C}; {C}{U} has no {G}. (The issue's "Cub taps both" was wrong.)
        var t = LiveTable.Create(new Seat(Hand: new[] { creature }, Battlefield: new[] { "Wooded Bastion", "Island" }), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, creature);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(card.InstanceId);
            return null;
        }, maxTurns: 1);

        offered.Should().BeFalse();
    }

    /// <summary>
    /// A source that only feeds another source's mana cost (Wastes paying a
    /// Signet's {1}) makes mana the payment needs (CR 605.3a, 601.2g): it is
    /// listed, and naming it with the source it feeds pays. Chromatic Star is
    /// the case auto-pay never pays (it sacrifices itself), so naming is the
    /// only way to use it.
    /// </summary>
    [Theory]
    [InlineData("Lightning Bolt", "Chromatic Star,Wastes")]
    [InlineData("Lightning Bolt", "Rakdos Signet,Wastes")]
    [InlineData("Kalonian Tusker", "Fire-Lit Thicket,Mountain")]
    public async Task AFeeder_IsListed_AndNamedWithTheSourceItFeeds_Pays(string spell, string battlefield)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { spell }, Battlefield: battlefield.Split(',')), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var sources = battlefield.Split(',').Select(n => t.In(t.Alice, ZoneType.Battlefield, n).InstanceId).ToList();
        t.PreferTargets.Add(t.Bob.Id);
        t.ManaAnswer = _ => new ChooseManaCommand(sources);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), maxTurns: 1);

        ManaPrompt(t).PayableSources!.Select(s => s.PermanentId).Should().BeEquivalentTo(sources,
            "the feeder makes mana the other source's ability needs, so it is listed (listed equals accepted, #3916)");
        t.Problems.Should().BeEmpty();
        card.Zone.Should().NotBe(ZoneType.Hand, "the named sources paid");
    }

    [Theory]
    [InlineData("Lightning Bolt", "Chromatic Star,Wastes", "Wastes")]
    [InlineData("Lightning Bolt", "Rakdos Signet,Wastes", "Wastes")]
    [InlineData("Kalonian Tusker", "Fire-Lit Thicket,Mountain", "Mountain")]
    public async Task AFeeder_NamedAlone_IsRefused(string spell, string battlefield, string feeder)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { spell }, Battlefield: battlefield.Split(',')), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var named = t.In(t.Alice, ZoneType.Battlefield, feeder);
        t.PreferTargets.Add(t.Bob.Id);
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { named.InstanceId });

        // The refused answer is reported, and the table cancels the cast.
        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), maxTurns: 1);

        t.Problems.Should().Contain(p => p.StartsWith("ChooseManaCommand rejected") && p.Contains($"{feeder} makes no mana"),
            "without the source it feeds, its mana pays nothing the spell needs");
    }

    private static ManaPaymentViewDto ManaPrompt(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Select(p => p.ManaPayment).OfType<ManaPaymentViewDto>().First();
    }
}
