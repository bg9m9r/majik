using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4182 / #4056 — a permanent is a creature when its CURRENT types, through
/// the layers, include creature (CR 205.1b, 613.1d), not when its C# object
/// is a <see cref="Creature"/>. A land animated until end of turn is a
/// creature: "target creature" offers it, damage kills it. A Vehicle is an
/// artifact and not a creature until it is crewed (CR 301.7b): nothing
/// targets it as a creature, and it cannot block. Real games, cards built by
/// the dispatcher.
/// </summary>
public sealed class CreaturesByCurrentTypesInAGameTests
{
    private static string[] Lands(string name, int n) => Enumerable.Repeat(name, n).ToArray();

    private static IEnumerable<Guid> TargetCandidates(LiveTable t) =>
        t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            .SelectMany(p => p.Candidates ?? []).Select(c => c.InstanceId);

    private static ActivateAbilityCommand Animate(Permanent land) =>
        new(land.InstanceId, land.Abilities.OfType<ActivatedAbility>().First().Id);

    [Fact]
    public async Task AnimatedMutavault_IsOfferedToGiantGrowth_AndBecomesAFiveFive()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Giant Growth"], Battlefield: ["Mutavault", .. Lands("Forest", 3)]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var growth = t.In(t.Alice, ZoneType.Hand, "Giant Growth");
        int? power = null, toughness = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return Animate(vault);
                case 1: step++; t.PreferTargets.Add(vault.InstanceId); return LiveTable.Cast(growth);
                case 2: step++; power = vault.GetEffectivePower(); toughness = vault.GetEffectiveToughness(); return null;
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        TargetCandidates(t).Should().Contain(vault.InstanceId, "an animated Mutavault is a creature (CR 613.1d)");
        power.Should().Be(5, "2/2, then +3/+3");
        toughness.Should().Be(5);
    }

    [Fact]
    public async Task LightningBolt_KillsAnAnimatedMutavault()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mutavault", .. Lands("Mountain", 2)]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return Animate(vault);
                case 1: step++; t.PreferTargets.Add(vault.InstanceId); return LiveTable.Cast(bolt);
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        TargetCandidates(t).Should().Contain(vault.InstanceId, "Lightning Bolt's \"any target\" includes a creature");
        vault.Zone.Should().Be(ZoneType.Graveyard, "3 damage to a 2/2 is lethal (CR 704.5g)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    // CR 514.2 — damage marked on an animated land is removed at cleanup.
    [Fact]
    public async Task AnimatedMutavault_DamageWearsOffAtCleanup()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Gut Shot"], Battlefield: ["Mutavault", .. Lands("Mountain", 2)]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var shot = t.In(t.Alice, ZoneType.Hand, "Gut Shot");
        int? damaged = null, nextTurn = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return Animate(vault);
                case 1: step++; t.PreferTargets.Add(vault.InstanceId); return LiveTable.Cast(shot);
                case 2: step++; damaged = vault.MarkedDamage; return null;
                case 3 when t.BobHadATurn: step++; nextTurn = vault.MarkedDamage; return null;
                default: return null;
            }
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        damaged.Should().Be(1, "Gut Shot deals 1 damage to the animated 2/2");
        vault.Zone.Should().Be(ZoneType.Battlefield);
        nextTurn.Should().Be(0, "damage wears off in the cleanup step (CR 514.2)");
    }

    [Fact(Skip = "#4182 needs #4177: on main, Mutable Explorer's Mutavault token cannot animate (#4078). Un-skip when #4177 lands.")]
    public async Task MutableExplorersAnimatedToken_TakesGiantGrowth()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mutable Explorer", "Giant Growth"], Battlefield: Lands("Forest", 5)), new Seat());
        var explorer = t.In(t.Alice, ZoneType.Hand, "Mutable Explorer");
        var growth = t.In(t.Alice, ZoneType.Hand, "Giant Growth");
        Permanent? token = null;
        int? power = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return LiveTable.Cast(explorer);
                case 1:
                    token = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.IsToken && c.Name == "Mutavault");
                    if (token is null) { step = 9; return null; }
                    step++;
                    return Animate(token);
                case 2: step++; t.PreferTargets.Add(token!.InstanceId); return LiveTable.Cast(growth);
                case 3: step++; power = token!.GetEffectivePower(); return null;
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull();
        TargetCandidates(t).Should().Contain(token!.InstanceId);
        power.Should().Be(5);
    }

    // Removal through the card-definition runtime ("return target creature to
    // its owner's hand", Man-o'-War's JSON trigger) on an animated Colonnade.
    [Fact]
    public async Task ManOWar_BouncesAnAnimatedCelestialColonnade()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Man-o'-War"], Battlefield: ["Celestial Colonnade", .. Lands("Plains", 4), .. Lands("Island", 4)]), new Seat());
        var colonnade = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Celestial Colonnade");
        var jelly = t.In(t.Alice, ZoneType.Hand, "Man-o'-War");
        var step = 0;
        bool? creature = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return Animate(colonnade);
                case 1: step++; creature = colonnade.IsEffectivelyCreature(); t.PreferTargets.Add(colonnade.InstanceId); return LiveTable.Cast(jelly);
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        creature.Should().BeTrue("{3}{W}{U}: a 4/4 Elemental creature until end of turn");
        TargetCandidates(t).Should().Contain(colonnade.InstanceId);
        colonnade.Zone.Should().Be(ZoneType.Hand);
    }
    // #4056 — the reverse: an uncrewed Vehicle is an artifact, not a creature.
    [Theory]
    [InlineData("Smuggler's Copter")]
    [InlineData("Reckoner Bankbuster")]
    [InlineData("Heart of Kiran")]
    public async Task UncrewedVehicle_IsNotACreatureTarget(string vehicle)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: [vehicle, "Mountain"]), new Seat());
        var v = (Permanent)t.In(t.Alice, ZoneType.Battlefield, vehicle);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var step = 0;
        bool? creature = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step++ != 0) return null;
            creature = v.IsEffectivelyCreature();
            t.PreferTargets.Add(v.InstanceId);
            return LiveTable.Cast(bolt);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        creature.Should().BeFalse("a Vehicle is not a creature until crewed (CR 301.7b)");
        TargetCandidates(t).Should().NotContain(v.InstanceId);
        v.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData("Smuggler's Copter")]
    [InlineData("Reckoner Bankbuster")]
    [InlineData("Heart of Kiran")]
    public async Task UncrewedVehicle_IsNotOfferedAsABlocker(string vehicle)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears"]), new Seat(Battlefield: [vehicle]));
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var v = t.In(t.Bob, ZoneType.Battlefield, vehicle);
        t.Attack.Add(bears.InstanceId);
        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var blockPrompt = t.Prompts.FirstOrDefault(p => p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        (blockPrompt?.EligibleBlockerIds ?? []).Should().NotContain(v.InstanceId, "an uncrewed Vehicle is not a creature (CR 301.7b)");
        t.Bob.LifeTotal.Should().Be(18);
    }
}
