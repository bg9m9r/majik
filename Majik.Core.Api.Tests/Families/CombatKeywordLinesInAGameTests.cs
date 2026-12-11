using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Tests.NodePilot;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly a list of
/// the evergreen combat keywords (flying, reach, vigilance, haste, lifelink,
/// trample, deathtouch, first strike, double strike, menace, defender; CR 702)
/// on a creature card. Every card with a definition that prints such a line
/// is played in a real game once for each keyword of the line, and the
/// keyword is seen to act on that card: what it can block and be blocked by,
/// whether attacking taps it, when it attacks, when and where its combat
/// damage lands. The mechanism of each keyword is proved once by its
/// <c>[ProvesKeywordMechanism]</c> test (<c>KeywordEnforcement.Combat</c>);
/// together they are the <c>family:combat-keyword(…)</c> proof of the card's
/// done record.
/// <para>The reader takes whole lines only (reminder text is not rules text,
/// CR 207.2): "Flying, vigilance" is the family's, "Flying, protection from
/// black" and "Flying; this creature can block only creatures with flying."
/// are not. A keyword on a card that is not a creature (a Vehicle) is not
/// read: these games attack and block with the card as it is.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
[PlaysFamily("combat-keyword")]
public sealed class CombatKeywordLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet in these games, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Arcbound Stinger"] = "#4964 placed, it has no toughness: it enters with its counters only when cast",
        ["Archon of Cruelty"] = "#4964 another line of the card asks for targets",
        ["Aven Fisher"] = "#4964 another line of the card asks a yes/no",
        ["Bristlebud Farmer"] = "#4964 another line of the card asks a yes/no",
        ["Cabal Therapist"] = "#4964 another line of the card asks a yes/no",
        ["Dragon's Eye Sentry"] = "#4964 a defender's first strike shows only when it blocks, and the game attacks with it",
        ["Drakuseth, Maw of Flames"] = "#4964 another line of the card asks for targets",
        ["Earthshaker Khenra"] = "#4964 another line of the card asks for targets",
        ["Falkenrath Noble"] = "#4964 another line of the card asks for targets",
        ["Fear of Falling"] = "#4964 another line of the card asks for targets",
        ["Felothar, Dawn of the Abzan"] = "#4964 another line of the card asks a yes/no",
        ["Force of Savagery"] = "#4964 its toughness is 0: placed, it is put into the graveyard before the game can fight with it",
        ["Glorybringer"] = "#4964 another line of the card asks a yes/no (its exert, on the attack since #3953)",
        ["Goldvein Hydra"] = "#4964 placed, it has no toughness: it enters with its counters only when cast",
        ["Haunted Guardian"] = "#4964 a defender's first strike shows only when it blocks, and the game attacks with it",
        ["Hydroid Krasis"] = "#4964 placed, it has no toughness: it enters with its counters only when cast",
        ["Khenra Scrapper"] = "#4964 another line of the card asks a yes/no (its exert, on the attack)",
        ["Lumra, Bellow of the Woods"] = "#4964 its power and toughness count its controller's lands, and the games give it none",
        ["Marshal of the Lost"] = "#4964 another line of the card asks for targets (its attack trigger, since #3953)",
        ["Mossborn Hydra"] = "#4964 placed, it has no toughness: it enters with its counter only when cast",
        ["Nef-Crop Entangler"] = "#4964 another line of the card asks a yes/no (its exert, on the attack)",
        ["Primeval Titan"] = "#4964 another line of the card asks a yes/no",
        ["Reveillark"] = "#4964 another line of the card asks for targets",
        ["Sun Titan"] = "#4964 another line of the card asks a yes/no",
        ["Tah-Crop Elite"] = "#4964 another line of the card asks a yes/no (its exert, on the attack)",
        ["Wall of Spears"] = "#4964 a defender's first strike shows only when it blocks, and the game attacks with it",
        ["Zealous Conscripts"] = "#4964 another line of the card asks for targets",
    };

    public static readonly WholeLineFamily Family = FamilyRegistry.LineFamily("combat-keyword");

    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.CultureInvariant);

    public static IEnumerable<((string Card, int Line), string Citation)> Claims() => Family.Claims();

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    // A declaration the rules refuse is a scripted seat's fault to the engine,
    // and here it is the subject: each game below names the faults it expects
    // and fails on any other.
    [ExpectsContainedFault]
    [ProvesFamily("line.combat-keyword", Scenario.Baseline)]
    public Task EveryCombatKeywordLine_ActsOnItsCreatureInCombat(string name) => PlaysCard(name, Variant.Plain);

    /// <summary>The family's games of one card, under a generated scenario.</summary>
    internal static async Task PlaysCard(string name, Variant variant)
    {
        var keywords = Family.LinesOf(name).SelectMany(l => l.Parameters.Split(';')).Distinct().ToList();
        keywords.Should().NotBeEmpty();
        foreach (var keyword in keywords) await Plays(name, keyword, variant);
    }

    /// <summary>The family's games of one keyword on one creature card. A
    /// card whose keyword line the family does not read whole (a keyword of
    /// another kind stands beside them: "Flying, first strike, protection
    /// from black") plays them from its own <c>[Validates]</c> test, which is
    /// marked <c>[ExpectsContainedFault]</c> like the theory above.</summary>
    internal static Task Plays(string name, string keyword, Variant v = Variant.Plain)
    {
        return keyword switch
        {
            "flying" => Flying(name, v),
            "reach" => Reach(name, v),
            "vigilance" => Vigilance(name, v),
            "haste" => Haste(name, v),
            "lifelink" => Lifelink(name, v),
            "trample" => Trample(name, v),
            "deathtouch" => Deathtouch(name, v),
            "first strike" => FirstStrike(name, v),
            "double strike" => DoubleStrike(name, v),
            "menace" => Menace(name, v),
            "defender" => Defender(name, v),
            _ => throw new InvalidOperationException(keyword),
        };
    }

    // ── the keywords ────────────────────────────────────────────────────

    /// <summary>CR 702.9b — it is blocked only by flying or reach; 702.9c — it
    /// blocks a creature with flying. A card that also has defender never
    /// attacks: only its block is played.</summary>
    private static async Task Flying(string name, Variant v)
    {
        if (!Prints(name, "defender"))
        {
            using (var g = NewGame(v))
            {
                var card = Subject(g, name);
                var bears = Other(g, Foe(g), "Grizzly Bears");
                var fought = await Fight(g, You(g), [card], (bears, card));
                fought.Attacked(card).Should().BeTrue($"{name} attacks");
                fought.Blocks.Should().BeEmpty($"{name} has flying: Grizzly Bears, with neither flying nor reach, cannot block it (CR 702.9b)");
                fought.Refused.Should().ContainSingle().Which.Should().Contain($"{Foe(g).Name} answered a decision").And.Contain("DeclareBlockers");
                if (!Prints(name, "menace")) fought.Refused[0].Should().Contain($"Grizzly Bears can't block {name}").And.Contain("flying");
                bears.Zone.Should().Be(ZoneType.Battlefield);
            }

            using (var g = NewGame(v))
            {
                var card = Subject(g, name);
                var crow = Other(g, Foe(g), "Storm Crow");
                var spider = Other(g, Foe(g), "Giant Spider");
                var fought = await Fight(g, You(g), [card], (crow, card), (spider, card));
                fought.Blocked(crow, card).Should().BeTrue($"a creature with flying blocks {name} (CR 702.9b)");
                fought.Blocked(spider, card).Should().BeTrue($"a creature with reach blocks {name} (CR 702.9b, 702.17b)");
                fought.Refused.Should().BeEmpty();
            }
        }

        if (CanBlock(name))
        {
            using var g = NewGame(v);
            var card = Subject(g, name);
            var crow = Other(g, Foe(g), "Storm Crow");
            var fought = await Fight(g, Foe(g), [crow], (card, crow));
            fought.Blocked(card, crow).Should().BeTrue($"{name} has flying: it blocks a creature with flying (CR 702.9b)");
            fought.Refused.Should().BeEmpty();
        }
    }

    /// <summary>CR 702.17b — it blocks a creature with flying.</summary>
    private static async Task Reach(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        var crow = Other(g, Foe(g), "Storm Crow");
        var bears = Other(g, You(g), "Grizzly Bears");
        var fought = await Fight(g, Foe(g), [crow], (card, crow), (bears, crow));
        fought.Blocked(card, crow).Should().BeTrue($"{name} has reach: it blocks a creature with flying (CR 702.17b)");
        fought.Blocked(bears, crow).Should().BeFalse("Grizzly Bears beside it has neither flying nor reach (CR 702.9b)");
        fought.Refused.Should().ContainSingle().Which.Should()
            .Contain($"{You(g).Name} answered a decision").And.Contain("DeclareBlockers").And.Contain("Grizzly Bears can't block Storm Crow");
    }

    /// <summary>CR 702.20b — attacking does not tap it.</summary>
    private static async Task Vigilance(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        var bears = Other(g, You(g), "Grizzly Bears");
        var tapped = g.Record<PermanentTappedEvent>();
        var fought = await Fight(g, You(g), [card, bears]);
        fought.Attacked(card).Should().BeTrue($"{name} attacks");
        tapped.Should().NotContain(t => ReferenceEquals(t.Permanent, card), $"{name} has vigilance: attacking does not tap it (CR 702.20b)");
        card.IsTapped.Should().BeFalse();
        tapped.Should().Contain(t => ReferenceEquals(t.Permanent, bears), "Grizzly Bears attacked beside it and was tapped (CR 508.1f)");
        fought.Refused.Should().BeEmpty();
    }

    /// <summary>CR 702.10b — it attacks the turn it came under its controller's control.</summary>
    private static async Task Haste(string name, Variant v)
    {
        using var g = NewGame(v);
        var you = You(g);
        // Taken or copied this turn, it came under your control this turn as a cast creature does (CR 302.6).
        if (v is Variant.ControlChange or Variant.Copy)
        {
            var table = Table.Of(g);
            var staged = table.Stage(name);
            var stagedBears = table.Stage("Grizzly Bears");
            var mine = new List<Permanent>();
            // In this turn's main phase: one that came earlier has been yours since the turn began.
            g.Script(you).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
            {
                mine.Add(table.TakeNow(staged));
                mine.Add(table.TakeNow(stagedBears));
                g.Script(you).QueueAttackers(new CombatPlan(mine.Select(a => new AttackerDeclaration(a, Foe(g))).ToList()));
                return PriorityAction.Pass;
            });
            var combat = await Fight(g, you, []);
            mine.Should().HaveCount(2, "both came under your control this turn");
            combat.Attacked(mine[0]).Should().BeTrue($"{name} has haste: it attacks the turn it arrived (CR 702.10b, 302.6)");
            combat.Attacked(mine[1]).Should().BeFalse("Grizzly Bears arrived the same turn without haste (CR 302.6)");
            combat.Refused.Should().ContainSingle().Which.Should()
                .Contain($"{you.Name} answered a decision").And.Contain("DeclareAttackers").And.Contain("Grizzly Bears can't attack");
            return;
        }

        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var card = (Permanent)g.Place(you, name, ZoneType.Hand);
        // Held outside the hand until it is cast, out of the way of a subject
        // that has its controller discard as it enters.
        var bears = (Permanent)g.Place(you, "Grizzly Bears", ZoneType.Exile);
        foreach (var land in LandsFor(row.ManaCost).Concat(["Forest", "Wastes"])) g.Place(you, land);
        OtherLines.Answer(g, row, you, Foe(g));
        var arrived = g.Record<Majik.Core.Events.CardMovedEvent>();
        g.Script(you).QueuePriorityAt(StepStateType.PreCombatMain, _ => new PriorityAction.CastSpell(card, []));
        // CR 307.1 — a creature is cast with the stack empty: pass until the
        // first spell, and what it triggers, has resolved.
        for (var i = 0; i < 6; i++)
        {
            g.Script(you).QueuePriorityAt(StepStateType.PreCombatMain, ctx =>
            {
                if (ctx.Stack.Count > 0 || bears.Zone != ZoneType.Exile) return PriorityAction.Pass;
                g.Place(you, bears, ZoneType.Hand);
                return new PriorityAction.CastSpell(bears, []);
            });
        }
        var fought = await Fight(g, you, [card, bears]);
        arrived.Should().Contain(m => ReferenceEquals(m.Card, card) && m.ToZone == ZoneType.Battlefield, $"{name} was cast this turn");
        bears.Zone.Should().Be(ZoneType.Battlefield, "Grizzly Bears was cast this turn");
        fought.Attacked(card).Should().BeTrue($"{name} has haste: it attacks the turn it arrived (CR 702.10b, 302.6)");
        fought.Attacked(bears).Should().BeFalse("Grizzly Bears arrived the same turn without haste (CR 302.6)");
        fought.Refused.Should().ContainSingle().Which.Should()
            .Contain($"{you.Name} answered a decision").And.Contain("DeclareAttackers").And.Contain("Grizzly Bears can't attack");
    }

    /// <summary>CR 702.15b — its damage also has its controller gain that much life.</summary>
    private static async Task Lifelink(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        Strengthen(g, card, atLeast: 1);
        var gained = g.Record<Majik.Core.Events.LifeChangedEvent>();
        var fought = await Fight(g, You(g), [card]);
        var dealt = fought.DealtBy(card, Foe(g));
        dealt.Should().BePositive($"{name} attacks unblocked and deals combat damage");
        You(g).LifeTotal.Should().Be(20 + dealt, $"{name} has lifelink: its controller gains as much life as it deals damage (CR 702.15b)");
        gained.Should().NotBeEmpty();
        fought.Refused.Should().BeEmpty();
    }

    /// <summary>CR 702.19b — damage beyond lethal to its blockers goes to the player it attacks.</summary>
    private static async Task Trample(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        var blockers = Small(g, name);
        Strengthen(g, card, atLeast: blockers.Count + 1);
        var fought = await Fight(g, You(g), [card], blockers.Select(b => (b, card)).ToArray());
        foreach (var blocker in blockers)
        {
            fought.Blocked(blocker, card).Should().BeTrue($"{blocker.Name} blocks {name}");
            fought.DealtBy(card, blocker).Should().Be(1, "lethal damage to a 1/1 that blocks it is 1 (CR 702.19b, 510.1c)");
            blocker.Zone.Should().Be(ZoneType.Graveyard);
        }
        var onPlayer = fought.DealtBy(card, Foe(g));
        onPlayer.Should().BePositive($"{name} has trample: the rest of its damage is dealt to the player it attacks (CR 702.19b)");
        fought.Refused.Should().BeEmpty();
    }

    /// <summary>CR 702.2b, 704.5h — any damage it deals to a creature destroys it.</summary>
    private static async Task Deathtouch(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        Strengthen(g, card, atLeast: 1);
        var power = card.GetEffectivePower() < 1 ? card.GetEffectivePower() + 3 : card.GetEffectivePower();
        var wallName = Prints(name, "flying") ? "Hover Barrier" : "Wall of Stone";
        var toughness = int.Parse(EmbeddedCardRepository.Shared.GetByName(wallName)!.Toughness!, System.Globalization.CultureInfo.InvariantCulture);
        // One Wall when its toughness is more than the damage; else two, with 1 damage for the first.
        var walls = Enumerable.Range(0, Prints(name, "menace") || power >= toughness ? 2 : 1).Select(_ => Other(g, Foe(g), wallName)).ToList();
        if (walls.Count == 2 && power >= 2) g.Script(You(g)).QueueCombatDamage(1, power - 1);
        var fought = await Fight(g, You(g), [card], walls.Select(w => (w, card)).ToArray());
        var dealt = fought.DealtBy(card, walls[0]);
        dealt.Should().BeInRange(1, toughness - 1, $"{name} deals the 0/{toughness} {wallName} less damage than its toughness");
        walls[0].Zone.Should().Be(ZoneType.Graveyard, $"{name} has deathtouch: a creature it dealt any damage to is destroyed (CR 702.2b, 704.5h)");
        fought.Refused.Should().BeEmpty();
    }

    /// <summary>CR 702.7b, 510.4 — it deals its combat damage before creatures without first strike.</summary>
    private static async Task FirstStrike(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        var blockers = Small(g, name);
        Strengthen(g, card, atLeast: blockers.Count);
        var fought = await Fight(g, You(g), [card], blockers.Select(b => (b, card)).ToArray());
        foreach (var blocker in blockers)
        {
            fought.Blocked(blocker, card).Should().BeTrue($"{blocker.Name} blocks {name}");
            fought.DealtBy(card, blocker).Should().BePositive();
            blocker.Zone.Should().Be(ZoneType.Graveyard);
            fought.Damage.Should().NotContain(d => ReferenceEquals(d.Source, blocker),
                $"{name} has first strike: the 1/1 that blocked it died before the step in which it would have dealt its damage (CR 702.7b, 510.4)");
        }
        fought.Refused.Should().BeEmpty();
    }

    /// <summary>CR 702.4b — it deals combat damage in both combat damage steps.</summary>
    private static async Task DoubleStrike(string name, Variant v)
    {
        using var g = NewGame(v);
        var card = Subject(g, name);
        Strengthen(g, card, atLeast: 1);
        var fought = await Fight(g, You(g), [card]);
        var hits = fought.Damage.Where(d => ReferenceEquals(d.Source, card) && d.TargetPlayer == Foe(g)).ToList();
        hits.Should().HaveCount(2, $"{name} has double strike: it deals combat damage in both steps (CR 702.4b)");
        hits[0].Amount.Should().Be(hits[1].Amount);
        fought.Refused.Should().BeEmpty();
    }

    /// <summary>CR 702.111b — it is blocked only by two or more creatures.</summary>
    private static async Task Menace(string name, Variant v)
    {
        var (first, second) = Prints(name, "flying") ? ("Storm Crow", "Giant Spider") : ("Grizzly Bears", "Hill Giant");
        using (var g = NewGame(v))
        {
            var card = Subject(g, name);
            var one = Other(g, Foe(g), first);
            Other(g, Foe(g), second);
            var fought = await Fight(g, You(g), [card], (one, card));
            fought.Attacked(card).Should().BeTrue($"{name} attacks");
            fought.Blocks.Should().BeEmpty($"{name} has menace: one creature cannot block it (CR 702.111b)");
            fought.Refused.Should().ContainSingle().Which.Should()
                .Contain($"{Foe(g).Name} answered a decision").And.Contain("DeclareBlockers").And.Contain("or more creatures");
        }

        using (var g = NewGame(v))
        {
            var card = Subject(g, name);
            var one = Other(g, Foe(g), first);
            var two = Other(g, Foe(g), second);
            var fought = await Fight(g, You(g), [card], (one, card), (two, card));
            fought.Blocked(one, card).Should().BeTrue($"two creatures block {name} (CR 702.111b)");
            fought.Blocked(two, card).Should().BeTrue();
            fought.Refused.Should().BeEmpty();
        }
    }

    /// <summary>CR 702.3b — it cannot attack; it blocks.</summary>
    private static async Task Defender(string name, Variant v)
    {
        using (var g = NewGame(v))
        {
            var card = Subject(g, name);
            var bears = Other(g, You(g), "Grizzly Bears");
            var fought = await Fight(g, You(g), [card, bears]);
            fought.Attacked(card).Should().BeFalse($"{name} has defender: it cannot attack (CR 702.3b)");
            fought.Attacked(bears).Should().BeTrue("Grizzly Bears beside it attacks");
            card.IsTapped.Should().BeFalse();
            fought.Refused.Should().ContainSingle().Which.Should()
                .Contain($"{You(g).Name} answered a decision").And.Contain("DeclareAttackers").And.Contain($"{name} can't attack");
        }

        if (CanBlock(name))
        {
            using var g = NewGame(v);
            var card = Subject(g, name);
            var bears = Other(g, Foe(g), "Grizzly Bears");
            var fought = await Fight(g, Foe(g), [bears], (card, bears));
            fought.Blocked(card, bears).Should().BeTrue($"{name} has defender: it still blocks (CR 702.3b)");
            fought.Refused.Should().BeEmpty();
        }
    }

    // ── the game ────────────────────────────────────────────────────────

    private static readonly string[] Library = ["Wastes", "Wastes", "Wastes"];

    internal static TestGame NewGame(Variant v = Variant.Plain) => Table.New(v, Library);

    private static Player You(TestGame g) => Table.Of(g).You;

    private static Player Foe(TestGame g) => Table.Of(g).Foe;

    /// <summary>The card on your battlefield since an earlier turn.</summary>
    internal static Permanent Subject(TestGame g, string name) => Table.Of(g).Put(name);

    internal static Permanent Other(TestGame g, Player player, string name) => (Permanent)g.Place(player, name);

    /// <summary>Whether the printed card has the keyword on any line (reminder text aside).</summary>
    private static bool Prints(string name, string keyword) =>
        (EmbeddedCardRepository.Shared.GetByName(name)!.OracleText ?? "").Split('\n')
            .SelectMany(line => Reminder.Replace(line, "").Split([", ", "; "], StringSplitOptions.None))
            .Any(part => string.Equals(part.Trim(), keyword, StringComparison.OrdinalIgnoreCase));

    private static bool CanBlock(string name) =>
        !(EmbeddedCardRepository.Shared.GetByName(name)!.OracleText ?? "").Contains("can't block", StringComparison.Ordinal);

    /// <summary>Your foe's 1/1 creatures that can block the card: with flying when
    /// it has flying, two when it has menace.</summary>
    private static List<Permanent> Small(TestGame g, string name) =>
        Enumerable.Range(0, Prints(name, "menace") ? 2 : 1)
            .Select(_ => Other(g, Foe(g), Prints(name, "flying") ? "Suntail Hawk" : "Memnite")).ToList();

    /// <summary>A creature too weak to show the keyword is given +3/+3 by its
    /// controller's Giant Growth before combat.</summary>
    private static void Strengthen(TestGame g, Permanent card, int atLeast)
    {
        if (card.GetEffectivePower() >= atLeast) return;
        var you = You(g);
        g.Place(you, "Forest");
        var growth = g.Place(you, "Giant Growth", ZoneType.Hand);
        g.Script(you).QueuePriorityAt(StepStateType.PreCombatMain, _ => new PriorityAction.CastSpell(growth, [card]));
        g.Script(you).QueueTargets([card]);
    }

    /// <summary>What one combat did, and the declarations the game refused.</summary>
    internal sealed record Fought(
        List<CreatureAttacksEvent> Attacks, List<CreatureBlocksEvent> Blocks, List<CombatDamageDealtEvent> Damage,
        IReadOnlyList<string> Refused)
    {
        public bool Attacked(Permanent creature) => Attacks.Any(a => ReferenceEquals(a.Attacker, creature));

        public bool Blocked(Permanent blocker, Permanent attacker) =>
            Blocks.Any(b => ReferenceEquals(b.Blocker, blocker) && ReferenceEquals(b.BlockedAttacker, attacker));

        public int DealtBy(Permanent source, object target) => Damage
            .Where(d => ReferenceEquals(d.Source, source) && (ReferenceEquals(d.TargetCard, target) || ReferenceEquals(d.TargetPlayer, target)))
            .Sum(d => d.Amount);
    }

    /// <summary>One turn of <paramref name="attacker"/>'s: the creatures are
    /// declared as attackers and the blocks as blocks. A declaration the
    /// rules do not allow is refused by the game and reported
    /// (<see cref="Fought.Refused"/>; CR 508.1, 509.1).</summary>
    internal static async Task<Fought> Fight(
        TestGame g, Player attacker, IReadOnlyList<Permanent> attackers, params (Permanent Blocker, Permanent Attacker)[] blocks)
    {
        var defender = attacker == You(g) ? Foe(g) : You(g);
        var attacks = g.Record<CreatureAttacksEvent>();
        var blocked = g.Record<CreatureBlocksEvent>();
        var damage = g.Record<CombatDamageDealtEvent>();
        // With no attackers named, the caller declares them during the turn.
        if (attackers.Count > 0)
            g.Script(attacker).QueueAttackers(new CombatPlan(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList()));
        g.Script(defender).QueueBlockers(new BlockPlan(blocks.Select(b => new BlockerDeclaration(b.Blocker, b.Attacker)).ToList()));
        // A scripted seat's refused declaration is a fault (CR 508.1, 509.1).
        using var faults = Majik.Core.Game.EngineDiagnostics.Collect();
        await g.RunTurnAsync(attacker);
        foreach (var bystander in Table.Of(g).Bystanders)
            damage.Should().NotContain(d => attackers.Contains(d.Source) && ReferenceEquals(d.TargetPlayer, bystander),
                "a creature deals combat damage to the player it attacks and no other (CR 510.1b)");
        return new Fought(attacks, blocked, damage, faults.Faults.Select(x => $"{x.Context}: {x.Exception.Message}").ToList());
    }

    private static readonly Dictionary<char, string> BasicFor = new()
    {
        ['W'] = "Plains", ['U'] = "Island", ['B'] = "Swamp", ['R'] = "Mountain", ['G'] = "Forest", ['C'] = "Wastes",
    };

    /// <summary>Basic lands that pay a printed mana cost: one for each
    /// coloured symbol (the first colour of a hybrid one), a Wastes for each
    /// generic mana.</summary>
    private static IEnumerable<string> LandsFor(string? cost)
    {
        foreach (Match symbol in Regex.Matches(cost ?? "", @"\{([^}]+)\}"))
        {
            var s = symbol.Groups[1].Value;
            if (int.TryParse(s, out var generic))
                for (var i = 0; i < generic; i++) yield return "Wastes";
            else if (s != "X")
                yield return BasicFor[s.First(BasicFor.ContainsKey)];
        }
    }
}
