using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3892 — protection (CR 702.16) in real games with deck-built cards, through
/// the one quality model and the one predicate. Each part is proven with a
/// matching source and a control that lacks the quality.
/// <para>
/// Yawgmoth's "Protection from Humans" is bound from the card data, and block,
/// target, combat damage and noncombat (fight) damage are proven here in real
/// games. Its <c>[Validates]</c> is on
/// <see cref="Yawgmoth_ProtectionFromHumans_AHumanAttachmentFallsOff_DEBT"/>,
/// which also covers "can't be enchanted or equipped by a Human" with a
/// Human-typed attachment built in the test (no printed card can produce it).
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ProtectionInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";

    // ── Yawgmoth: protection from Humans (subtype) ──────────────────────

    /// <summary>CR 702.16f — a Human can't block Yawgmoth; a Cat can.</summary>
    [Fact]
    public async Task Yawgmoth_AHumanCannotBlockIt_ACatCan()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { Yawgmoth }),
            new Seat(Battlefield: new[] { "Elite Vanguard", "Savannah Lions" }));
        var yawgmoth = t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var human = t.In(t.Bob, ZoneType.Battlefield, "Elite Vanguard");
        var cat = t.In(t.Bob, ZoneType.Battlefield, "Savannah Lions");
        t.Attack.Add(yawgmoth.InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        var block = t.Prompts.FirstOrDefault(p => p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        block.Should().NotBeNull("Yawgmoth attacked and Bob was asked for blockers");
        IReadOnlyList<Guid> CanBlock(ICard c) =>
            block!.BlockOptions?.FirstOrDefault(o => o.BlockerId == c.InstanceId)?.AttackerIds ?? Array.Empty<Guid>();
        CanBlock(cat).Should().Contain(yawgmoth.InstanceId, "a Cat may block Yawgmoth");
        CanBlock(human).Should().NotContain(yawgmoth.InstanceId, "protection from Humans: a Human can't block Yawgmoth (CR 702.16f)");
    }

    /// <summary>CR 702.16b — Grim Lavamancer (a Human) can't target Yawgmoth;
    /// it can target Grizzly Bears.</summary>
    [Fact]
    public async Task Yawgmoth_AHumansAbilityCannotTargetIt()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { Yawgmoth, "Grizzly Bears" }),
            new Seat(Battlefield: new[] { "Mountain", "Grim Lavamancer" }, Graveyard: new[] { "Wastes", "Wastes" }));
        var yawgmoth = (Creature)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lavamancer = t.In(t.Bob, ZoneType.Battlefield, "Grim Lavamancer");
        t.PreferTargets.Add(yawgmoth.InstanceId);
        var activated = false;

        GameCommand? Bob(PromptDto p)
        {
            if (activated || t.StackCount > 0) return null;
            var ability = p.LegalActions?.ActivatableAbilities?.FirstOrDefault(a => a.PermanentInstanceId == lavamancer.InstanceId && a.Kind == "Activated");
            if (ability is null) return null;
            activated = true;
            return new ActivateAbilityCommand(lavamancer.InstanceId, ability.AbilityId);
        }

        await t.RunAsync(_ => null, Bob);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue("Grim Lavamancer's ability was activated");
        var target = t.Prompts.FirstOrDefault(p => p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        target.Should().NotBeNull();
        var candidates = (target!.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList();
        candidates.Should().Contain(bears.InstanceId, "a creature without protection is a legal target");
        candidates.Should().NotContain(yawgmoth.InstanceId, "protection from Humans: a Human's ability can't target Yawgmoth (CR 702.16b)");
        yawgmoth.Damage.Should().Be(0);
    }

    /// <summary>CR 702.16e — Yawgmoth blocks a 2/1; combat damage from a Human
    /// (Elite Vanguard) is prevented, from a Cat (Savannah Lions) it is dealt.</summary>
    [Theory]
    [InlineData("Elite Vanguard", 0)]
    [InlineData("Savannah Lions", 2)]
    public async Task Yawgmoth_CombatDamageFromAHuman_IsPrevented(string attackerName, int damage)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { Yawgmoth }),
            new Seat(Battlefield: new[] { attackerName }));
        var yawgmoth = (Creature)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var attacker = (Creature)t.In(t.Bob, ZoneType.Battlefield, attackerName);
        t.BobAttacks.Add((attacker.InstanceId, () => t.Alice.Id));
        t.Blocks.Add((yawgmoth.InstanceId, attacker.InstanceId));
        var damageSeen = -1;
        using var watch = t.Facade.SubscribePrompts(_ =>
        {
            if (t.Facade.ActivePlayerId == t.Bob.Id && t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PostCombatMain)
                damageSeen = yawgmoth.Damage;
        });

        await t.RunAsync(_ => null, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.BobHadATurn.Should().BeTrue();
        attacker.Zone.Should().Be(ZoneType.Graveyard, "Yawgmoth blocked the 2/1 attacker and killed it");
        damageSeen.Should().Be(damage, damage == 0
            ? "protection from Humans: damage from a Human is prevented (CR 702.16e)"
            : "a Cat's combat damage is dealt");
    }

    /// <summary>CR 702.16e, noncombat — in Bob's turn he casts Prey Upon: his
    /// creature fights Alice's Yawgmoth. A Human's fight damage (Elite
    /// Vanguard) is prevented; a Cat's (Savannah Lions) is dealt. Fight damage
    /// is dealt by the fighting creature (CR 701.12a) through the one damage
    /// funnel, so protection's prevention reaches it (#3991).</summary>
    [Theory]
    [InlineData("Elite Vanguard", 0)]
    [InlineData("Savannah Lions", 2)]
    public async Task Yawgmoth_FightDamageFromAHuman_IsPrevented(string fighterName, int damage)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { Yawgmoth }),
            new Seat(Hand: new[] { "Prey Upon" }, Battlefield: new[] { "Forest", fighterName }));
        var yawgmoth = (Creature)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var fighter = t.In(t.Bob, ZoneType.Battlefield, fighterName);
        var prey = t.In(t.Bob, ZoneType.Hand, "Prey Upon");
        t.TargetOrder.Enqueue(fighter.InstanceId);
        t.TargetOrder.Enqueue(yawgmoth.InstanceId);
        var damageSeen = -1;

        GameCommand? Bob(PromptDto p)
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (prey.Zone == ZoneType.Hand) return LiveTable.Cast(prey);
            if (damageSeen < 0) damageSeen = yawgmoth.Damage;
            return null;
        }

        await t.RunAsync(_ => null, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        prey.Zone.Should().Be(ZoneType.Graveyard, "Prey Upon resolved");
        fighter.Zone.Should().Be(ZoneType.Graveyard, "Yawgmoth's 2 fight damage kills the 2/1");
        damageSeen.Should().Be(damage, damage == 0
            ? "protection from Humans: a Human's noncombat damage is prevented (CR 702.16e)"
            : "a Cat's fight damage is dealt");
    }

    /// <summary>
    /// Yawgmoth, line 1, "Protection from Humans" (CR 702.16, DEBT), all four
    /// parts against Humans:
    /// <list type="bullet">
    /// <item>D (damage, 702.16e): <see cref="Yawgmoth_CombatDamageFromAHuman_IsPrevented"/>
    /// and <see cref="Yawgmoth_FightDamageFromAHuman_IsPrevented"/>, real games.</item>
    /// <item>B (blocking, 702.16f): <see cref="Yawgmoth_AHumanCannotBlockIt_ACatCan"/>, real game.</item>
    /// <item>T (targeting, 702.16b): <see cref="Yawgmoth_AHumansAbilityCannotTargetIt"/>, real game.</item>
    /// <item>E (enchanted/equipped, 702.16c-d, 704.5n): asserted here.</item>
    /// </list>
    /// This test runs the D, B and T real games itself, then E, so all four
    /// letters hold for the line to be claimed.
    /// No printed card can produce E: no implemented Aura, Equipment or
    /// Fortification can be a Human. So this test builds a Human-typed
    /// attachment itself: a deck-built Bonesplitter given the Human subtype,
    /// attached to Yawgmoth, next to an ordinary Bonesplitter as the control.
    /// It is asserted through the one protection predicate
    /// (<see cref="Majik.Core.Rules.Protection.IsProtectedFrom"/>) and through
    /// the state-based unattach in a real game. The printed-card case of the
    /// same mechanism (a colour or type quality) is
    /// <see cref="GainingProtectionFromArtifacts_UnattachesEquipment_TheSwordStays"/>.
    /// </summary>
    [Fact]
    [DeckValidation.Validates(Yawgmoth, 1)]
    public async Task Yawgmoth_ProtectionFromHumans_AHumanAttachmentFallsOff_DEBT()
    {
        // D, B and T: the real games, run here too, so the line cannot stay
        // claimed if any one letter breaks.
        await Yawgmoth_CombatDamageFromAHuman_IsPrevented("Elite Vanguard", 0);
        await Yawgmoth_CombatDamageFromAHuman_IsPrevented("Savannah Lions", 2);
        await Yawgmoth_FightDamageFromAHuman_IsPrevented("Elite Vanguard", 0);
        await Yawgmoth_FightDamageFromAHuman_IsPrevented("Savannah Lions", 2);
        await Yawgmoth_AHumanCannotBlockIt_ACatCan();
        await Yawgmoth_AHumansAbilityCannotTargetIt();

        // E:
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { Yawgmoth, "Bonesplitter", "Bonesplitter" }),
            new Seat());
        var yawgmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var splitters = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Bonesplitter").Cast<Permanent>().ToList();
        var human = splitters[0];
        var plain = splitters[1];
        // Not a printed card: no implemented attachment can be a Human. Kindred,
        // because only a creature or kindred object has creature types (CR 205.3d).
        ((Card)human).AddCardType(CardType.Kindred);
        ((Card)human).AddSubtype(CardSubtype.Human);
        human.AttachTo(yawgmoth);
        plain.AttachTo(yawgmoth);

        Majik.Core.Rules.Protection.IsProtectedFrom(yawgmoth, human).Should().BeTrue("the Human-typed Bonesplitter is a Human");
        Majik.Core.Rules.Protection.IsProtectedFrom(yawgmoth, plain).Should().BeFalse("an ordinary Bonesplitter is not a Human");

        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        human.AttachedTo.Should().BeNull("a Human can't equip Yawgmoth: it becomes unattached as a state-based action (CR 702.16d, 704.5n)");
        human.Zone.Should().Be(ZoneType.Battlefield, "an unattached Equipment stays on the battlefield");
        plain.AttachedTo.Should().BeSameAs(yawgmoth, "an ordinary Bonesplitter stays attached");
    }

    // ── Attach (CR 702.16c-d, 704.5n) ───────────────────────────────────
    // An Aura cast in a real game gets no target and is not attached (#3851),
    // so the colour case of 704.5m is proven at the state-based-action level
    // in Majik.Core.Tests (ProtectionAttachmentTests) until #3851 lands.

    /// <summary>CR 702.16d / 704.5n — Alice equips Bonesplitter to Grizzly
    /// Bears and Sword of War and Peace to Savannah Lions, then gives the Bears
    /// protection from artifacts with Apostle's Blessing. Bonesplitter becomes
    /// unattached as a state-based action and stays on the battlefield. The
    /// Sword (colorless) stays on the Lions: its own protection from red and
    /// from white doesn't unattach it.</summary>
    [Fact]
    public async Task GainingProtectionFromArtifacts_UnattachesEquipment_TheSwordStays()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: new[] { "Apostle's Blessing" },
                Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains", "Grizzly Bears", "Savannah Lions", "Bonesplitter", "Sword of War and Peace" }),
            new Seat());
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lions = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Savannah Lions");
        var bonesplitter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Bonesplitter");
        var sword = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Sword of War and Peace");
        var blessing = t.In(t.Alice, ZoneType.Hand, "Apostle's Blessing");
        var step = 0;
        var equippedBeforeBlessing = false;

        GameCommand? Equip(Permanent equipment, Permanent onto, PromptDto p)
        {
            var equip = p.LegalActions?.ActivatableAbilities?.FirstOrDefault(a => a.PermanentInstanceId == equipment.InstanceId);
            if (equip is null) return null;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(onto.InstanceId);
            step++;
            return new ActivateAbilityCommand(equipment.InstanceId, equip.AbilityId);
        }

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: return Equip(bonesplitter, bears, p);
                case 1: return Equip(sword, lions, p);
                case 2:
                    equippedBeforeBlessing = ReferenceEquals(bonesplitter.AttachedTo, bears) && ReferenceEquals(sword.AttachedTo, lions);
                    t.PreferTargets.Clear();
                    t.PreferTargets.Add(bears.InstanceId);
                    step++;
                    return LiveTable.Cast(blessing);
                default: return null;
            }
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        equippedBeforeBlessing.Should().BeTrue("Bonesplitter equipped the Bears and the Sword the Lions");
        blessing.Zone.Should().Be(ZoneType.Graveyard, "Apostle's Blessing resolved");
        bonesplitter.Zone.Should().Be(ZoneType.Battlefield);
        bonesplitter.AttachedTo.Should().BeNull("protection from artifacts makes the Equipment's attachment illegal (CR 702.16d, 704.5n)");
        sword.AttachedTo.Should().BeSameAs(lions, "the Sword is colorless: its own protection from red and white doesn't unattach it");
    }

    // ── Combat damage against protection: trample, lifelink, deathtouch, infect ──

    /// <summary>CR 702.19c / 702.16e — Rampaging Baloths (6/6 green trample)
    /// is blocked by Mirran Crusader (2/2, protection from green). Lethal
    /// damage (2) is assigned to the Crusader regardless of its protection and
    /// is prevented; the other 4 trample over to Bob.</summary>
    [Fact]
    public async Task Trample_OverABlockerWithProtection_AssignsLethal_WhichIsPrevented()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Rampaging Baloths" }),
            new Seat(Battlefield: new[] { "Mirran Crusader" }));
        var baloths = t.In(t.Alice, ZoneType.Battlefield, "Rampaging Baloths");
        var crusader = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Mirran Crusader");
        t.Attack.Add(baloths.InstanceId);
        t.Blocks.Add((crusader.InstanceId, baloths.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        crusader.Zone.Should().Be(ZoneType.Battlefield);
        crusader.Damage.Should().Be(0, "the damage assigned to the Crusader is prevented (CR 702.16e)");
        t.Bob.LifeTotal.Should().Be(16, "lethal damage (2) is assigned to the blocker regardless of protection; 4 tramples over (CR 702.19c)");
    }

    /// <summary>CR 702.15b / 702.2b / 615 — Vampire Nighthawk (black, flying,
    /// lifelink, deathtouch) attacks and Akroma, Angel of Wrath (flying,
    /// protection from black) blocks. The Nighthawk's damage is prevented:
    /// Alice gains no life and deathtouch does not destroy Akroma.</summary>
    [Fact]
    public async Task Lifelink_AndDeathtouch_DoNothing_WithPreventedDamage()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Vampire Nighthawk" }),
            new Seat(Battlefield: new[] { "Akroma, Angel of Wrath" }));
        var nighthawk = t.In(t.Alice, ZoneType.Battlefield, "Vampire Nighthawk");
        var akroma = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Akroma, Angel of Wrath");
        t.Attack.Add(nighthawk.InstanceId);
        t.Blocks.Add((akroma.InstanceId, nighthawk.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        nighthawk.Zone.Should().Be(ZoneType.Graveyard, "Akroma blocked and killed the Nighthawk");
        akroma.Zone.Should().Be(ZoneType.Battlefield, "deathtouch needs damage dealt; it was prevented");
        akroma.Damage.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(20, "lifelink gains life only for damage dealt (CR 702.15b)");
    }

    /// <summary>CR 702.90b / 702.16e — Glistener Elf (green, infect) attacks
    /// and Mirran Crusader (protection from green) blocks. The damage is
    /// prevented, so no -1/-1 counter is put on the Crusader.</summary>
    [Fact]
    public async Task Infect_DoesNothing_WithPreventedDamage()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Glistener Elf" }),
            new Seat(Battlefield: new[] { "Mirran Crusader" }));
        var elf = t.In(t.Alice, ZoneType.Battlefield, "Glistener Elf");
        var crusader = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Mirran Crusader");
        t.Attack.Add(elf.InstanceId);
        t.Blocks.Add((crusader.InstanceId, elf.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        crusader.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0, "infect puts counters only for damage dealt (CR 702.90b)");
        crusader.Zone.Should().Be(ZoneType.Battlefield);
    }
}
