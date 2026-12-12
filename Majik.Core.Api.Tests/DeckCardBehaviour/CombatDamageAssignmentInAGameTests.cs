using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Definitions;
using Majik.TestSupport;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4125 � combat damage in real games (CR 510.1, 510.2). A blocked creature
/// assigns all its combat damage among the creatures blocking it: a lone
/// blocker gets all of it, not just lethal damage. All combat damage in a
/// step is assigned first and dealt at once, so a blocker's damage is its
/// power before any combat damage of the step (wither counters it is dealt do
/// not lower it). Alice attacks in her turn; Bob blocks.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CombatDamageAssignmentInAGameTests
{
    private sealed record Seen(string Source, string Target, int Amount);

    private static async Task<(LiveTable T, List<Seen> Damage)> Fight(string[] attackers, string[] blockers, Func<LiveTable, IEnumerable<(Guid Blocker, Guid Attacker)>> blocks,
        Action<LiveTable>? setUp = null, Func<LiveTable, Func<PromptDto, GameCommand?>>? alice = null, string[]? aliceHand = null, string[]? aliceLands = null)
    {
        var t = LiveTable.Create(new Seat(Hand: aliceHand ?? Array.Empty<string>(), Battlefield: attackers.Concat(aliceLands ?? Array.Empty<string>()).ToArray()), new Seat(Battlefield: blockers));
        foreach (var name in attackers.Distinct())
            foreach (var c in t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == name))
                t.Attack.Add(c.InstanceId);
        t.Blocks.AddRange(blocks(t));
        var seen = new List<Seen>();
        t.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
        {
            lock (seen) seen.Add(new Seen(e.SourceCard?.Name ?? "?", e.TargetCard?.Name ?? e.TargetPlayer?.Name ?? "?", e.Amount));
        });

        setUp?.Invoke(t);
        await t.RunAsync(alice?.Invoke(t) ?? (_ => null), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        lock (seen) return (t, seen.ToList());
    }

    private static Func<LiveTable, IEnumerable<(Guid, Guid)>> OneBlock(string blocker, string attacker) =>
        t => new[] { (t.In(t.Bob, ZoneType.Battlefield, blocker).InstanceId, t.In(t.Alice, ZoneType.Battlefield, attacker).InstanceId) };

    /// <summary>A lone blocker is assigned all the attacker's damage (CR
    /// 510.1c): Goblin Guide and Kor Firewalker (Burn) deal 2 to a Memnite,
    /// Plague Engineer (Yawgmoth; deathtouch, for which 1 is lethal) deals 2
    /// to Grizzly Bears.</summary>
    [Theory]
    [InlineData("Goblin Guide", "Memnite", 2)]
    [InlineData("Kor Firewalker", "Memnite", 2)]
    [InlineData("Plague Engineer", "Grizzly Bears", 2)]
    [InlineData("Orcish Bowmasters", "Memnite", 1)]
    public async Task ALoneBlocker_IsAssignedAllTheAttackersDamage(string attacker, string blocker, int damage)
    {
        var (t, seen) = await Fight(new[] { attacker }, new[] { blocker }, OneBlock(blocker, attacker));

        seen.Where(s => s.Source == attacker).Should().ContainSingle()
            .Which.Should().Be(new Seen(attacker, blocker, damage), $"{attacker} assigns all its damage to its lone blocker (CR 510.1c)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>A lifelinker blocked by a smaller creature gains its full
    /// power: Vampire Nighthawk (2/3, deathtouch, lifelink) blocked by a
    /// Ornithopter (0/2, flying) deals 2 and Alice gains 2 (CR 702.15b).</summary>
    [Fact]
    public async Task ALifelinker_GainsAllItsDamage_OnALoneBlocker()
    {
        var (t, seen) = await Fight(new[] { "Vampire Nighthawk" }, new[] { "Ornithopter" }, OneBlock("Ornithopter", "Vampire Nighthawk"));

        seen.Should().Contain(new Seen("Vampire Nighthawk", "Ornithopter", 2));
        t.Alice.LifeTotal.Should().Be(22, "lifelink gains the 2 damage Vampire Nighthawk dealt");
    }

    /// <summary>All combat damage in a step is dealt at once (CR 510.2).
    /// Boggart Ram-Gang (3/3, wither) blocked by Kitchen Finks (3/2): Finks
    /// gets three -1/-1 counters and deals 3, its power before the damage;
    /// Ram-Gang dies. Finks had -1/-1 counters, so persist does not return it.</summary>
    [Fact]
    public async Task CombatDamage_IsDealtSimultaneously_WitherDoesNotShrinkTheBlockersDamage()
    {
        var (t, seen) = await Fight(new[] { "Boggart Ram-Gang" }, new[] { "Kitchen Finks" }, OneBlock("Kitchen Finks", "Boggart Ram-Gang"));
        var ramGang = t.Alice.Zones.Graveyard.GetCards().Concat(t.Alice.Zones.Battlefield.GetCards()).Single(c => c.Name == "Boggart Ram-Gang");

        seen.Should().BeEquivalentTo(new[]
        {
            new Seen("Boggart Ram-Gang", "Kitchen Finks", 3),
            new Seen("Kitchen Finks", "Boggart Ram-Gang", 3),
        }, "each deals all its damage, its power as the step began");
        ramGang.Zone.Should().Be(ZoneType.Graveyard, "Kitchen Finks dealt it 3");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Kitchen Finks", "three -1/-1 counters on a 3/2");
    }

    [Theory]
    [InlineData(false, 0, 1)]
    [InlineData(false, 1, 0)]
    [InlineData(true, 0, 0)]
    public async Task Trample_CreditsMarkedAndSimultaneouslyAssignedDamage_CR702_19b(
        bool otherHasDeathtouch, int marked, int tramplerToBlocker)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Craw Wurm", "Grizzly Bears"]),
            new Seat(Battlefield: ["Knight of Sorrows"]));
        var wurm = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Craw Wurm");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var guard = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Knight of Sorrows");
        using (table.Alice.Game!.EnterScope())
        {
            EffectDef.GrantKeywords.GrantTo(wurm, "trample");

            if (otherHasDeathtouch) EffectDef.GrantKeywords.GrantTo(bears, "deathtouch");

            guard.MarkDamage(marked);
        }

        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(wurm.InstanceId, table.Bob.Id),
            new(bears.InstanceId, table.Bob.Id),
        ]) : null;
        table.Blocks.Add((guard.InstanceId, wurm.InstanceId));
        // #5571: arrange the Knight's additional block after the declaration.
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ => LiveAttack.Block(guard, bears));

        var asked = new List<PromptDto>();
        table.DivisionAnswer = p => p.DamageDivisionView is { SourceCardName: "Craw Wurm" }
            ? Divide(asked, ("Knight of Sorrows", tramplerToBlocker), ("Bob", 6 - tramplerToBlocker))(p)
            : null;
        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        var prompt = asked.Should().ContainSingle().Which;
        prompt.PlayerId.Should().Be(table.Alice.Id);
        var view = prompt.DamageDivisionView!;
        view.Targets.Single(t => t.TargetId == guard.InstanceId).LethalDamage.Should().Be(tramplerToBlocker);
        view.Targets.Single(t => t.TargetId == table.Bob.Id).SuggestedAmount
            .Should().Be(6 - tramplerToBlocker);
        table.Bob.LifeTotal.Should().Be(14 + tramplerToBlocker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoTramplers_TheWholeAssignmentDeterminesWhetherTheDamageSpills(bool assignsLethal)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Craw Wurm", "Grizzly Bears"]),
            new Seat(Battlefield: ["Knight of Sorrows"]));
        var wurm = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Craw Wurm");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var guard = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Knight of Sorrows");
        using (table.Alice.Game!.EnterScope())
        {
            EffectDef.GrantKeywords.GrantTo(wurm, "trample");
            EffectDef.GrantKeywords.GrantTo(bears, "trample");
        }
        table.Attack.Add(wurm.InstanceId);
        table.Attack.Add(bears.InstanceId);
        table.Blocks.Add((guard.InstanceId, wurm.InstanceId));
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ => LiveAttack.Block(guard, bears));

        var asked = new List<PromptDto>();
        table.DivisionAnswer = p => p.DamageDivisionView?.SourceCardName switch
        {
            _ when p.DamageDivisionView is { } review && p.Label?.Contains("Confirm or correct") == true =>
                Divide(asked, review.Targets.Select(t => (t.Name, t.SuggestedAmount!.Value)).ToArray())(p),
            "Craw Wurm" => Divide(asked, ("Knight of Sorrows", 2), ("Bob", 4))(p),
            "Grizzly Bears" => Divide(asked, ("Knight of Sorrows", assignsLethal ? 1 : 0), ("Bob", assignsLethal ? 1 : 2))(p),
            _ => null,
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        if (assignsLethal)
        {
            asked.Should().HaveCount(2);
            table.Bob.LifeTotal.Should().Be(15);
        }
        else
        {
            asked.Count.Should().BeGreaterThan(2, "the two choices leave the blocker short of lethal");
            table.Bob.LifeTotal.Should().BeGreaterThan(14, "the proposed six excess damage cannot be dealt");
        }
    }


    [Fact]
    public async Task AConditionalTrampleDivision_IsReaskedIfAnotherSourceDoesNotSupplyLethal()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Craw Wurm", "Grizzly Bears"]),
            new Seat(Battlefield: ["Knight of Sorrows", "Memnite"]));
        var wurm = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Craw Wurm");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var knight = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Knight of Sorrows");
        var memnite = table.In(table.Bob, ZoneType.Battlefield, "Memnite");
        using (table.Alice.Game!.EnterScope())
        {
            EffectDef.GrantKeywords.GrantTo(wurm, "trample");
        }
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(wurm.InstanceId, table.Bob.Id),
            new(bears.InstanceId, table.Bob.Id),
        ]) : null;
        table.Blocks.Add((knight.InstanceId, wurm.InstanceId));
        table.Blocks.Add((memnite.InstanceId, bears.InstanceId));
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ => LiveAttack.Block(knight, bears));
        var wurmPrompts = new List<PromptDto>();
        var bearsPrompts = new List<PromptDto>();
        table.DivisionAnswer = p => p.DamageDivisionView?.SourceCardName switch
        {
            "Craw Wurm" when wurmPrompts.Count == 0
                => Divide(wurmPrompts, ("Knight of Sorrows", 1), ("Bob", 5))(p),
            "Craw Wurm" => Divide(wurmPrompts, ("Knight of Sorrows", 3), ("Bob", 3))(p),
            "Grizzly Bears" => Divide(bearsPrompts, ("Memnite", 2))(p),
            _ => null,
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        bearsPrompts.Should().HaveCount(2, "CR 510.1e reopens the player's entire assignment");
        wurmPrompts.Should().HaveCount(2);
        wurmPrompts[1].Label.Should().Contain("short of lethal damage");
        bearsPrompts[1].Label.Should().Contain("Revise");
        table.Bob.LifeTotal.Should().Be(17);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Trample_TheFinalRevisionPreservesCoordinatedChoicesOrOffersTheFix(bool assignsLethal)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Memnite", "Hill Giant"]),
            new Seat(Battlefield: ["Knight of Sorrows", "Grizzly Bears"]));
        var trampler = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Memnite");
        var giant = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var knight = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Knight of Sorrows");
        var bears = table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        using (table.Alice.Game!.EnterScope())
            EffectDef.GrantKeywords.GrantTo(trampler, "trample");
        table.Attack.Add(trampler.InstanceId);
        table.Attack.Add(giant.InstanceId);
        table.Blocks.Add((knight.InstanceId, trampler.InstanceId));
        table.Blocks.Add((bears.InstanceId, giant.InstanceId));
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ => LiveAttack.Block(knight, giant));
        var damageDealt = false;
        table.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(_ => damageDealt = true);

        var tramplerPrompts = new List<PromptDto>();
        var giantPrompts = new List<PromptDto>();
        table.DivisionAnswer = p =>
        {
            if (p.DamageDivisionView is not { Combat: true } view) return null;
            if (view.SourceCardName == "Memnite")
            {
                damageDealt.Should().BeFalse();
                if (tramplerPrompts.Count == 3)
                {
                    p.PlayerId.Should().Be(table.Alice.Id);
                    p.Label.Should().Contain("Confirm or correct the suggested division");
                    view.TotalDamage.Should().Be(1);
                    view.Targets.Select(t => (t.TargetId, t.MinimumAmount, t.SuggestedAmount))
                        .Should().Equal((knight.InstanceId, (int?)1, (int?)1), (table.Bob.Id, (int?)0, (int?)0));
                    return Divide(tramplerPrompts, ("Knight of Sorrows", 1))(p);
                }
                return Divide(tramplerPrompts, ("Bob", 1))(p);
            }
            if (view.SourceCardName == "Hill Giant")
                return Divide(giantPrompts, (assignsLethal && giantPrompts.Count == 2 ? "Knight of Sorrows" : "Grizzly Bears", 3))(p);
            return null;
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        giantPrompts.Should().HaveCount(3);
        tramplerPrompts.Should().HaveCount(assignsLethal ? 3 : 4);
        table.Bob.LifeTotal.Should().Be(assignsLethal ? 19 : 20);
        damageDealt.Should().BeTrue();
    }

    [Fact]
    public async Task RevisionShowsAChangedDivisionEvenWhenItBecomesForced()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Craw Wurm", "Rumbling Baloth", "Memnite"]),
            new Seat(Battlefield: ["Palace Guard", "Knight of Sorrows"]));
        Permanent Find(string name, bool defending = false) =>
            (Permanent)table.In(defending ? table.Bob : table.Alice, ZoneType.Battlefield, name);
        var wurm = Find("Craw Wurm");
        var baloth = Find("Rumbling Baloth");
        var memnite = Find("Memnite");
        var guard = Find("Palace Guard", defending: true);
        var knight = Find("Knight of Sorrows", defending: true);
        EffectDef.GrantKeywords.GrantTo(wurm, "trample");
        EffectDef.GrantKeywords.GrantTo(memnite, "trample");
        table.AttackAnswer = _ => new DeclareAttackersCommand([
            new(wurm.InstanceId, table.Bob.Id), new(baloth.InstanceId, table.Bob.Id), new(memnite.InstanceId, table.Bob.Id),
        ]);
        table.Blocks.Add((guard.InstanceId, wurm.InstanceId));
        table.Blocks.Add((knight.InstanceId, memnite.InstanceId));
        // #5571: both blockers can also block the Baloth.
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ =>
        {
            LiveAttack.Block(guard, baloth);
            LiveAttack.Block(knight, baloth);
        });

        var wurmPrompts = new List<PromptDto>();
        var balothPrompts = new List<PromptDto>();
        var memnitePrompts = new List<PromptDto>();
        table.DivisionAnswer = p => p.DamageDivisionView?.SourceCardName switch
        {
            "Craw Wurm" => Divide(wurmPrompts, ("Bob", 6))(p),
            "Rumbling Baloth" => Divide(balothPrompts, (balothPrompts.Count == 0 ? knight.Name : guard.Name, 4))(p),
            "Memnite" => Divide(memnitePrompts, (memnitePrompts.Count == 0 ? "Bob" : knight.Name, 1))(p),
            _ => null,
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        memnitePrompts.Should().HaveCount(2, "moving the Baloth's damage changes Memnite's previous answer");
        memnitePrompts[1].PlayerId.Should().Be(table.Alice.Id);
        memnitePrompts[1].Label.Should().Contain("Revise");
        memnitePrompts[1].DamageDivisionView!.Targets.Single(t => t.TargetId == knight.InstanceId)
            .Should().Match<DamageDivisionTargetDto>(t => t.MinimumAmount == 1 && t.SuggestedAmount == 1);
        table.Bob.LifeTotal.Should().Be(14);
    }

    [Fact]
    public async Task LosingFirstStrikeInTheFirstDamageStepDoesNotGiveASecondAssignment()
    {
        var (table, damage) = await Fight(["Striking Sliver", "Horned Sliver"], ["White Knight"],
            OneBlock("White Knight", "Striking Sliver"));

        table.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Striking Sliver");
        damage.Where(d => d.Source == "Horned Sliver").Should().ContainSingle()
            .Which.Amount.Should().Be(2);
        table.Bob.LifeTotal.Should().Be(18);
    }

    private static Func<LiveTable, IEnumerable<(Guid, Guid)>> Blocks(string attacker, params string[] blockers) =>
        t =>
        {
            var a = t.In(t.Alice, ZoneType.Battlefield, attacker).InstanceId;
            return t.Bob.Zones.Battlefield.GetCards()
                .Where(c => blockers.Contains(c.Name))
                .OrderBy(c => Array.IndexOf(blockers, c.Name))
                .Select(c => (c.InstanceId, a)).ToList();
        };

    /// <summary>A person's combat division: amounts by target name, matched
    /// in the prompt's order; the player attacked is named "Bob".</summary>
    private static Func<PromptDto, GameCommand?> Divide(List<PromptDto> asked, params (string Target, int Amount)[] amounts) => p =>
    {
        if (p.DamageDivisionView is not { Combat: true } view) return null;
        lock (asked) asked.Add(p);
        var left = amounts.ToList();
        return new ChooseDamageDivisionCommand(view.Targets.Select(row =>
        {
            var i = left.FindIndex(a => a.Target == row.Name);
            var amount = i >= 0 ? left[i].Amount : 0;
            if (i >= 0) left.RemoveAt(i);
            return new DamageDivisionAllocationDto(row.TargetId, amount);
        }).ToList());
    };

    /// <summary>Two blockers, no trample: the attacking player is asked (CR
    /// 510.1c; there is no damage assignment order) and the suggested default
    /// is lethal to each in the order declared, the rest to the last. Craw
    /// Wurm (6/4) blocked by Memnite then Grizzly Bears: the suggested 1 and
    /// 5 is dealt.</summary>
    [Fact]
    public async Task TwoBlockers_ThePersonIsAsked_TheSuggestedDefaultIsLethalInOrder()
    {
        var (t, seen) = await Fight(new[] { "Craw Wurm" }, new[] { "Memnite", "Grizzly Bears" }, Blocks("Craw Wurm", "Memnite", "Grizzly Bears"));

        var view = t.CombatDivisions.Should().ContainSingle("one creature with two blockers: one choice").Which.DamageDivisionView!;
        view.Combat.Should().BeTrue();
        view.Trample.Should().BeFalse();
        view.MinimumPerTarget.Should().Be(0);
        view.TotalDamage.Should().Be(6);
        view.Targets.Select(r => (r.Name, r.LethalDamage, r.SuggestedAmount))
            .Should().Equal(("Memnite", (int?)1, (int?)1), ("Grizzly Bears", (int?)2, (int?)5));
        seen.Where(s => s.Source == "Craw Wurm").Sum(s => s.Amount).Should().Be(6, "a blocked creature assigns all its damage");
        seen.Should().Contain(new Seen("Craw Wurm", "Memnite", 1)).And.Contain(new Seen("Craw Wurm", "Grizzly Bears", 5));
        t.Bob.LifeTotal.Should().Be(20, "no trample");
    }

    /// <summary>A lone blocker without trample is no choice: no prompt
    /// (Goblin Guide blocked by Memnite).</summary>
    [Fact]
    public async Task ALoneBlocker_WithoutTrample_AsksNothing()
    {
        var (t, _) = await Fight(new[] { "Goblin Guide" }, new[] { "Memnite" }, OneBlock("Memnite", "Goblin Guide"));

        t.CombatDivisions.Should().BeEmpty();
    }

    /// <summary>The division is the attacking player's choice (CR 510.1c):
    /// Gurmag Angler (5/5) blocked by two Grizzly Bears; the person assigns 1
    /// to the first and 4 to the second. Only the second dies.</summary>
    [Fact]
    public async Task APerson_DividesFive_AsOneAndFour_AmongTwoBears()
    {
        var asked = new List<PromptDto>();
        var (t, seen) = await Fight(new[] { "Gurmag Angler" }, new[] { "Grizzly Bears", "Grizzly Bears" }, Blocks("Gurmag Angler", "Grizzly Bears"),
            setUp: t => t.DivisionAnswer = Divide(asked, ("Grizzly Bears", 1), ("Grizzly Bears", 4)));

        asked.Should().ContainSingle();
        seen.Where(s => s.Source == "Gurmag Angler").Select(s => s.Amount).Should().BeEquivalentTo(new[] { 1, 4 });
        t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Grizzly Bears").Should().ContainSingle("the one dealt 4 dies, the one dealt 1 lives");
        t.Bob.Zones.Graveyard.GetCards().Count(c => c.Name == "Grizzly Bears").Should().Be(1);
    }

    /// <summary>Trample (CR 702.19b): Ghor-Clan Rampager (4/4) blocked by
    /// Memnite and Grizzly Bears. The person may keep all 4 on the blockers
    /// (1 and 3, nothing to Bob). An answer giving Bob damage before the
    /// Bears has lethal (0, 2, 2) is illegal: it is refused and asked again
    /// (#4610). After the last refusal, the seat confirms the proposed 1, 2, 1.</summary>
    [Theory]
    [InlineData(1, 3, 0, 1, 3, 20)]
    [InlineData(0, 2, 2, 1, 2, 19)]
    public async Task Trample_ReachesThePlayer_OnlyAfterLethalOnEveryBlocker(int toMemnite, int toBears, int toBob, int dealtMemnite, int dealtBears, int bobLife)
    {
        var asked = new List<PromptDto>();
        var attempts = 1 + Majik.Core.Decisions.DecisionPolicy.Default.Remote.MaxRefusals;
        var (t, seen) = await Fight(new[] { "Ghor-Clan Rampager" }, new[] { "Memnite", "Grizzly Bears" }, Blocks("Ghor-Clan Rampager", "Memnite", "Grizzly Bears"),
            setUp: t => t.DivisionAnswer = p => asked.Count == attempts
                ? Divide(asked, ("Memnite", dealtMemnite), ("Grizzly Bears", dealtBears), ("Bob", 20 - bobLife))(p)
                : Divide(asked, ("Memnite", toMemnite), ("Grizzly Bears", toBears), ("Bob", toBob))(p));

        asked.Should().HaveCount(toBob == 0 ? 1 : attempts + 1);
        var view = asked[0].DamageDivisionView!;
        view.Trample.Should().BeTrue();
        view.Targets.Select(r => (r.Name, r.LethalDamage)).Should().Equal(("Memnite", (int?)1), ("Grizzly Bears", (int?)2), ("Bob", (int?)null));
        seen.Where(s => s.Source == "Ghor-Clan Rampager" && s.Target == "Memnite").Sum(s => s.Amount).Should().Be(dealtMemnite);
        seen.Where(s => s.Source == "Ghor-Clan Rampager" && s.Target == "Grizzly Bears").Sum(s => s.Amount).Should().Be(dealtBears);
        t.Bob.LifeTotal.Should().Be(bobLife);
    }

    /// <summary>Deathtouch makes 1 lethal (CR 702.2c, 702.19b): Plague
    /// Engineer (2/2 deathtouch) blocked by Memnite and Grizzly Bears. The
    /// prompt shows lethal 1 for each, and the person's 1 and 1 kills both.
    /// (Deathtouch with trample in a real game waits on #4206, Rancor not
    /// staying attached; the unit tests cover it.)</summary>
    [Fact]
    public async Task Deathtouch_OneIsLethal_ToEachBlocker()
    {
        var asked = new List<PromptDto>();
        var (t, seen) = await Fight(new[] { "Plague Engineer" }, new[] { "Memnite", "Grizzly Bears" }, Blocks("Plague Engineer", "Memnite", "Grizzly Bears"),
            setUp: t => t.DivisionAnswer = Divide(asked, ("Memnite", 1), ("Grizzly Bears", 1)));

        var view = asked.Should().ContainSingle().Which.DamageDivisionView!;
        view.Targets.Select(r => (r.Name, r.LethalDamage, r.SuggestedAmount))
            .Should().Equal(("Memnite", (int?)1, (int?)1), ("Grizzly Bears", (int?)1, (int?)1));
        seen.Should().Contain(new Seen("Plague Engineer", "Memnite", 1)).And.Contain(new Seen("Plague Engineer", "Grizzly Bears", 1));
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Memnite" || c.Name == "Grizzly Bears", "1 deathtouch damage is lethal");
    }

    /// <summary>A blocker removed after blocks (CR 509.1h, 510.1c, 702.19d):
    /// Alice, holding priority in the declare-blockers step, Bolts the
    /// Memnite blocking her attacker. Grizzly Bears stays blocked and deals
    /// nothing; Ghor-Clan Rampager (trample) deals all 4 to Bob.</summary>
    [Theory]
    [InlineData("Grizzly Bears", 20)]
    [InlineData("Ghor-Clan Rampager", 16)]
    public async Task ABlockerRemovedAfterBlocks_StaysBlocked_OnlyTrampleReachesThePlayer(string attacker, int bobLife)
    {
        var (t, seen) = await Fight(new[] { attacker }, new[] { "Memnite" }, OneBlock("Memnite", attacker),
            setUp: t => t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Memnite").InstanceId),
            alice: t => t.InStep(Majik.Core.StateMachine.StepStateType.DeclareBlockers,
                () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt"))),
            aliceHand: new[] { "Lightning Bolt" },
            aliceLands: new[] { "Mountain" });

        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Lightning Bolt", "Alice cast it after blocks");
        seen.Should().NotContain(s => s.Target == "Memnite", "Memnite was gone before combat damage");
        t.Bob.LifeTotal.Should().Be(bobLife);
    }

    /// <summary>Control: with trample, lethal to the blocker and the rest to
    /// the player (CR 702.19b). Ghor-Clan Rampager (4/4) blocked by Memnite.</summary>
    [Fact]
    public async Task Trample_LethalToTheBlocker_TheRestToThePlayer()
    {
        var (t, seen) = await Fight(new[] { "Ghor-Clan Rampager" }, new[] { "Memnite" }, OneBlock("Memnite", "Ghor-Clan Rampager"));

        seen.Should().Contain(new Seen("Ghor-Clan Rampager", "Memnite", 1));
        t.Bob.LifeTotal.Should().Be(17);
    }
}
