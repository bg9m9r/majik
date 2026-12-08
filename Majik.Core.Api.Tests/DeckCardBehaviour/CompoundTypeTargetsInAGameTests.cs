using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4908 — CR 115.1, 205.2a, 601.2c: a target is offered exactly what the
/// card prints. Two card types side by side are both required ("target
/// artifact creature"), a list offers each alternative ("creature or
/// Vehicle"), and a card that prints no player is offered none. One real game
/// per card the fix changed: an illegal target is not offered, a legal one is.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CompoundTypeTargetsInAGameTests
{
    /// <summary>Everything offered at Alice's last target prompt.</summary>
    private static (HashSet<Guid> Objects, HashSet<Guid> Players, HashSet<Guid> Spells) Offered(LiveTable t)
    {
        lock (t.Prompts)
        {
            var p = t.Prompts.Last(x => x.PlayerId == t.Alice.Id && x.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
            return ((p.Candidates ?? []).Select(c => c.InstanceId).ToHashSet(),
                (p.PlayerCandidates ?? []).Select(c => c.Id).ToHashSet(),
                (p.StackCandidates ?? []).Select(c => c.Id).ToHashSet());
        }
    }

    private static ActivateAbilityCommand ActivateTargeted(ICard card)
    {
        var ability = card.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility && a.TargetRequests.Count > 0);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    [Fact]
    public async Task MoltenFrame_IsOfferedTheArtifactCreature_NotACreatureOrAnArtifactAlone()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Molten Frame"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears", "Ornithopter", "Darksteel Relic"]));
        var frame = t.In(t.Alice, ZoneType.Hand, "Molten Frame");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var thopter = t.In(t.Bob, ZoneType.Battlefield, "Ornithopter");
        var relic = t.In(t.Bob, ZoneType.Battlefield, "Darksteel Relic");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(frame)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(thopter.InstanceId, "Ornithopter is an artifact and a creature (CR 205.2a)");
        offered.Objects.Should().NotContain(bears.InstanceId, "a creature that is no artifact is not an artifact creature");
        offered.Objects.Should().NotContain(relic.InstanceId, "an artifact that is no creature is not an artifact creature");
        thopter.Zone.Should().Be(ZoneType.Graveyard, "Molten Frame destroyed it");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task MoltenFrame_IsCountered_WhenItsTargetStopsBeingAnArtifact()
    {
        // CR 608.2b — a target is judged again as the spell resolves, by the
        // types it has then (CR 613.1d). The creature is an artifact through
        // a continuous effect when Molten Frame is cast; the effect ends while
        // the spell is on the stack.
        var t = LiveTable.Create(
            new Seat(Hand: ["Molten Frame"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var frame = t.In(t.Alice, ZoneType.Hand, "Molten Frame");
        var bears = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var effects = t.Alice.Game!.Services.Effects;
        var becomesArtifact = new AddCardTypeEffect(bears, CardType.Artifact);
        effects.Register(becomesArtifact);

        var step = 0;
        await t.RunAsync(_ =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (step == 0 && t.StackCount == 0) { step = 1; return LiveTable.Cast(frame); }
            // Alice has priority with Molten Frame on the stack: the effect ends now.
            if (step == 1 && t.StackCount == 1) { step = 2; effects.Unregister(becomesArtifact); }
            return null;
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(2, "Molten Frame was cast and was on the stack when the effect ended");
        Offered(t).Objects.Should().Contain(bears.InstanceId, "it was an artifact creature when the target was chosen (CR 613.1d)");
        bears.Zone.Should().Be(ZoneType.Battlefield,
            "its only target stopped being an artifact: Molten Frame does not resolve (CR 608.2b)");
        ((Creature)bears).Damage.Should().Be(0);
        frame.Zone.Should().Be(ZoneType.Graveyard, "a spell that does not resolve is put into its owner's graveyard (CR 608.2b)");
    }

    [Fact]
    public async Task BounceOff_IsOfferedACreatureAndAVehicle_NotAnotherArtifact()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bounce Off"], Battlefield: ["Island", "Island"]),
            new Seat(Battlefield: ["Grizzly Bears", "Smuggler's Copter", "Darksteel Relic"]));
        var bounce = t.In(t.Alice, ZoneType.Hand, "Bounce Off");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var copter = t.In(t.Bob, ZoneType.Battlefield, "Smuggler's Copter");
        var relic = t.In(t.Bob, ZoneType.Battlefield, "Darksteel Relic");
        t.PreferTargets.Add(copter.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bounce)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(bears.InstanceId).And.Contain(copter.InstanceId,
            "\"creature or Vehicle\" names both (CR 205.3g: Vehicle is an artifact type)");
        offered.Objects.Should().NotContain(relic.InstanceId, "an artifact that is neither is not offered");
        copter.Zone.Should().Be(ZoneType.Hand, "Bounce Off returned the Vehicle");
    }

    [Fact]
    public async Task ThespiansStage_IsOfferedAnOpponentsLand()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Thespian's Stage", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Forest", "Grizzly Bears"]));
        var stage = t.In(t.Alice, ZoneType.Battlefield, "Thespian's Stage");
        var forest = t.In(t.Bob, ZoneType.Battlefield, "Forest");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(forest.InstanceId);

        await t.RunAsync(t.InMain(() => ActivateTargeted(stage)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(forest.InstanceId, "\"target land\" is any land, an opponent's too (CR 115.1)");
        offered.Objects.Should().NotContain(bears.InstanceId);
    }

    [Fact]
    public async Task BaSingSe_Earthbend_IsOfferedALandCreatureYouControl_NotAnOpponentsLand()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Ba Sing Se", "Forest", "Forest", "Forest", "Dryad Arbor"]),
            new Seat(Battlefield: ["Forest"]));
        var city = t.In(t.Alice, ZoneType.Battlefield, "Ba Sing Se");
        var arbor = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        var theirs = t.In(t.Bob, ZoneType.Battlefield, "Forest");
        t.PreferTargets.Add(arbor.InstanceId);

        await t.RunAsync(t.InMain(() => ActivateTargeted(city)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(arbor.InstanceId, "Dryad Arbor is a land and a creature: it is a land you control (CR 205.2a)");
        offered.Objects.Should().NotContain(theirs.InstanceId, "\"you control\"");
        arbor.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2, "earthbend 2 put two +1/+1 counters on it (CR 701.59a)");
    }

    [Fact]
    public async Task MunitionsExpert_IsOfferedACreatureAndAPlaneswalker_NotAPlayer()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Munitions Expert"], Battlefield: ["Swamp", "Mountain"]),
            new Seat(Battlefield: ["Llanowar Elves", "Jace Beleren"]));
        var expert = t.In(t.Alice, ZoneType.Hand, "Munitions Expert");
        var elves = t.In(t.Bob, ZoneType.Battlefield, "Llanowar Elves");
        var jace = t.In(t.Bob, ZoneType.Battlefield, "Jace Beleren");
        t.PreferTargets.Add(elves.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(expert)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(elves.InstanceId).And.Contain(jace.InstanceId);
        offered.Players.Should().BeEmpty("the card prints \"target creature or planeswalker\": no player (CR 115.1)");
        elves.Zone.Should().Be(ZoneType.Graveyard, "one Goblin (the Expert itself): 1 damage to the chosen 1/1 is lethal (CR 704.5g)");
    }

    [Fact]
    public async Task IzzetCharm_DamageMode_IsOfferedACreature_NotAPlayerOrAPlaneswalker()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Izzet Charm"], Battlefield: ["Island", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears", "Jace Beleren"]));
        var charm = t.In(t.Alice, ZoneType.Hand, "Izzet Charm");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var jace = t.In(t.Bob, ZoneType.Battlefield, "Jace Beleren");
        t.ModeAnswer = 1;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(charm)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(bears.InstanceId);
        offered.Objects.Should().NotContain(jace.InstanceId, "\"deals 2 damage to target creature\"");
        offered.Players.Should().BeEmpty("\"deals 2 damage to target creature\"");
        bears.Zone.Should().Be(ZoneType.Graveyard, "2 damage is lethal to a 2/2");
    }

    [Fact]
    public async Task HidetsugusSecondRite_IsOfferedEitherPlayer()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Hidetsugu's Second Rite"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat());

        var rite = t.In(t.Alice, ZoneType.Hand, "Hidetsugu's Second Rite");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(rite)));

        t.Problems.Should().BeEmpty();
        Offered(t).Players.Should().Contain(t.Bob.Id).And.Contain(t.Alice.Id, "\"target player\" is any player, its caster too (CR 115.1)");
    }

    [Fact]
    public async Task CinderHellion_IsOfferedTheOpponentAndAPlaneswalker_NotItsController()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cinder Hellion"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Jace Beleren", "Grizzly Bears"]));
        var hellion = t.In(t.Alice, ZoneType.Hand, "Cinder Hellion");
        var jace = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Jace Beleren");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var loyalty = jace.Counters.Count(CounterType.Loyalty);
        t.PreferTargets.Add(jace.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(hellion)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(jace.InstanceId, "\"target opponent or planeswalker\" (CR 115.1)");
        offered.Objects.Should().NotContain(bears.InstanceId);
        offered.Players.Should().Contain(t.Bob.Id).And.NotContain(t.Alice.Id);
        jace.Counters.Count(CounterType.Loyalty).Should().Be(loyalty - 2, "2 damage to a planeswalker removes two loyalty (CR 120.3c)");
    }

    [Fact]
    public async Task NahirisWrath_IsOfferedCreaturesAndPlaneswalkers_NotAPlayer()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Nahiri's Wrath", "Hill Giant"], Battlefield: ["Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears", "Jace Beleren"]));
        var wrath = t.In(t.Alice, ZoneType.Hand, "Nahiri's Wrath");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var jace = t.In(t.Bob, ZoneType.Battlefield, "Jace Beleren");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(wrath, x: 1)));

        t.Problems.Should().BeEmpty();
        var offered = Offered(t);
        offered.Objects.Should().Contain(bears.InstanceId).And.Contain(jace.InstanceId);
        offered.Players.Should().BeEmpty("the card prints \"target creatures and/or planeswalkers\": no player (CR 115.1)");
    }

    [Fact]
    public async Task Cursecatcher_IsOfferedAnInstantSpell_NotACreatureSpell()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears", "Opt"], Battlefield: ["Cursecatcher", "Forest", "Forest", "Island"]),
            new Seat());
        var catcher = t.In(t.Alice, ZoneType.Battlefield, "Cursecatcher");
        var bearsCard = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var opt = t.In(t.Alice, ZoneType.Hand, "Opt");

        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (step == 0 && t.StackCount == 0) { step = 1; return LiveTable.Cast(bearsCard); }
            if (step == 1 && t.StackCount == 1) { step = 2; return LiveTable.Cast(opt); }
            if (step == 2 && t.StackCount == 2) { step = 3; return ActivateTargeted(catcher); }
            return null;
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(3);
        var offered = Offered(t);
        var names = t.Prompts.Last(x => x.PlayerId == t.Alice.Id && x.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            .StackCandidates!.Select(c => c.CardName).ToList();
        names.Should().Contain("Opt", "an instant spell is an instant or sorcery spell");
        names.Should().NotContain("Grizzly Bears", "the card prints \"target instant or sorcery spell\" (CR 115.1)");
        offered.Spells.Should().HaveCount(1);
    }
}
