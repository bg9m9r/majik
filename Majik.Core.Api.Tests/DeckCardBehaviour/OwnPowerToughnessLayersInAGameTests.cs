using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4476 — CR 613.4: power and toughness abilities that are not
/// characteristic-defining (CR 604.3a) apply in their own sublayer. "This
/// creature gets ±N/±N" (Death's Shadow, Krang, the Construct token) modifies
/// in 7c; Svogthos's granted "power and toughness are each equal to …" sets in
/// 7b with the animation's timestamp (CR 613.7a). Each card is measured in a
/// real game under a 7b set, a 7c pump and a 7d switch.
///
/// <para>Mutagenic Growth is the pump and Tezzeret, Agent of Bolas the set where
/// the card is an artifact. No implemented card switches another object or sets
/// a nonartifact's size without removing its abilities, so those two are the
/// engine's own effects registered in the running game.</para>
/// </summary>
public sealed class OwnPowerToughnessLayersInAGameTests
{
    private static CardSnapshotDto Seen(LiveTable t, ICard c) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards.Concat(p.Hand.Cards).Concat(p.Graveyard.Cards))
            .Single(x => x.InstanceId == c.InstanceId);

    private static (int?, int?) Size(LiveTable t, ICard c)
    {
        var d = Seen(t, c);
        return (d.Power, d.Toughness);
    }

    /// <summary>The running game's layers, for a read after an effect was
    /// registered at this prompt (the published snapshot predates it).</summary>
    private static (int?, int?) Live(LiveTable t, ICard c) =>
        t.Facade.ContinuousEffects.Compute((Permanent)c) is CreatureCharacteristics cc ? (cc.Power, cc.Toughness) : (null, null);

    /// <summary>A step that only changes or reads the game: the next step runs
    /// at the same priority prompt (passing here would end the phase).</summary>
    private static readonly GameCommand Then = new PassPriorityCommand();

    /// <summary>Alice's steps, in a main phase with an empty stack and no cast in progress.</summary>
    private static Func<PromptDto, GameCommand?> Steps(LiveTable t, params Func<GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0
                || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))
                || t.Facade.LiveStack.BeingCast.Count > 0) return null;
            var command = steps[next++]();
            while (ReferenceEquals(command, Then) && next < steps.Length) command = steps[next++]();
            return ReferenceEquals(command, Then) ? null : command;
        };
    }

    private static GameCommand? Register(LiveTable t, ContinuousEffect effect)
    {
        t.Facade.ContinuousEffects.Register(effect);
        return Then;
    }

    private static ActivatedAbility Animation(Permanent land) =>
        land.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    private static ActivateLoyaltyAbilityCommand Loyalty(Planeswalker walker, int change) =>
        new(walker.InstanceId, walker.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == change).Id);

    private static Creature? Token(LiveTable t, string name) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().SingleOrDefault(c => c.IsToken && c.Name == name);

    // ── Death's Shadow — "gets -X/-X, where X is your life total" (7c) ─────

    [Fact]
    public async Task DeathsShadow_CastAtTenLife_IsAThreeThree_AndFollowsLifeChanges()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Death's Shadow", "Lightning Bolt"], Battlefield: ["Swamp", "Mountain"]), new Seat());
        var shadow = t.In(t.Alice, ZoneType.Hand, "Death's Shadow");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);
        t.Alice.LoseLife(10);
        (int?, int?) inHand = default, cast = default, after = default;
        await t.RunAsync(Steps(t,
            () => { inHand = Size(t, shadow); return LiveTable.Cast(shadow); },
            () => { cast = Size(t, shadow); return LiveTable.Cast(bolt); },
            () => { after = Size(t, shadow); return null; }));

        t.Problems.Should().BeEmpty();
        inHand.Should().Be((13, 13), "it is not a characteristic-defining ability: it works only on the battlefield (CR 604.3a, 113.6)");
        cast.Should().Be((3, 3));
        after.Should().Be((6, 6), "7 life after the Bolt");
    }

    [Fact]
    public async Task DeathsShadow_AtThirteenLife_DiesToStateBasedActions()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Death's Shadow"], Battlefield: ["Swamp"]), new Seat());
        var shadow = t.In(t.Alice, ZoneType.Hand, "Death's Shadow");
        t.Alice.LoseLife(7);
        await t.RunAsync(Steps(t, () => LiveTable.Cast(shadow), () => null));

        t.Problems.Should().BeEmpty();
        shadow.Zone.Should().Be(ZoneType.Graveyard, "13/13 gets -13/-13 (CR 704.5f)");
    }

    [Fact]
    public async Task DeathsShadow_Under_ASet_APump_AndASwitch()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Mutagenic Growth"], Battlefield: ["Death's Shadow", "Forest"]), new Seat());
        var shadow = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Death's Shadow");
        var growth = t.In(t.Alice, ZoneType.Hand, "Mutagenic Growth");
        t.Alice.LoseLife(18);
        t.PreferTargets.Add(shadow.InstanceId);
        (int?, int?) set = default, pumped = default, switched = default;
        await t.RunAsync(Steps(t,
            () => Register(t, PtEffects.BecomesPt(shadow, 5, 6)),
            () => { set = Live(t, shadow); return LiveTable.Cast(growth); },
            () => { pumped = Size(t, shadow); return Register(t, PtEffects.SwitchPt(shadow)); },
            () => { switched = Live(t, shadow); return null; }));

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(2, "the growth was paid with the Forest");
        set.Should().Be((3, 4), "base 5/6 (7b), then -2/-2 (7c)");
        pumped.Should().Be((5, 6));
        switched.Should().Be((6, 5), "7d after 7c");
    }

    [Fact]
    public async Task DeathsShadow_ThatLosesAllAbilities_IsAThirteenThirteen()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Merfolk Trickster"], Battlefield: ["Island", "Island"]),
            new Seat(Battlefield: ["Death's Shadow"]));
        var shadow = t.In(t.Bob, ZoneType.Battlefield, "Death's Shadow");
        var trickster = t.In(t.Alice, ZoneType.Hand, "Merfolk Trickster");
        t.Bob.LoseLife(10);
        t.PreferTargets.Add(shadow.InstanceId);
        (int?, int?) before = default, after = default;
        await t.RunAsync(Steps(t,
            () => { before = Size(t, shadow); return LiveTable.Cast(trickster); },
            () => { after = Size(t, shadow); return null; }));

        t.Problems.Should().BeEmpty();
        before.Should().Be((3, 3), "Bob is \"you\" for Bob's Shadow");
        after.Should().Be((13, 13), "the -X/-X is an ability, removed in layer 6 (CR 613.1f)");
    }

    [Fact]
    public async Task ACopyOfDeathsShadow_HasTheAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cackling Counterpart"], Battlefield: ["Death's Shadow", "Island", "Island", "Island"]), new Seat());
        var shadow = t.In(t.Alice, ZoneType.Battlefield, "Death's Shadow");
        var counterpart = t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart");
        t.Alice.LoseLife(10);
        t.PreferTargets.Add(shadow.InstanceId);
        (int?, int?) copy = default;
        await t.RunAsync(Steps(t,
            () => LiveTable.Cast(counterpart),
            () => { copy = Size(t, Token(t, "Death's Shadow")!); return null; }));

        t.Problems.Should().BeEmpty();
        copy.Should().Be((3, 3), "CR 707.2 — the ability is a copiable value");
    }

    // ── Krang — "gets +1/+0 for each other artifact you control" (7c) ──────

    [Fact]
    public async Task Krang_CastFromHand_CountsOtherArtifacts_AndDrawsUpToFour()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Krang, Master Mind"], Battlefield: ["Ornithopter", "Mishra's Bauble", "Island", "Island", "Wastes", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        var krang = t.In(t.Alice, ZoneType.Hand, "Krang, Master Mind");
        (int?, int?) size = default;
        var hand = -1;
        await t.RunAsync(Steps(t,
            () => LiveTable.Cast(krang),
            () => { size = Size(t, krang); hand = t.Alice.Zones.Hand.GetCards().Count(); return null; }));

        t.Problems.Should().BeEmpty();
        size.Should().Be((3, 4), "affinity paid two of {6}{U}{U}; two other artifacts");
        hand.Should().Be(4);
    }

    [Fact]
    public async Task Krang_Under_TezzeretsSet_APump_AndASwitch()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Tezzeret, Agent of Bolas", "Mutagenic Growth"],
                Battlefield: ["Krang, Master Mind", "Ornithopter", "Mishra's Bauble", "Island", "Swamp", "Wastes", "Wastes", "Forest"]),
            new Seat());
        var krang = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Krang, Master Mind");
        var tezzeret = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Tezzeret, Agent of Bolas");
        var growth = t.In(t.Alice, ZoneType.Hand, "Mutagenic Growth");
        t.PreferTargets.Add(krang.InstanceId);
        (int?, int?) before = default, set = default, pumped = default, switched = default;
        await t.RunAsync(Steps(t,
            () => { before = Size(t, krang); return LiveTable.Cast(tezzeret); },
            () => Loyalty(tezzeret, -1),
            () => { set = Size(t, krang); return LiveTable.Cast(growth); },
            () => { pumped = Size(t, krang); return Register(t, PtEffects.SwitchPt(krang)); },
            () => { switched = Live(t, krang); return null; }));

        t.Problems.Should().BeEmpty();
        before.Should().Be((3, 4));
        set.Should().Be((7, 5), "base 5/5 (7b) keeps the +1/+0 per other artifact (7c)");
        pumped.Should().Be((9, 7));
        switched.Should().Be((7, 9));
    }

    // ── Construct token — "gets +1/+1 for each artifact you control" (7c) ──

    private static (LiveTable, Planeswalker) KarnTable(string[]? hand = null, string[]? battlefield = null, Seat? bob = null)
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Karn, Scion of Urza", .. hand ?? []],
                Battlefield: ["Ornithopter", "Wastes", "Wastes", "Wastes", "Wastes", .. battlefield ?? []]),
            bob ?? new Seat());
        return (t, (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, Scion of Urza"));
    }

    [Fact]
    public async Task ConstructToken_Under_ASet_APump_AndASwitch()
    {
        var (t, karn) = KarnTable(hand: ["Mutagenic Growth"], battlefield: ["Forest"]);
        var growth = t.In(t.Alice, ZoneType.Hand, "Mutagenic Growth");
        Creature construct = null!;
        (int?, int?) made = default, set = default, pumped = default, switched = default;
        await t.RunAsync(Steps(t,
            () => LiveTable.Cast(karn),
            () => Loyalty(karn, -2),
            () =>
            {
                construct = Token(t, "Construct")!;
                made = Size(t, construct);
                t.PreferTargets.Add(construct.InstanceId);
                return Register(t, PtEffects.BecomesPt(construct, 1, 4));
            },
            () => { set = Live(t, construct); return LiveTable.Cast(growth); },
            () => { pumped = Size(t, construct); return Register(t, PtEffects.SwitchPt(construct)); },
            () => { switched = Live(t, construct); return null; }));

        t.Problems.Should().BeEmpty();
        made.Should().Be((2, 2), "0/0 plus Ornithopter and itself");
        set.Should().Be((3, 6), "base 1/4 (7b) keeps the +2/+2 (7c)");
        pumped.Should().Be((5, 8));
        switched.Should().Be((8, 5));
    }

    [Fact]
    public async Task ConstructToken_StolenToken_CountsItsNewControllersArtifacts()
    {
        var (t, karn) = KarnTable(bob: new Seat(Battlefield: ["Mishra's Bauble", "Ornithopter", "Memnite"]));
        Creature construct = null!;
        (int?, int?) stolen = default;
        await t.RunAsync(Steps(t,
            () => LiveTable.Cast(karn),
            () => Loyalty(karn, -2),
            () =>
            {
                construct = Token(t, "Construct")!;
                return Register(t, ControlEffects.GainUntilEndOfTurn(construct, t.Bob));
            },
            () => { stolen = Live(t, construct); return null; }));

        t.Problems.Should().BeEmpty();
        stolen.Should().Be((4, 4), "Bob's three artifacts and the token itself (CR 109.5)");
    }

    [Fact]
    public async Task ConstructToken_ThatLosesAllAbilities_IsZeroZeroAndDies()
    {
        var (t, karn) = KarnTable(bob: new Seat(Hand: ["Merfolk Trickster"], Battlefield: ["Island", "Island"]));
        var trickster = t.In(t.Bob, ZoneType.Hand, "Merfolk Trickster");
        Creature? construct = null;
        var cast = false;
        await t.RunAsync(
            Steps(t,
                () => LiveTable.Cast(karn),
                () => Loyalty(karn, -2),
                () => null),
            p =>
            {
                construct ??= Token(t, "Construct");
                if (cast || construct is null || t.StackCount > 0
                    || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
                cast = true;
                t.PreferTargets.Add(construct.InstanceId);
                return LiveTable.Cast(trickster);
            });

        t.Problems.Should().BeEmpty();
        construct.Should().NotBeNull();
        trickster.Zone.Should().Be(ZoneType.Battlefield, "Bob flashed it in");
        construct!.Zone.Should().NotBe(ZoneType.Battlefield, "a 0/0 with no abilities (CR 613.1f, 704.5f)");
    }

    [Fact]
    public async Task ACopyOfAConstructToken_HasTheAbility()
    {
        var (t, karn) = KarnTable(hand: ["Cackling Counterpart"], battlefield: ["Island", "Island", "Island"]);
        var counterpart = t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart");
        List<(int?, int?)> sizes = [];
        await t.RunAsync(Steps(t,
            () => LiveTable.Cast(karn),
            () => Loyalty(karn, -2),
            () => { t.PreferTargets.Add(Token(t, "Construct")!.InstanceId); return LiveTable.Cast(counterpart); },
            () =>
            {
                sizes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Construct").Select(c => Size(t, c)).ToList();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        // Ornithopter and the first Construct. The copy is not yet an artifact:
        // token copies copy no card types (#3960). It then counts too: 3/3 each.
        sizes.Should().Equal([(2, 2), (2, 2)], "the copy has the ability, so it is not a 0/0 that died");
    }

    // ── Svogthos — a granted setting ability, layer 7b (CR 604.3a, 613.4b) ──

    private static LiveTable SvogthosTable(params string[] hand) =>
        LiveTable.Create(
            new Seat(
                Hand: hand,
                Battlefield: ["Svogthos, the Restless Tomb", "Swamp", "Forest", "Wastes", "Wastes", "Wastes", "Forest", "Memnite"],
                Graveyard: ["Grizzly Bears", "Grizzly Bears", "Ornithopter"]),
            new Seat());

    [Fact]
    public async Task Svogthos_Under_ALaterSet_APump_AndASwitch()
    {
        var t = SvogthosTable("Mutagenic Growth");
        var tomb = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Svogthos, the Restless Tomb");
        var growth = t.In(t.Alice, ZoneType.Hand, "Mutagenic Growth");
        t.PreferTargets.Add(tomb.InstanceId);
        (int?, int?) animated = default, set = default, pumped = default, switched = default;
        await t.RunAsync(Steps(t,
            () => new ActivateAbilityCommand(tomb.InstanceId, Animation(tomb).Id),
            () => { animated = Size(t, tomb); return Register(t, PtEffects.BecomesPt(tomb, 1, 4)); },
            () => { set = Live(t, tomb); return LiveTable.Cast(growth); },
            () => { pumped = Size(t, tomb); return Register(t, PtEffects.SwitchPt(tomb)); },
            () => { switched = Live(t, tomb); return null; }));

        t.Problems.Should().BeEmpty();
        animated.Should().Be((3, 3), "three creature cards in the graveyard");
        set.Should().Be((1, 4), "the later set wins in 7b (CR 613.7)");
        pumped.Should().Be((3, 6));
        switched.Should().Be((6, 3));
    }

    [Fact]
    public async Task Svogthos_AnimatedAfterASet_ItsOwnAbilityWins_AndCountsLive()
    {
        var t = SvogthosTable();
        var tomb = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Svogthos, the Restless Tomb");
        (int?, int?) animated = default, grown = default;
        await t.RunAsync(Steps(t,
            () => Register(t, PtEffects.BecomesPt(tomb, 1, 4)),
            () => new ActivateAbilityCommand(tomb.InstanceId, Animation(tomb).Id),
            () =>
            {
                animated = Size(t, tomb);
                var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
                t.Facade.Zones.MoveCard(memnite, ZoneType.Battlefield, ZoneType.Graveyard);
                return Then;
            },
            () => { grown = Live(t, tomb); return null; }));

        t.Problems.Should().BeEmpty();
        animated.Should().Be((3, 3), "the animation's ability has the later timestamp (CR 613.7a, 613.4b)");
        grown.Should().Be((4, 4), "Memnite joined the graveyard");
    }
}
