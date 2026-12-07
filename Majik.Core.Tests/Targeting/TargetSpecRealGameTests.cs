using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4601 (structural step 7.4) — one <see cref="TargetSpec"/> evaluation for the
/// candidates (CR 601.2c, 602.2b, 603.3d), the dry run and the recheck as a
/// spell or ability resolves (CR 608.2b), proved in real games.
/// <para>The CR 608.2b fixes this change makes (each was a bypass: a target that
/// had become illegal was acted on anyway):</para>
/// <list type="bullet">
///   <item>a triggered ability checked only that its target was still there,
///   not that it could still target it: hexproof, shroud or protection gained
///   in response was ignored
///   (<see cref="TriggeredAbility_TargetGainsProtectionInResponse_DoesNotResolve"/>);</item>
///   <item>an activated ability was not rechecked at all
///   (<see cref="ActivatedAbility_TargetBecomesANewObjectInResponse_DoesNotResolve"/>);</item>
///   <item>a triggered or activated ability with several targets acted on the
///   illegal ones too (<see cref="Recheck_KeepsTheLegalTargets_AndDropsTheIllegal"/>);</item>
///   <item>the dry run counted candidates the spell could not target, so an
///   action was offered that the cast then refused
///   (<see cref="DryRun_CountsOnlyTargetableCandidates"/>);</item>
///   <item>a sacrifice paid inside the effect instead of as the cost was
///   skipped when the target became illegal
///   (<see cref="SacrificeCost_IsPaidOnActivation"/>).</item>
/// </list>
/// </summary>
public class TargetSpecRealGameTests
{
    private readonly TestGame _game = new();

    private Card Bears(Majik.Core.Players.Player p) => _game.Place(p, "Grizzly Bears");

    /// <summary><paramref name="creature"/> gains hexproof until end of turn
    /// while the spell or ability is on the stack, as if Bob had answered with a
    /// hexproof spell. The grant is registered directly here; the same answer
    /// cast as a spell (Blossoming Defense, Vines of Vastwood) is proved in
    /// <see cref="GrantedUntargetabilityRealGameTests"/> (#4730).</summary>
    private static void GainsHexproofInResponse(Card creature) =>
        ((Creature)creature).ActiveEffects!.Register(new GrantKeywordUntilEndOfTurnEffect((Permanent)creature, "Hexproof"));

    /// <summary>Bob answers with <paramref name="name"/> (one blue or white mana)
    /// targeting his own <paramref name="creature"/>.</summary>
    private void BobRespondsWith(string name, string mana, Card creature)
    {
        var spell = _game.Place(_game.Bob, name, ZoneType.Hand);
        _game.AddMana(_game.Bob, mana);
        _game.Script(_game.Bob).QueuePriority(new PriorityAction.CastSpell(spell, []));
        _game.Script(_game.Bob).QueueTargets([creature]);
    }

    // ---- spells ----------------------------------------------------------

    [Fact]
    public async Task Spell_TargetBecomesIllegalBeforeResolution_IsCountered()
    {
        var bears = Bears(_game.Bob);
        var path = _game.Place(_game.Alice, "Path to Exile", ZoneType.Hand);
        _game.AddMana(_game.Alice, "W");
        var countered = _game.Record<SpellCounteredEvent>();

        (await _game.CastAsync(_game.Alice, path, bears)).Should().BeTrue();
        GainsHexproofInResponse(bears);
        await _game.ResolveAsync();

        // CR 608.2b / 702.11b — hexproof gained in response: the spell's only
        // target is illegal, so it is countered on resolution and does nothing.
        bears.Zone.Should().Be(ZoneType.Battlefield);
        countered.Should().ContainSingle(e => e.Reason == SpellCounterReason.AllTargetsIllegal);
        path.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task Spell_WithTwoTargets_OnlyTheIllegalOneIsSpared()
    {
        var bears = Bears(_game.Bob);
        var arcTrail = _game.Place(_game.Alice, "Arc Trail", ZoneType.Hand);
        _game.AddMana(_game.Alice, "1R");

        // Arc Trail: 2 damage to any target and 1 damage to any other target.
        (await _game.CastAsync(_game.Alice, arcTrail, bears, _game.Bob)).Should().BeTrue();
        BobRespondsWith("Unsummon", "U", bears);
        await _game.ResolveAsync();

        // CR 608.2b / 400.7 — the creature left: it is illegal and the spell
        // does nothing to it; the other target is still legal and is dealt its
        // damage.
        bears.Zone.Should().Be(ZoneType.Hand);
        ((Creature)bears).Damage.Should().Be(0);
        _game.Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task AnyOtherTarget_CannotRepeatTheFirstTarget()
    {
        var bears = Bears(_game.Bob);
        var arcTrail = _game.Place(_game.Alice, "Arc Trail", ZoneType.Hand);
        _game.AddMana(_game.Alice, "1R");

        // CR 601.2c — "any other target": the second requirement may not take
        // the first one's target; the cast is illegal and is reversed.
        (await _game.CastAsync(_game.Alice, arcTrail, bears, bears)).Should().BeFalse();
        _game.Services.Stack.IsEmpty.Should().BeTrue();
        arcTrail.Zone.Should().Be(ZoneType.Hand);
    }

    // ---- hexproof, shroud, protection -------------------------------------

    [Fact]
    public async Task Hexproof_OpponentsSpellCannotTargetIt_ItsControllersCan()
    {
        var bogle = _game.Place(_game.Bob, "Slippery Bogle");
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");
        var spec = TargetSpec.Creature();

        // CR 702.11b — hexproof: not a candidate for an opponent, a candidate
        // for its controller; the cast agrees with the candidates.
        TargetEvaluator.Candidates(spec, _game.Context(_game.Alice), new TargetChooser(_game.Alice, bolt, SourceIsSpell: true))
            .Should().NotContain(bogle);
        TargetEvaluator.Candidates(spec, _game.Context(_game.Bob), new TargetChooser(_game.Bob))
            .Should().Contain(bogle);
        (await _game.CastAsync(_game.Alice, bolt, bogle)).Should().BeFalse();
        bolt.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task Shroud_NoSpellCanTargetIt_NotEvenItsControllers()
    {
        var bears = Bears(_game.Alice);
        var greaves = _game.Place(_game.Alice, "Lightning Greaves");
        var equip = greaves.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 1);
        (await _game.ActivateAsync(_game.Alice, equip, bears)).Should().BeTrue();
        await _game.ResolveAsync();

        // CR 702.18a — shroud: no player's spell can target it.
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");
        TargetEvaluator.Candidates(TargetSpec.Creature(), _game.Context(_game.Alice), new TargetChooser(_game.Alice, bolt, SourceIsSpell: true))
            .Should().NotContain(bears);
        (await _game.CastAsync(_game.Alice, bolt, bears)).Should().BeFalse();
    }

    [Fact]
    public async Task Protection_ASpellOfThatColourCannotTargetIt()
    {
        // Sphinx of the Steel Wind: protection from red and from green.
        var sphinx = _game.Place(_game.Bob, "Sphinx of the Steel Wind");
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");

        // CR 702.16b — protection: not a candidate for a red source.
        TargetEvaluator.Candidates(TargetSpec.AnyTarget(), _game.Context(_game.Alice), new TargetChooser(_game.Alice, bolt, SourceIsSpell: true))
            .Should().NotContain(sphinx);
        (await _game.CastAsync(_game.Alice, bolt, sphinx)).Should().BeFalse();
        (await _game.CastAsync(_game.Alice, bolt, _game.Bob)).Should().BeTrue();
    }

    [Fact]
    public void DryRun_CountsOnlyTargetableCandidates()
    {
        // A requirement with a legacy gatherer that lists every creature, as
        // many factory requests do: the dry run used to count its raw pool, so
        // the action was offered and the cast then refused it (CR 601.2c).
        _game.Place(_game.Bob, "Slippery Bogle");
        var request = new TargetRequest("target creature", 1, 1, Array.Empty<object>(),
            CandidateGatherer: ctx => ctx.AllPlayers.SelectMany(p => p.Zones.Battlefield.GetCards()).Cast<object>().ToList());

        TargetFeasibility.HasLegalTargets(new[] { request }, _game.Context(_game.Alice)).Should().BeFalse();
        TargetFeasibility.HasLegalTargets(new[] { request }, _game.Context(_game.Bob)).Should().BeTrue();
    }

    // ---- abilities -------------------------------------------------------

    [Fact]
    public async Task TriggeredAbility_TargetGainsProtectionInResponse_DoesNotResolve()
    {
        var bears = Bears(_game.Bob);
        _game.Script(_game.Alice).QueueTargets([bears]);
        // Apostle's Blessing: target artifact or creature you control gains
        // protection from artifacts (the default pick) until end of turn.
        BobRespondsWith("Apostle's Blessing", "1W", bears);

        // Meteor Golem (an artifact): when it enters, destroy target nonland
        // permanent an opponent controls.
        _game.Enter(_game.Alice, "Meteor Golem");
        await _game.ResolveAsync();

        // CR 608.2b / 702.16b — the trigger's only target gained protection
        // from artifacts: it is illegal and the ability does not resolve. (The
        // recheck used to ask only whether the target was still there.)
        _game.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Apostle's Blessing");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ActivatedAbility_TargetBecomesANewObjectInResponse_DoesNotResolve()
    {
        var bears = Bears(_game.Bob);
        var endbringer = _game.Place(_game.Alice, "Endbringer");
        var ping = endbringer.Abilities.OfType<ActivatedAbility>()
            .First(a => a.TargetRequests.Count == 1 && a.TargetRequests[0].Description == "any target");

        (await _game.ActivateAsync(_game.Alice, ping, bears)).Should().BeTrue();
        // Ephemerate: exile target creature you control, then return it.
        BobRespondsWith("Ephemerate", "W", bears);
        await _game.ResolveAsync();

        // CR 608.2b / 400.7 — the creature that came back is a new object, not
        // the one targeted: the activated ability (which was not rechecked at
        // all) does not resolve and deals it no damage.
        bears.Zone.Should().Be(ZoneType.Battlefield);
        ((Creature)bears).Damage.Should().Be(0);
    }

    [Fact]
    public async Task Recheck_KeepsTheLegalTargets_AndDropsTheIllegal()
    {
        var bears = Bears(_game.Bob);
        var endbringer = _game.Place(_game.Alice, "Endbringer");
        var ping = endbringer.Abilities.OfType<ActivatedAbility>()
            .First(a => a.TargetRequests.Count == 1 && a.TargetRequests[0].Description == "any target");
        var chosen = new IReadOnlyList<object>[] { new object[] { bears }, new object[] { _game.Bob } };
        var requests = new[] { ping.TargetRequests[0], ping.TargetRequests[0] };
        var who = new TargetChooser(_game.Alice, endbringer);

        // The recheck by requirement: every target legal, nothing dropped.
        var before = TargetEvaluator.Recheck(requests, chosen, _game.Context(_game.Alice), who);
        before.Resolves.Should().BeTrue();
        before.Legal.Should().BeSameAs(chosen);

        (await _game.ActivateAsync(_game.Alice, ping, bears)).Should().BeTrue();
        BobRespondsWith("Unsummon", "U", bears);
        await _game.ResolveAsync();

        // CR 608.2b — the creature left: it is dropped from what the effects
        // see, the player stays, and the ability still resolves.
        var after = TargetEvaluator.Recheck(requests, chosen, _game.Context(_game.Alice), who);
        after.Resolves.Should().BeTrue();
        after.Legal[0].Should().BeEmpty();
        after.Legal[1].Should().ContainSingle().Which.Should().BeSameAs(_game.Bob);
    }

    [Fact]
    public async Task Another_TheSourceIsNotACandidate()
    {
        var giver = _game.Place(_game.Alice, "Giver of Runes");
        var bears = Bears(_game.Alice);
        var ability = giver.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 1);
        var spec = ability.TargetRequests[0].Spec;

        // CR 115.1 — "another target creature you control": the source is not
        // a candidate, the other creature is, and the activation agrees.
        spec.Rules.NotItsSource.Should().BeTrue();
        var candidates = TargetEvaluator.Candidates(spec, _game.Context(_game.Alice), new TargetChooser(_game.Alice, giver));
        candidates.Should().Contain(bears).And.NotContain(giver);
        TargetFeasibility.HasLegalTargets(ability.TargetRequests, _game.Context(_game.Alice), giver).Should().BeTrue();
        (await _game.ActivateAsync(_game.Alice, ability, giver)).Should().BeFalse();
    }

    [Fact]
    public async Task SacrificeCost_IsPaidOnActivation()
    {
        // Tectonic Edge: {1}, {T}, sacrifice: destroy target nonbasic land.
        // Activate only if an opponent controls four or more lands.
        var target = _game.Place(_game.Bob, "Field of Ruin");
        for (var i = 0; i < 3; i++) _game.Place(_game.Bob, "Mountain");
        var edge = _game.Place(_game.Alice, "Tectonic Edge");
        _game.AddMana(_game.Alice, "1");
        var destroy = edge.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 1);

        (await _game.ActivateAsync(_game.Alice, destroy, target)).Should().BeTrue();

        // CR 602.2b / 601.2h — Tectonic Edge is sacrificed as the cost, before
        // the ability resolves (it used to be moved by the effect, so a CR
        // 608.2b fizzle skipped the cost).
        edge.Zone.Should().Be(ZoneType.Graveyard);
        _game.Services.Stack.IsEmpty.Should().BeFalse();
        await _game.ResolveAsync();
        target.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ---- the spec and the request agree -----------------------------------

    [Fact]
    public void BuilderSpec_AndAPrintedPhraseRequest_AreTheSameEvaluation()
    {
        var bears = Bears(_game.Bob);
        var mine = Bears(_game.Alice);
        var fromBuilder = TargetRequest.For(TargetSpec.CreatureAnOpponentControls(), BotIntent.Removal);
        var fromPhrase = new TargetRequest("target creature an opponent controls", 1, 1, Array.Empty<object>());
        var who = new TargetChooser(_game.Alice);

        var a = TargetEvaluator.Candidates(fromBuilder.Spec, _game.Context(_game.Alice), who);
        var b = TargetEvaluator.Candidates(fromPhrase.Spec, _game.Context(_game.Alice), who);
        a.Should().Equal(b);
        a.Should().Contain(bears).And.NotContain(mine);
    }
}
