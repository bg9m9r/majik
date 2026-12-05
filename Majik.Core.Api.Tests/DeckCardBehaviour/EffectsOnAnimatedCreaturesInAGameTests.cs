using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4352: a land animated into a creature (earthbend, a manland's own ability)
/// is a creature (CR 205.1b, 613.1d layer 4), so an effect that acts on "target
/// creature" or on "creatures you control" acts on it: a pump (layer 7c, CR
/// 613.4c), a keyword grant (layer 6, CR 613.1f), a fight (CR 701.12) and
/// Agatha's Soul Cauldron's grant of the exiled creature cards' activated
/// abilities (layer 6). Each is proved in a real game with two animation
/// sources: Badgermole Cub's earthbend and Mutavault.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EffectsOnAnimatedCreaturesInAGameTests
{
    public static TheoryData<string> Sources => new() { "earthbend", "mutavault" };

    private const string EarthbendLand = "Underground Mortuary";

    private static readonly string[] Mana = ["Forest", "Forest", "Forest", "Mountain", "Mountain", "Wastes", "Wastes"];

    /// <summary>The table, the land to animate, and the command that animates it.</summary>
    private sealed record Setup(LiveTable T, Permanent Land, Func<GameCommand> Animate, int AnimatedPower);

    private static Setup Build(string source, string[]? hand = null, string[]? battlefield = null,
        string[]? bobBattlefield = null, string[]? bobGraveyard = null)
    {
        hand ??= [];
        battlefield ??= [];
        if (source == "earthbend")
        {
            var t = LiveTable.Create(
                new Seat(Hand: ["Badgermole Cub", .. hand], Battlefield: [EarthbendLand, .. battlefield, .. Mana]),
                new Seat(Battlefield: bobBattlefield, Graveyard: bobGraveyard));
            var land = (Permanent)t.In(t.Alice, ZoneType.Battlefield, EarthbendLand);
            var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
            t.PreferTargets.Add(land.InstanceId);
            // CR 701.59a — earthbend 1: a 0/0 creature with haste and a +1/+1 counter.
            return new Setup(t, land, () => LiveTable.Cast(cub), 1);
        }
        else
        {
            var t = LiveTable.Create(
                new Seat(Hand: hand, Battlefield: ["Mutavault", .. battlefield, .. Mana]),
                new Seat(Battlefield: bobBattlefield, Graveyard: bobGraveyard));
            var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
            var animate = vault.Abilities.OfType<ActivatedAbility>().First(a => a.TargetRequests.Count == 0
                && a.Effects.Any(e => (e.Description ?? "").Contains("creature", StringComparison.OrdinalIgnoreCase)));
            t.PreferTargets.Add(vault.InstanceId);
            // Mutavault: "{1}: becomes a 2/2 creature with all creature types until end of turn."
            return new Setup(t, vault, () => new ActivateAbilityCommand(vault.InstanceId, animate.Id), 2);
        }
    }

    /// <summary>Alice animates the land, then sends each command once the land
    /// is a creature and the stack is empty, in her first main phase.</summary>
    private static async Task<int> Play(Setup s, params Func<GameCommand?>[] then)
    {
        var step = 0;
        await s.T.RunAsync(p =>
        {
            if (!s.T.AliceTurn || !s.T.IsMain || s.T.StackCount > 0) return null;
            if (step == 0) { step = 1; return s.Animate(); }
            if (step >= 1 && step - 1 < then.Length && s.Land.IsEffectivelyCreature())
            {
                var cmd = then[step - 1]();
                step++;
                return cmd;
            }
            return null;
        }, maxTurns: 1);
        return step - 1;
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task GiantGrowth_PumpsTheAnimatedLand(string source)
    {
        var s = Build(source, hand: ["Giant Growth"]);
        var growth = s.T.In(s.T.Alice, ZoneType.Hand, "Giant Growth");
        int? power = null, toughness = null;
        s.T.Facade.EventBus.Subscribe<StackObjectResolvedEvent>(_ =>
        {
            if (growth.Zone == ZoneType.Graveyard && power is null)
            {
                power = s.Land.GetEffectivePower();
                toughness = s.Land.GetEffectiveToughness();
            }
        });

        var sent = await Play(s, () => LiveTable.Cast(growth));

        foreach (var pr in s.T.Prompts.Where(x => x.ExpectedKinds.Contains("ChooseTargetsCommand"))) Console.WriteLine("DBG prompt " + pr.Label + " : " + string.Join(",", (pr.Candidates ?? []).Select(c => c.Name)));
        Console.WriteLine("DBG land " + s.Land.GetEffectivePower());
        s.T.Problems.Should().BeEmpty();
        sent.Should().Be(1);
        growth.Zone.Should().Be(ZoneType.Graveyard, "Giant Growth resolved");
        power.Should().Be(s.AnimatedPower + 3, "Giant Growth gives the animated land +3/+3 (CR 613.4c)");
        toughness.Should().Be(s.AnimatedPower + 3);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task LegionLeadership_DoublesTheAnimatedLandsPower_AndGivesItFirstStrike(string source)
    {
        var s = Build(source, hand: ["Legion Leadership"]);
        var spell = s.T.In(s.T.Alice, ZoneType.Hand, "Legion Leadership");
        int? power = null;
        bool? firstStrike = null;
        s.T.Facade.EventBus.Subscribe<StackObjectResolvedEvent>(_ =>
        {
            if (spell.Zone == ZoneType.Graveyard && power is null)
            {
                power = s.Land.GetEffectivePower();
                firstStrike = CombatAbilities.HasFirstStrike(s.Land);
            }
        });

        var sent = await Play(s, () => LiveTable.Cast(spell));

        s.T.Problems.Should().BeEmpty();
        sent.Should().Be(1);
        power.Should().Be(s.AnimatedPower * 2, "\"double target creature's power\" (CR 701.10)");
        firstStrike.Should().BeTrue("the animated land gains first strike until end of turn (CR 613.1f)");
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task PreyUpon_TheAnimatedLandFights(string source)
    {
        var s = Build(source, hand: ["Prey Upon"], bobBattlefield: ["Hill Giant"]);
        var spell = s.T.In(s.T.Alice, ZoneType.Hand, "Prey Upon");
        var giant = s.T.In(s.T.Bob, ZoneType.Battlefield, "Hill Giant");
        var dealt = new List<(ICard? From, ICard? To, int Amount)>();
        s.T.Facade.EventBus.Subscribe<DamageDealtEvent>(e => { lock (dealt) dealt.Add((e.SourceCard, e.TargetCard, e.Amount)); });

        var sent = await Play(s, () => LiveTable.Cast(spell));

        s.T.Problems.Should().BeEmpty();
        sent.Should().Be(1);
        dealt.Should().Contain((s.Land, giant, s.AnimatedPower), "the animated land deals damage equal to its power (CR 701.12a)");
        dealt.Should().Contain((giant, s.Land, 3), "and is dealt damage by the creature it fights");
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task AgathasSoulCauldron_TheAnimatedLandWithACounter_GainsAndUsesTheExiledCreaturesAbility(string source)
    {
        var s = Build(source, battlefield: ["Agatha's Soul Cauldron"], bobGraveyard: ["Walking Ballista"]);
        var cauldron = s.T.In(s.T.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var ballista = s.T.In(s.T.Bob, ZoneType.Graveyard, "Walking Ballista");
        // The Cauldron's {T} exiles Walking Ballista; its reflexive counter goes on
        // the land (PreferTargets); the granted ping then targets Bob.
        s.T.TargetOrder.Enqueue(ballista.InstanceId);
        s.T.TargetOrder.Enqueue(s.T.Bob.Id);
        var countersBefore = 0;
        ActivatedAbility? ping = null;

        var sent = await Play(s,
            () => new ActivateAbilityCommand(cauldron.InstanceId,
                ((Permanent)cauldron).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility).Id),
            () =>
            {
                // CR 613.1f — "creatures you control with +1/+1 counters on them have
                // all activated abilities of all creature cards exiled with" it.
                ping = s.Land.EffectiveAbilities.OfType<ActivatedAbility>()
                    .FirstOrDefault(a => a is not IManaAbility && a.TargetRequests.Count > 0);
                countersBefore = s.Land.Counters.Count(CounterType.PlusOnePlusOne);
                return ping is null ? null : new ActivateAbilityCommand(s.Land.InstanceId, ping.Id);
            });

        s.T.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(ZoneType.Exile);
        ping.Should().NotBeNull("the animated land has a +1/+1 counter, so it has Walking Ballista's activated abilities");
        sent.Should().Be(2);
        s.Land.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(countersBefore - 1, "the cost removed a counter from the land");
        s.T.Bob.LifeTotal.Should().Be(19, "the land dealt 1 damage to Bob with Walking Ballista's ability");
    }
}
