using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4415 — "can't cast" lines in a real game. A static restriction applies
/// while its permanent is on the battlefield and ends when it leaves
/// (CR 101.2, 611.3a); "your opponents" and "each player" are scoped as
/// printed; a restriction reads the spell as it is cast (CR 601.3e, 709.3a,
/// 709.4d). A "this turn" restriction ends with the turn (CR 514.2). Every
/// permanent is cast from hand, the way a game puts it there.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CastingRestrictionsInAGameTests
{
    /// <summary>Lands for any of the pieces ({9} included).</summary>
    private static readonly string[] AliceLands =
    [
        "Plains", "Plains", "Plains", "Forest", "Forest", "Mountain", "Mountain", "Island", "Island",
    ];

    private static readonly string[] BobLands =
    [
        "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Plains", "Plains", "Plains", "Plains", "Forest", "Forest", "Island", "Island",
    ];

    /// <summary>What a seat could cast at one priority: card name (a split
    /// card goes by its left half) to the cast option ids offered.</summary>
    private sealed class Offers(Dictionary<string, List<string>> byName)
    {
        public bool Has(string name) => byName.ContainsKey(name);
        public IReadOnlyList<string> Of(string name) => byName.GetValueOrDefault(name) ?? [];

        public static Offers From(LiveTable t, LegalActionsDto legal)
        {
            var cards = new[] { t.Alice, t.Bob }
                .SelectMany(p => p.Zones.Hand.GetCards().Concat(p.Zones.Graveyard.GetCards()))
                .ToDictionary(c => c.InstanceId, c => Majik.Core.Game.SplitCards.PrintedName(c));
            var byName = new Dictionary<string, List<string>>();
            void Add(Guid id, string? option)
            {
                if (!cards.TryGetValue(id, out var name)) return;
                var list = byName.TryGetValue(name, out var l) ? l : byName[name] = new List<string>();
                if (option is not null) list.Add(option);
            }
            foreach (var id in legal.CastableCardIds) Add(id, null);
            foreach (var o in legal.CastOptions ?? []) Add(o.CardInstanceId, o.Id);
            return new Offers(byName);
        }
    }

    private sealed record Seen(LiveTable Table, Offers Alice, Offers Bob);

    /// <summary>Alice casts <paramref name="piece"/> in her first main phase;
    /// returns what she is offered with it on the battlefield and what Bob is
    /// offered in his main phase.</summary>
    private static async Task<Seen> AfterCasting(
        string piece, Seat alice, Seat bob, params string[] names)
    {
        var t = LiveTable.Create(
            alice with { Hand = [piece, .. alice.Hand ?? []], Battlefield = [.. AliceLands, .. alice.Battlefield ?? []] },
            bob with { Battlefield = [.. BobLands, .. bob.Battlefield ?? []] });
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        t.PreferNames.AddRange(names);
        Offers? mine = null, his = null;
        var cast = false;

        await t.RunAsync(p =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (card.Zone == ZoneType.Battlefield) mine ??= Offers.From(t, p.LegalActions!);
            return null;
        }, p =>
        {
            if (his is null && !t.AliceTurn && t.IsMain && t.StackCount == 0) his = Offers.From(t, p.LegalActions!);
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Battlefield, "Alice cast it");
        mine.Should().NotBeNull("Alice kept priority");
        his.Should().NotBeNull("Bob got a main phase");
        return new Seen(t, mine!, his!);
    }

    // ── Void Winnower ───────────────────────────────────────────────────

    private static readonly string[] Nine = ["Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes"];

    [Fact]
    public async Task VoidWinnower_StopsTheOpponentsEvenManaValueSpells_NotItsControllers()
    {
        var seen = await AfterCasting("Void Winnower",
            new Seat(Hand: ["Memnite"], Battlefield: Nine),
            new Seat(Hand: ["Memnite", "Grizzly Bears", "Lightning Bolt"]));

        seen.Bob.Has("Lightning Bolt").Should().BeTrue("mana value 1 is odd");
        seen.Bob.Has("Grizzly Bears").Should().BeFalse("mana value 2 is even");
        seen.Bob.Has("Memnite").Should().BeFalse("zero is even");
        seen.Alice.Has("Memnite").Should().BeTrue("\"your opponents\": not Void Winnower's controller");
    }

    [Fact]
    public async Task VoidWinnower_ReadsTheManaValueOfTheHalfBeingCast()
    {
        var seen = await AfterCasting("Void Winnower",
            new Seat(Battlefield: [.. Nine, "Memnite", "Glorious Anthem"]),
            new Seat(Hand: ["Wear // Tear"]));

        // Wear {1}{R} is 2; Tear {W} is 1; fused they are 3 (CR 709.3a, 709.4d).
        seen.Bob.Of("Wear").Should().BeEquivalentTo("split-right", "fuse");
    }

    [Fact]
    public async Task VoidWinnower_OpponentsCannotBlockWithEvenManaValueCreatures()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Void Winnower"], Battlefield: Nine),
            new Seat(Battlefield: ["Grizzly Bears", "Savannah Lions"]));
        var winnower = t.In(t.Alice, ZoneType.Hand, "Void Winnower");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var lions = t.In(t.Bob, ZoneType.Battlefield, "Savannah Lions");
        t.Attack.Add(winnower.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(winnower)), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        var block = t.Prompts.FirstOrDefault(p => p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        block.Should().NotBeNull("Void Winnower attacked on turn 3");
        IReadOnlyList<Guid> CanBlock(ICard c) =>
            block!.BlockOptions?.FirstOrDefault(o => o.BlockerId == c.InstanceId)?.AttackerIds ?? Array.Empty<Guid>();
        CanBlock(lions).Should().Contain(winnower.InstanceId, "mana value 1 is odd");
        CanBlock(bears).Should().NotContain(winnower.InstanceId, "mana value 2 is even (CR 509.1b)");
    }

    [Theory]
    [InlineData(1, false)] // {X}{W} with X = 1 is 2: even
    [InlineData(2, true)]  // 3: odd
    public async Task VoidWinnower_ReadsTheAnnouncedXOfTheSpell(int x, bool legal)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Void Winnower"], Battlefield: Nine),
            new Seat(Hand: ["Secure the Wastes"], Battlefield: BobLands));
        var winnower = t.In(t.Alice, ZoneType.Hand, "Void Winnower");
        var secure = t.In(t.Bob, ZoneType.Hand, "Secure the Wastes");
        var tried = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(winnower)), p =>
        {
            if (tried || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            tried = true;
            return LiveTable.Cast(secure, x);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        tried.Should().BeTrue("Bob got a main phase");
        secure.Zone.Should().Be(legal ? ZoneType.Graveyard : ZoneType.Hand, "an illegal cast is reversed (CR 601.2e)");
        t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped)
            .Should().Be(legal ? x + 1 : 0, "nothing is paid for a reversed cast");
    }

    // ── Gaddock Teeg ────────────────────────────────────────────────────

    [Fact]
    public async Task GaddockTeeg_StopsEveryPlayersBigAndXNoncreatureSpells()
    {
        var seen = await AfterCasting("Gaddock Teeg",
            new Seat(Hand: ["Day of Judgment", "Shock"]),
            new Seat(Hand: ["Day of Judgment", "Fireball", "Serra Angel", "Lightning Bolt"]));

        seen.Bob.Has("Day of Judgment").Should().BeFalse("noncreature, mana value 4");
        seen.Bob.Has("Fireball").Should().BeFalse("noncreature with {X} in its cost");
        seen.Bob.Has("Serra Angel").Should().BeTrue("a creature spell");
        seen.Bob.Has("Lightning Bolt").Should().BeTrue("mana value 1");
        seen.Alice.Has("Day of Judgment").Should().BeFalse("no player: Gaddock Teeg's controller too");
        seen.Alice.Has("Shock").Should().BeTrue();
    }

    [Fact]
    public async Task GaddockTeeg_ReadsTheHalfBeingCast()
    {
        var seen = await AfterCasting("Gaddock Teeg",
            new Seat(),
            new Seat(Hand: ["Beck // Call"]));

        // Beck {G}{U} is 2; Call {4}{W}{U} is 6; fused they are 8 (CR 709.3a, 709.4d).
        seen.Bob.Of("Beck").Should().Equal("split-left");
    }

    // ── Drannith Magistrate, Grafdigger's Cage: cast zones ──────────────

    [Fact]
    public async Task DrannithMagistrate_OpponentsCastOnlyFromHand_ItsControllerFromAnywhere()
    {
        var seen = await AfterCasting("Drannith Magistrate",
            new Seat(Graveyard: ["Think Twice"]),
            new Seat(Hand: ["Lightning Bolt"], Graveyard: ["Think Twice"]));

        seen.Bob.Has("Lightning Bolt").Should().BeTrue("from his hand");
        seen.Bob.Has("Think Twice").Should().BeFalse("flashback casts from the graveyard");
        seen.Alice.Has("Think Twice").Should().BeTrue("\"your opponents\"");
    }

    [Fact]
    public async Task GrafdiggersCage_NobodyCastsFromAGraveyard()
    {
        var seen = await AfterCasting("Grafdigger's Cage",
            new Seat(Graveyard: ["Think Twice"]),
            new Seat(Hand: ["Lightning Bolt"], Graveyard: ["Think Twice"]));

        seen.Bob.Has("Lightning Bolt").Should().BeTrue();
        seen.Bob.Has("Think Twice").Should().BeFalse();
        seen.Alice.Has("Think Twice").Should().BeFalse("players: both of them");
    }

    // ── Sanctum Prelate ─────────────────────────────────────────────────

    [Theory]
    [InlineData("1", false, true)]
    [InlineData("2", true, false)]
    public async Task SanctumPrelate_AsksForANumber_AndStopsNoncreatureSpellsOfThatManaValue(
        string number, bool bolt, bool doomBlade)
    {
        var seen = await AfterCasting("Sanctum Prelate",
            new Seat(Hand: ["Shock"]),
            new Seat(Hand: ["Lightning Bolt", "Doom Blade", "Savannah Lions", "Grizzly Bears"], Battlefield: ["Memnite"]),
            number);

        seen.Table.Prompts.Should().Contain(p => p.PlayerId == seen.Table.Alice.Id
            && p.ChoiceOptions != null && p.ChoiceOptions.Any(o => o.Label == "0") && p.ChoiceOptions.Any(o => o.Label == number),
            "CR 614.12: as it enters, its controller chooses a number");
        seen.Bob.Has("Lightning Bolt").Should().Be(bolt);
        seen.Bob.Has("Doom Blade").Should().Be(doomBlade);
        seen.Bob.Has("Savannah Lions").Should().BeTrue("a creature spell");
        seen.Bob.Has("Grizzly Bears").Should().BeTrue("a creature spell");
        seen.Alice.Has("Shock").Should().Be(bolt, "no player: its controller too");
    }

    // ── Ethersworn Canonist, Eidolon of Rhetoric: per-turn counts ───────

    /// <summary>Alice casts <paramref name="piece"/>; on his turn Bob casts
    /// <paramref name="first"/>. Returns his offers before it, after it, and at
    /// his first priority on Alice's next turn.</summary>
    private static async Task<(Seen Seen, Offers Before, Offers After, Offers NextTurn)> BobCastsOne(
        string piece, string first, string[] bobHand)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [piece, "Memnite", "Shock"], Battlefield: AliceLands),
            new Seat(Hand: [first, .. bobHand], Battlefield: BobLands));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var spell = t.In(t.Bob, ZoneType.Hand, first);
        Offers? mine = null, before = null, after = null, next = null;
        var cast = false;

        await t.RunAsync(p =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (card.Zone == ZoneType.Battlefield) mine ??= Offers.From(t, p.LegalActions!);
            return null;
        }, p =>
        {
            if (t.StackCount > 0) return null;
            if (!t.AliceTurn && t.IsMain)
            {
                if (spell.Zone == ZoneType.Hand && before is null)
                {
                    before = Offers.From(t, p.LegalActions!);
                    return LiveTable.Cast(spell);
                }
                after ??= Offers.From(t, p.LegalActions!);
            }
            else if (t.AliceTurn && after is not null)
            {
                next ??= Offers.From(t, p.LegalActions!);
            }
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        next.Should().NotBeNull("the game reached Alice's second turn");
        return (new Seen(t, mine!, before!), before!, after!, next!);
    }

    [Fact]
    public async Task EtherswornCanonist_AfterANonartifactSpell_OnlyArtifactSpells_UntilTheTurnEnds()
    {
        var (seen, before, after, next) = await BobCastsOne("Ethersworn Canonist", "Lightning Bolt", ["Shock", "Memnite"]);

        before.Has("Shock").Should().BeTrue();
        after.Has("Shock").Should().BeFalse("a nonartifact spell has been cast this turn");
        after.Has("Memnite").Should().BeTrue("an artifact spell is never stopped");
        next.Has("Shock").Should().BeTrue("the count is per turn");
        seen.Alice.Has("Shock").Should().BeTrue("Canonist is itself an artifact spell");
    }

    [Fact]
    public async Task EidolonOfRhetoric_OneSpellEachTurn_ForEveryPlayer()
    {
        var (seen, before, after, next) = await BobCastsOne("Eidolon of Rhetoric", "Lightning Bolt", ["Shock"]);

        before.Has("Shock").Should().BeTrue();
        after.Has("Shock").Should().BeFalse("Bob has cast one spell this turn");
        next.Has("Shock").Should().BeTrue("each turn");
        seen.Alice.Has("Memnite").Should().BeFalse("Eidolon was Alice's one spell this turn");
        seen.Alice.Has("Shock").Should().BeFalse();
    }

    /// <summary>The counts are of this turn's spells, also when nothing that
    /// reads them was on the battlefield as the turn began.</summary>
    [Theory]
    [InlineData("Ethersworn Canonist")]
    [InlineData("Eidolon of Rhetoric")]
    public async Task ASpellFromAnEarlierTurn_DoesNotCount(string piece)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [piece, "Shock", "Lightning Bolt"], Battlefield: AliceLands),
            new Seat(Battlefield: BobLands));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        bool? boltOffered = null;

        await t.RunAsync(p =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (shock.Zone == ZoneType.Hand) return LiveTable.Cast(shock);
            if (!t.BobHadATurn) return null;
            if (card.Zone == ZoneType.Hand) return LiveTable.Cast(card);
            boltOffered ??= p.LegalActions!.CastableCardIds.Contains(bolt.InstanceId);
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Battlefield);
        // Canonist is an artifact spell, so one nonartifact spell is still hers
        // (the turn-1 Shock is forgotten); Eidolon was her one spell of this turn.
        boltOffered.Should().Be(piece == "Ethersworn Canonist");
    }

    /// <summary>The count is the whole turn's: a spell cast before the Canonist
    /// entered counts (the Canonist itself, an artifact spell, does not).</summary>
    [Fact]
    public async Task EtherswornCanonist_CountsASpellCastEarlierThisTurn_BeforeItEntered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ethersworn Canonist", "Shock", "Lightning Bolt"], Battlefield: AliceLands),
            new Seat(Battlefield: BobLands));
        var canonist = t.In(t.Alice, ZoneType.Hand, "Ethersworn Canonist");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        bool? boltOffered = null;

        await t.RunAsync(p =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (shock.Zone == ZoneType.Hand) return LiveTable.Cast(shock);
            if (canonist.Zone == ZoneType.Hand) return LiveTable.Cast(canonist);
            boltOffered ??= p.LegalActions!.CastableCardIds.Contains(bolt.InstanceId);
            return null;
        });

        t.Problems.Should().BeEmpty();
        canonist.Zone.Should().Be(ZoneType.Battlefield);
        boltOffered.Should().BeFalse("Shock was her nonartifact spell this turn");
    }

    // ── Grafdigger's Cage: the other line; Drannith: exile ──────────────

    [Fact]
    public async Task GrafdiggersCage_ACreatureCardInAGraveyardDoesNotEnterTheBattlefield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grafdigger's Cage", "Persist"], Battlefield: [.. AliceLands, "Swamp"], Graveyard: ["Craw Wurm"]),
            new Seat());
        var cage = t.In(t.Alice, ZoneType.Hand, "Grafdigger's Cage");
        var persist = t.In(t.Alice, ZoneType.Hand, "Persist");
        var wurm = t.In(t.Alice, ZoneType.Graveyard, "Craw Wurm");
        t.PreferTargets.Add(wurm.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cage), () => LiveTable.Cast(persist)));

        t.Problems.Should().BeEmpty();
        cage.Zone.Should().Be(ZoneType.Battlefield);
        persist.Zone.Should().Be(ZoneType.Graveyard, "Persist was cast and resolved");
        wurm.Zone.Should().Be(ZoneType.Graveyard, "it can't enter the battlefield");
    }

    [Theory]
    [InlineData("Drannith Magistrate", false)]
    [InlineData("Memnite", true)] // no restriction: the creature is offered
    public async Task DrannithMagistrate_StopsTheCreatureCastOfAnAdventureFromExile(string piece, bool offered)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [piece], Battlefield: AliceLands),
            new Seat(Hand: ["Bonecrusher Giant"], Battlefield: BobLands));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var giant = t.In(t.Bob, ZoneType.Hand, "Bonecrusher Giant");
        t.PreferTargets.Add(t.Alice.Id);
        var sent = false;
        bool? after = null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!sent) { sent = true; return new CastSpellCommand(giant.InstanceId, Array.Empty<Guid>(), null, null, "adventure"); }
            if (giant.Zone == ZoneType.Exile)
            {
                after ??= p.LegalActions!.CastableCardIds.Contains(giant.InstanceId)
                    || (p.LegalActions.CastOptions ?? []).Any(o => o.CardInstanceId == giant.InstanceId);
            }
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        after.Should().Be(offered, "casting it from exile is not casting from hand");
    }

    // ── Voice of Victory ────────────────────────────────────────────────

    [Fact]
    public async Task VoiceOfVictory_OpponentsCannotCastDuringItsControllersTurns_FromTheMomentItEnters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Voice of Victory", "Shock"], Battlefield: AliceLands),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: BobLands));
        var voice = t.In(t.Alice, ZoneType.Hand, "Voice of Victory");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var bobOffered = new List<(bool AliceTurn, bool Bolt)>();
        var aliceOffered = new List<bool>();
        var cast = false;

        await t.RunAsync(p =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (!cast) { cast = true; return LiveTable.Cast(voice); }
            if (voice.Zone == ZoneType.Battlefield) aliceOffered.Add(p.LegalActions!.CastableCardIds.Contains(shock.InstanceId));
            return null;
        }, p =>
        {
            if (voice.Zone == ZoneType.Battlefield && p.LegalActions is { } legal)
                bobOffered.Add((t.AliceTurn, legal.CastableCardIds.Contains(bolt.InstanceId)));
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        bobOffered.Where(o => o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => !o.Bolt, "during Alice's turns");
        bobOffered.Where(o => !o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => o.Bolt, "during his own turn");
        aliceOffered.Should().NotBeEmpty().And.OnlyContain(o => o);
    }

    // ── Leaving the battlefield (CR 611.3a) ─────────────────────────────

    [Theory]
    [InlineData("Void Winnower", "Murder", "Memnite")] // Murder is odd
    [InlineData("Gaddock Teeg", "Doom Blade", "Day of Judgment")]
    [InlineData("Drannith Magistrate", "Doom Blade", "Think Twice")]
    [InlineData("Sanctum Prelate", "Doom Blade", "Lightning Bolt")]
    [InlineData("Eidolon of Rhetoric", "Doom Blade", "Lightning Bolt")]
    [InlineData("Ethersworn Canonist", "Smelt", "Lightning Bolt")]
    [InlineData("Grafdigger's Cage", "Smelt", "Think Twice")]
    public async Task WhenItLeavesTheBattlefield_TheRestrictionEnds(string piece, string removal, string stopped)
    {
        var inGraveyard = stopped == "Think Twice";
        var t = LiveTable.Create(
            new Seat(Hand: [piece], Battlefield: [.. AliceLands, .. piece == "Void Winnower" ? Nine : []]),
            new Seat(Hand: inGraveyard ? [removal] : [removal, stopped], Graveyard: inGraveyard ? [stopped] : [],
                Battlefield: BobLands));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var kill = t.In(t.Bob, ZoneType.Hand, removal);
        var spell = t.In(t.Bob, inGraveyard ? ZoneType.Graveyard : ZoneType.Hand, stopped);
        t.PreferTargets.Add(card.InstanceId);
        t.PreferNames.Add("1");
        bool Offered(PromptDto p) => p.LegalActions!.CastableCardIds.Contains(spell.InstanceId)
            || (p.LegalActions.CastOptions ?? []).Any(o => o.CardInstanceId == spell.InstanceId);
        bool? after = null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (card.Zone == ZoneType.Battlefield && kill.Zone == ZoneType.Hand) return LiveTable.Cast(kill);
            if (card.Zone == ZoneType.Graveyard) after ??= Offered(p);
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Graveyard, "Bob removed it");
        after.Should().BeTrue($"{stopped} is castable again once {piece} has left");
    }

    // ── Casts the offer list never shows (CR 601.3) ─────────────────────

    /// <summary>A cascaded spell is cast from exile, during the resolution of
    /// the turn's first spell.</summary>
    [Theory]
    [InlineData("Drannith Magistrate", false)]
    [InlineData("Eidolon of Rhetoric", false)]
    [InlineData("Grafdigger's Cage", true)]
    public async Task ACascadedSpell_ObeysTheRestriction(string piece, bool cast)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [piece], Battlefield: AliceLands),
            new Seat(Hand: ["Bloodbraid Elf"], Library: ["Lightning Bolt"], Battlefield: BobLands));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var elf = t.In(t.Bob, ZoneType.Hand, "Bloodbraid Elf");
        var bolt = t.In(t.Bob, ZoneType.Library, "Lightning Bolt");
        var sent = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), _ =>
        {
            if (sent || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return LiveTable.Cast(elf);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        elf.Zone.Should().Be(ZoneType.Battlefield);
        bolt.Zone.Should().Be(cast ? ZoneType.Graveyard : ZoneType.Library);
    }

    // ── "This turn" restrictions end with the turn (CR 514.2) ───────────

    [Fact]
    public async Task RenderSilent_TheCounteredSpellsControllerCannotCastForTheRestOfTheTurnOnly()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Render Silent"], Battlefield: AliceLands),
            new Seat(Hand: ["Lightning Bolt", "Shock"], Battlefield: BobLands));
        var silent = t.In(t.Alice, ZoneType.Hand, "Render Silent");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Bob, ZoneType.Hand, "Shock");
        var offered = new List<(bool AliceTurn, bool Shock)>();
        var sent = false;

        await t.RunAsync(p =>
        {
            if (silent.Zone == ZoneType.Hand && !t.AliceTurn && bolt.Zone == ZoneType.Stack)
            {
                t.PreferTargets.Add(t.Facade.LiveStack.GetAll().OfType<Majik.Core.Spells.ISpell>().First().Id);
                return LiveTable.Cast(silent);
            }
            return null;
        }, p =>
        {
            if (!sent && !t.AliceTurn && t.IsMain && t.StackCount == 0) { sent = true; return LiveTable.Cast(bolt); }
            if (silent.Zone == ZoneType.Graveyard && p.LegalActions is { } legal)
                offered.Add((t.AliceTurn, legal.CastableCardIds.Contains(shock.InstanceId)));
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard, "it was countered");
        offered.Where(o => !o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => !o.Shock);
        offered.Where(o => o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => o.Shock, "the next turn");
    }

    [Fact]
    public async Task OrimsChant_TheTargetCannotCastThisTurnOnly()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Orim's Chant"], Battlefield: AliceLands),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: BobLands));
        var chant = t.In(t.Alice, ZoneType.Hand, "Orim's Chant");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var offered = new List<(bool AliceTurn, bool Bolt)>();
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(chant)), p =>
        {
            if (chant.Zone == ZoneType.Graveyard && p.LegalActions is { } legal)
                offered.Add((t.AliceTurn, legal.CastableCardIds.Contains(bolt.InstanceId)));
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        offered.Where(o => o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => !o.Bolt);
        offered.Where(o => !o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => o.Bolt, "the turn Orim's Chant named is over");
    }

    [Fact]
    public async Task RangerCaptainOfEos_NoncreatureSpellsAreStoppedThisTurnOnly()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ranger-Captain of Eos"], Battlefield: AliceLands),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: BobLands));
        var captain = t.In(t.Alice, ZoneType.Hand, "Ranger-Captain of Eos");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var offered = new List<(bool AliceTurn, bool Bolt)>();
        var cast = false;
        var activated = false;

        await t.RunAsync(p =>
        {
            if (t.StackCount > 0 || !t.AliceTurn || !t.IsMain) return null;
            if (!cast) { cast = true; return LiveTable.Cast(captain); }
            if (activated || captain.Zone != ZoneType.Battlefield) return null;
            var sacrifice = p.LegalActions!.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == captain.InstanceId);
            if (sacrifice is null) return null;
            activated = true;
            return new ActivateAbilityCommand(sacrifice.PermanentInstanceId, sacrifice.AbilityId);
        }, p =>
        {
            if (activated && t.StackCount == 0 && p.LegalActions is { } legal)
                offered.Add((t.AliceTurn, legal.CastableCardIds.Contains(bolt.InstanceId)));
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        offered.Where(o => o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => !o.Bolt);
        offered.Where(o => !o.AliceTurn).Should().NotBeEmpty().And.OnlyContain(o => o.Bolt, "\"this turn\" is over");
    }
}
