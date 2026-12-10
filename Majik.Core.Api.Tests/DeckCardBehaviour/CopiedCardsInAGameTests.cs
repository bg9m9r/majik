using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3703, CR 707.2, 614.12 — a token that is a copy of a card has the card's abilities of every kind, whether
/// the card is a definition or built by its factory: it is built as the card is, so it has what its build
/// registers and asks what it asks as it enters.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CopiedCardsInAGameTests
{
    private static Seat Counterpart(string copied, params string[] more) =>
        new(Hand: ["Cackling Counterpart"], Battlefield: [copied, "Island", "Island", "Island", .. more]);

    /// <summary>CR 707.2, 603.6a — a token copy of Thraben Inspector has its enters trigger: it investigates.</summary>
    [Fact]
    public async Task ATokenCopyOfThrabenInspector_Investigates_AsItEnters()
    {
        var t = LiveTable.Create(Counterpart("Thraben Inspector"), new Seat());
        var inspector = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Thraben Inspector");
        t.PreferTargets.Add(inspector.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")), () => null));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Thraben Inspector").Should().Be(2, "the original and its token copy");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Clue").Should().Be(1, "the copy's enters trigger investigated once");
    }

    /// <summary>CR 707.2, 614.12, 607.2d — a token that is a copy of Dauntless Bodyguard chooses another creature as
    /// it enters, and its sacrifice gives that creature indestructible.</summary>
    [Fact]
    public async Task ATokenCopyOfDauntlessBodyguard_ChoosesAsItEnters_AndItsSacrificeProtectsThatCreature()
    {
        var t = LiveTable.Create(Counterpart("Dauntless Bodyguard", "Grizzly Bears"), new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dauntless Bodyguard");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(original.InstanceId);
        var offered = new List<string>();
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            offered.AddRange(options.Select(o => o.Label));
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == "Grizzly Bears").Id]);
        };
        Creature? token = null;
        (bool Bears, bool Original) seen = default;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")),
            () =>
            {
                token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                return new ActivateAbilityCommand(token.InstanceId, token.Abilities.OfType<ActivatedAbility>().Single().Id);
            },
            () =>
            {
                seen = (bears.HasEffectiveKeyword("Indestructible"), original.HasEffectiveKeyword("Indestructible"));
                return null;
            }));

        t.Problems.Should().BeEmpty();
        offered.Should().BeEquivalentTo(["Dauntless Bodyguard", "Grizzly Bears"], "another creature Alice controls than the token");
        token!.Zone.Should().NotBe(ZoneType.Battlefield, "the token sacrificed itself");
        seen.Should().Be((true, false), "the creature the token chose, and only it, is indestructible");
    }

    /// <summary>CR 707.2 — a token copy of a factory-built card (Mishra's Self-Replicator) has its cast trigger.</summary>
    [Fact]
    public async Task ATokenCopyOfMishrasSelfReplicator_HasItsCastTrigger()
    {
        var t = LiveTable.Create(Counterpart("Mishra's Self-Replicator"), new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Mishra's Self-Replicator");
        t.PreferTargets.Add(original.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")), () => null));

        t.Problems.Should().BeEmpty();
        var token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        token.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    /// <summary>CR 707.3, 707.2 — a token that is a copy of a Clone that is a copy of Fiery Hellhound is a
    /// Fiery Hellhound: it has the ability, and "this creature" is the token.</summary>
    [Fact]
    public async Task ATokenCopyOfACloneOfFieryHellhound_PumpsItself()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Clone", "Cackling Counterpart"],
                Battlefield: ["Fiery Hellhound", "Island", "Island", "Island", "Island", "Island", "Island", "Island", "Mountain"]),
            new Seat());
        var image = (Creature)t.In(t.Alice, ZoneType.Hand, "Clone");
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == "Fiery Hellhound").Id]);
        };
        t.PreferTargets.Add(image.InstanceId);
        Creature? token = null;
        int power = 0;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(image),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")),
            () =>
            {
                token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                return new ActivateAbilityCommand(token.InstanceId, token.Abilities.OfType<ActivatedAbility>().Single().Id);
            },
            () => { power = t.Facade.ContinuousEffects.Compute(token!).Power; return null; }));

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull();
        token!.Name.Should().Be("Fiery Hellhound");
        power.Should().Be(3, "the token's own ability gave the token +1/+0");
    }

    // ── #5414: a permanent that enters as a copy of a card built from code ────────────────────────

    private static void Choose(LiveTable t, string name) =>
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == name).Id]);
        };

    private static (int Power, int Toughness) Size(LiveTable t, Creature creature)
    {
        var values = t.Facade.ContinuousEffects.Compute(creature);
        return (values.Power, values.Toughness);
    }

    /// <summary>
    /// CR 707.2, 611.3a — a Clone that enters as a copy of Goblin King (a static ability its factory registers)
    /// has it: the other Goblins get +1/+1 for the copy too. Once the original is gone the copy's ability
    /// still pumps; when the copy is destroyed the ability goes with it.
    /// </summary>
    [Fact]
    public async Task ACloneEnteringAsAGoblinKing_PumpsTheOtherGoblins_UntilItIsDestroyed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Clone", "Doom Blade", "Doom Blade"],
                Battlefield: ["Goblin King", "Goblin Guide", "Island", "Island", "Island", "Island", "Swamp", "Swamp", "Swamp", "Swamp", "Swamp", "Swamp"]),
            new Seat());
        var guide = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Goblin Guide");
        var king = t.In(t.Alice, ZoneType.Battlefield, "Goblin King");
        var clone = (Creature)t.In(t.Alice, ZoneType.Hand, "Clone");
        var blades = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Doom Blade").ToList();
        Choose(t, "Goblin King");
        (int, int) before = default, withCopy = default, copyAlone = default, afterwards = default;

        await t.RunAsync(t.InMain(
            () => { before = Size(t, guide); return LiveTable.Cast(clone); },
            () =>
            {
                withCopy = Size(t, guide);
                t.PreferTargets.Add(king.InstanceId);
                return LiveTable.Cast(blades[0]);
            },
            () =>
            {
                copyAlone = Size(t, guide);
                t.PreferTargets.Add(clone.InstanceId);
                return LiveTable.Cast(blades[1]);
            },
            () => { afterwards = Size(t, guide); return null; }));

        t.Problems.Should().BeEmpty();
        before.Should().Be((3, 3), "Goblin Guide is 2/2 and the Goblin King gives +1/+1");
        withCopy.Should().Be((4, 4), "the Clone is a Goblin King too: a second +1/+1");
        king.Zone.Should().Be(ZoneType.Graveyard);
        copyAlone.Should().Be((3, 3), "the copy's own ability pumps once the original is gone");
        clone.Zone.Should().Be(ZoneType.Graveyard);
        afterwards.Should().Be((2, 2), "the copy's ability ended with the copy");
    }

    /// <summary>
    /// CR 707.2, 614.12, 119.6 — a Clone that enters as a copy of Rampaging Ferocidon (a replacement effect its
    /// factory registers while it is on the battlefield) has it: players can't gain life, with the original
    /// gone too. When the copy is destroyed they can.
    /// </summary>
    [Fact]
    public async Task ACloneEnteringAsRampagingFerocidon_StopsLifeGain_UntilItIsDestroyed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Clone", "Doom Blade", "Doom Blade", "Lightning Helix", "Lightning Helix"],
                Battlefield: ["Rampaging Ferocidon", "Island", "Island", "Island", "Island", "Swamp", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Mountain", "Mountain", "Plains", "Plains", "Plains", "Plains"]),
            new Seat());
        var original = t.In(t.Alice, ZoneType.Battlefield, "Rampaging Ferocidon");
        var clone = (Creature)t.In(t.Alice, ZoneType.Hand, "Clone");
        var blades = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Doom Blade").ToList();
        var helixes = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Lightning Helix").ToList();
        Choose(t, "Rampaging Ferocidon");
        int lifeBefore = 0, lifeAfter = 0, lifeAfterAgain = 0, lifeBeforeAgain = 0;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(clone),
            () =>
            {
                t.PreferTargets.Add(original.InstanceId);
                return LiveTable.Cast(blades[0]);
            },
            () =>
            {
                lifeBefore = t.Alice.LifeTotal;
                t.PreferTargets.Add(t.Bob.Id);
                return LiveTable.Cast(helixes[0]);
            },
            () =>
            {
                lifeAfter = t.Alice.LifeTotal;
                t.PreferTargets.Add(clone.InstanceId);
                return LiveTable.Cast(blades[1]);
            },
            () =>
            {
                lifeBeforeAgain = t.Alice.LifeTotal;
                t.PreferTargets.Add(t.Bob.Id);
                return LiveTable.Cast(helixes[1]);
            },
            () => { lifeAfterAgain = t.Alice.LifeTotal; return null; }));

        t.Problems.Should().BeEmpty();
        original.Zone.Should().Be(ZoneType.Graveyard);
        clone.Zone.Should().Be(ZoneType.Graveyard);
        lifeAfter.Should().Be(lifeBefore, "the Clone's copy of Ferocidon stops Lightning Helix's life gain");
        lifeAfterAgain.Should().Be(lifeBeforeAgain + 3, "with the copy gone, Lightning Helix gains 3");
    }

    /// <summary>
    /// CR 707.2, 614.12, 702.43a — a Clone that enters as a copy of Arcbound Worker (0/0 with modular 1, a
    /// replacement effect its factory registers for its own entering) enters with the +1/+1 counter too: it
    /// is a 1/1 and stays on the battlefield.
    /// </summary>
    [Fact]
    public async Task ACloneEnteringAsArcboundWorker_EntersWithItsModularCounter()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Clone"], Battlefield: ["Arcbound Worker", "Island", "Island", "Island", "Island"]),
            new Seat());
        var clone = (Creature)t.In(t.Alice, ZoneType.Hand, "Clone");
        // The real Worker is a 0/0 that would die before the Clone is cast: it carries a counter.
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Arcbound Worker")).Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
        Choose(t, "Arcbound Worker");
        (int, int) size = default;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(clone), () => { size = Size(t, clone); return null; }));

        t.Problems.Should().BeEmpty();
        clone.Zone.Should().Be(ZoneType.Battlefield, "a 0/0 would have died as a state-based action");
        size.Should().Be((1, 1), "the copy has modular 1: it entered with a +1/+1 counter");
    }

    // ── #5414: a permanent that becomes a copy of a card built from code ──────────────────────────

    /// <summary>
    /// <summary>
    /// CR 707.2, 602.5 — Saheeli's -2 makes Sol Ring a copy of Cursed Totem (a static ability its factory
    /// registers) until end of turn: with the real Totem destroyed, activated abilities of creatures still
    /// can't be activated while the copy lasts, and can be again on the next turn.
    /// </summary>
    [Fact]
    public async Task AnArtifactThatBecomesCursedTotem_StopsCreaturesActivatingAbilities_UntilTheEndOfTheTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shatter"],
                Battlefield: ["Saheeli, Sublime Artificer", "Cursed Totem", "Sol Ring", "Fiery Hellhound", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var saheeli = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Saheeli, Sublime Artificer");
        var totem = t.In(t.Alice, ZoneType.Battlefield, "Cursed Totem");
        var ring = t.In(t.Alice, ZoneType.Battlefield, "Sol Ring");
        var hellhound = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Fiery Hellhound");
        var pump = hellhound.Abilities.OfType<ActivatedAbility>().Single().Id;
        bool Offered(PromptDto p) => p.LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == pump) == true;
        bool? withTotem = null, withCopy = null, nextTurn = null;
        var step = 0;
        Func<PromptDto, GameCommand?> alice = p =>
        {
            if (!t.IsMain || t.StackCount > 0 || !t.AliceTurn) return null;
            if (t.Facade.CurrentTurn == 1)
            {
                switch (step++)
                {
                    case 0:
                        withTotem = Offered(p);
                        t.TargetOrder.Enqueue(ring.InstanceId);
                        t.TargetOrder.Enqueue(totem.InstanceId);
                        return new ActivateLoyaltyAbilityCommand(saheeli.InstanceId,
                            saheeli.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2).Id);
                    case 1:
                        t.PreferTargets.Add(totem.InstanceId);
                        return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shatter"));
                    case 2:
                        withCopy = Offered(p);
                        return null;
                }
            }
            else if (t.Facade.CurrentTurn == 3 && nextTurn is null) nextTurn = Offered(p);
            return null;
        };

        await t.RunAsync(alice, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        totem.Zone.Should().Be(ZoneType.Graveyard, "the real Cursed Totem was destroyed");
        withTotem.Should().BeFalse("the real Cursed Totem stops the Hellhound's ability");
        withCopy.Should().BeFalse("Sol Ring, a copy of Cursed Totem, does as well");
        nextTurn.Should().BeTrue("the copy ended with the turn");
    }

    // Rule 613.2a, 707.2, 514.2. Coating makes the Clone an artifact for Saheeli's first target.
    [Fact]
    public async Task SaheeliTemporarilyCopiesOverAClonedGoblinKing()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Clone"], Battlefield:
            ["Goblin King", "Goblin Guide", "Grizzly Bears", "Liquimetal Coating", "Saheeli, Sublime Artificer",
             "Island", "Island", "Island", "Island"]), new Seat());
        var clone = (Creature)t.In(t.Alice, ZoneType.Hand, "Clone");
        var guide = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Goblin Guide");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var coating = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Liquimetal Coating");
        var saheeli = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Saheeli, Sublime Artificer");
        Choose(t, "Goblin King");
        var seen = new List<(string Name, int Power, int Toughness)>();
        void ObserveCopy()
        {
            var (power, toughness) = Size(t, guide);
            seen.Add((clone.GetEffectiveName(), power, toughness));
        }

        var firstTurn = t.InMain(
            () => LiveTable.Cast(clone),
            () =>
            {
                ObserveCopy();
                t.TargetOrder.Enqueue(clone.InstanceId);
                return new ActivateAbilityCommand(coating.InstanceId, coating.Abilities.OfType<ActivatedAbility>().Single().Id);
            },
            () =>
            {
                t.TargetOrder.Enqueue(clone.InstanceId);
                t.TargetOrder.Enqueue(bears.InstanceId);
                return new ActivateLoyaltyAbilityCommand(saheeli.InstanceId,
                    saheeli.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2).Id);
            },
            () => { ObserveCopy(); return null; });

        await t.RunAsync(p =>
        {
            if (t.Facade.CurrentTurn == 1) return firstTurn(p);
            if (seen.Count == 2) ObserveCopy();
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        seen.Should().Equal(("Goblin King", 4, 4), ("Grizzly Bears", 3, 3), ("Goblin King", 4, 4));
    }

}
