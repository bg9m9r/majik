using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4363 — every "sacrifice a creature" chooser offers a land that is a creature
/// right now (CR 205.1b, 613.1d): one animated by earthbend (CR 701.59a) and
/// Dryad Arbor (a printed Land Creature). One test per mechanism, each through
/// the facade in a real game: a planeswalker's reflexive "you may sacrifice"
/// (Grist), a triggered "you may sacrifice" (Cabal Therapist), an edict an
/// opponent answers (Diabolic Edict, Tribute to Hunger) and an additional cost
/// (Bone Shards, Spark Harvest). A land that is not animated is never offered.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SacrificeCreatureLandsInAGameTests
{
    private const string Grist = "Grist, the Hunger Tide";
    private const string Cub = "Badgermole Cub";
    private const string Mortuary = "Underground Mortuary";

    private static Permanent? Alive(Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == name);

    private static ActivateLoyaltyAbilityCommand Loyalty(Permanent pw, int index) =>
        new(pw.InstanceId, pw.EffectiveAbilities.OfType<LoyaltyAbility>().ElementAt(index).Id);

    /// <summary>The permanents offered (by name) at every prompt about sacrificing.</summary>
    private static List<string[]> SacrificePrompts(LiveTable t, Guid playerId)
    {
        lock (t.Prompts)
            return t.Prompts
                .Where(p => p.PlayerId == playerId && p.ExpectedKinds.Contains(nameof(ChoiceCommand))
                            && (p.Label ?? "").Contains("sacrifice", StringComparison.OrdinalIgnoreCase))
                .Select(p => (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.Name)
                    .Concat((p.ChoiceOptions ?? Array.Empty<ChoiceOptionDto>()).Select(o => o.Label))
                    .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray())
                .Where(offered => offered.Length > 0)
                .ToList();
    }

    // ── A planeswalker's reflexive "you may sacrifice a creature" ───────

    [Fact]
    public async Task Grist_MinusTwo_OffersDryadArbor_AndSacrificingItDestroysTheTarget()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Grist, "Dryad Arbor"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var arbor = t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.PreferTargets.Add(arbor.InstanceId);
        t.TargetOrder.Enqueue(guide.InstanceId);
        var step = 0;

        await t.RunAsync(p => t.AliceTurn && t.IsMain && t.StackCount == 0 && step++ == 0 ? Loyalty(grist, 1) : null);

        t.Problems.Should().BeEmpty();
        SacrificePrompts(t, t.Alice.Id).Should().ContainSingle().Which.Should().Equal("Dryad Arbor");
        arbor.Zone.Should().Be(ZoneType.Graveyard, "Dryad Arbor, a creature, was sacrificed (CR 701.21a)");
        guide.Zone.Should().Be(ZoneType.Graveyard, "the reflexive trigger destroyed the chosen target");
    }

    [Fact]
    public async Task Grist_MinusTwo_NeverOffersALandThatIsNotAnimated()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Grist, "Young Wolf", "Forest", Mortuary]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.PreferTargets.Add(wolf.InstanceId);
        t.TargetOrder.Enqueue(guide.InstanceId);
        var step = 0;

        await t.RunAsync(p => t.AliceTurn && t.IsMain && t.StackCount == 0 && step++ == 0 ? Loyalty(grist, 1) : null);

        t.Problems.Should().BeEmpty();
        SacrificePrompts(t, t.Alice.Id).Should().ContainSingle().Which.Should().Equal("Young Wolf");
        Alive(t.Alice, "Forest").Should().NotBeNull();
        Alive(t.Alice, Mortuary).Should().NotBeNull();
    }

    // ── A triggered "you may sacrifice a creature" ──────────────────────

    [Fact]
    public async Task CabalTherapist_FirstMain_OffersDryadArbor()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Cabal Therapist", "Dryad Arbor"]),
            new Seat(Hand: ["Lightning Bolt"]));
        var arbor = t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        t.PreferTargets.Add(arbor.InstanceId);

        await t.RunAsync(p => null);

        t.Problems.Should().BeEmpty();
        SacrificePrompts(t, t.Alice.Id).Should().Contain(offered => offered.Contains("Dryad Arbor") && offered.Contains("Cabal Therapist"));
        arbor.Zone.Should().Be(ZoneType.Graveyard, "the Arbor was the creature sacrificed");
    }

    // ── An edict the opponent answers, with an earthbent land ───────────

    /// <summary>Bob earthbends a land on his turn; Alice answers at instant speed.</summary>
    private async Task EdictAgainstAnEarthbentLand(string edict)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [edict], Battlefield: ["Swamp", "Swamp", "Swamp"]),
            new Seat(Hand: [Cub], Battlefield: [Mortuary, "Forest", "Forest"]));
        var spell = t.In(t.Alice, ZoneType.Hand, edict);
        var cub = t.In(t.Bob, ZoneType.Hand, Cub);
        var land = (Permanent)t.In(t.Bob, ZoneType.Battlefield, Mortuary);
        t.PreferTargets.Add(land.InstanceId);
        var castCub = false;
        var cast = false;

        await t.RunAsync(maxTurns: 2,
            alice: p => !t.AliceTurn && t.IsMain && t.StackCount == 0 && land.IsEffectivelyCreature() && !cast && (cast = true)
                ? LiveTable.Cast(spell) : null,
            bob: p => !t.AliceTurn && t.IsMain && t.StackCount == 0 && !castCub && (castCub = true) ? LiveTable.Cast(cub) : null);

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue("the edict was cast once the land was a creature");
        SacrificePrompts(t, t.Bob.Id).Should().ContainSingle().Which.Should().Equal(Cub, Mortuary);
        land.IsEffectivelyCreature().Should().BeFalse("the earthbent land was sacrificed and came back as a plain land (CR 701.59a)");
        land.Zone.Should().Be(ZoneType.Battlefield);
        land.IsTapped.Should().BeTrue("earthbend returns it tapped");
        Alive(t.Bob, Cub).Should().NotBeNull("Bob chose the land, not the Cub");
    }

    [Fact]
    public Task DiabolicEdict_OffersTheEarthbentLand() => EdictAgainstAnEarthbentLand("Diabolic Edict");

    [Fact]
    public Task TributeToHunger_OffersTheEarthbentLand() => EdictAgainstAnEarthbentLand("Tribute to Hunger");

    // ── An additional cost ───────────────────────────────────────────────

    private async Task CostSacrificesAnEarthbentLand(string spellName)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Cub, spellName], Battlefield: [Mortuary, "Forest", "Forest", "Swamp", "Swamp", "Swamp", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var cub = t.In(t.Alice, ZoneType.Hand, Cub);
        var spell = t.In(t.Alice, ZoneType.Hand, spellName);
        var land = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Mortuary);
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.PreferTargets.Add(land.InstanceId);
        // The cost's own choice picks "sacrifice a creature" (the first option), then the land.
        t.ChoiceAnswer = p => p.ChoiceOptions is { } o && o.Any(x => x.Label.Contains("sacrifice a creature", StringComparison.OrdinalIgnoreCase))
            ? new ChoiceCommand(p.ChoiceView!.Kind, new[] { o.First(x => x.Label.Contains("sacrifice a creature", StringComparison.OrdinalIgnoreCase)).Id })
            : null;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step = 1; return LiveTable.Cast(cub);
                case 1:
                    if (!land.IsEffectivelyCreature()) return null;
                    step = 2;
                    t.TargetOrder.Enqueue(guide.InstanceId);
                    return LiveTable.Cast(spell);
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        SacrificePrompts(t, t.Alice.Id).Should().Contain(offered => offered.Contains(Mortuary) && offered.Contains(Cub));
        land.IsEffectivelyCreature().Should().BeFalse("the animated land was sacrificed as the cost and returned as a plain land");
        land.IsTapped.Should().BeTrue();
        guide.Zone.Should().Be(ZoneType.Graveyard, $"{spellName} resolved");
    }

    [Fact]
    public Task BoneShards_CostOffersTheEarthbentLand() => CostSacrificesAnEarthbentLand("Bone Shards");

    [Fact]
    public Task SparkHarvest_CostOffersTheEarthbentLand() => CostSacrificesAnEarthbentLand("Spark Harvest");
}
