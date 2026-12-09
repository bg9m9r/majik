using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Api.Tests.Families;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// majik.project#124 — the cards of the two bot Commander decks (Aurelia, the
/// Warleader; Tasigur, the Golden Fang) whose lines no family proves: each
/// printed line is played in a real game here.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CommanderDeckCardsInAGameTests
{
    private static readonly string[] Lands = ["Wastes", "Wastes", "Wastes"];

    private static string Mana(string name) =>
        SpellLines.Mana(Majik.Core.CardData.EmbeddedCardRepository.Shared.GetByName(name)!.ManaCost);

    private static Card InHand(TestGame g, string name)
    {
        var card = g.Place(g.Alice, name, ZoneType.Hand);
        g.AddMana(g.Alice, Mana(name));
        return card;
    }

    // ── "{T}: Add one mana of any color in your commander's color identity." ──

    private static TestGame CommanderGame(string alice, string bob = "Tasigur, the Golden Fang") =>
        new(format: Majik.Core.Rules.GameFormat.Commander, alice: new(Commanders: [alice]), bob: new(Commanders: [bob]));

    private static ManaAbility Adds(ICard card, string colour) =>
        card.Abilities.OfType<ManaAbility>().Single(a => a.ManaGenerated == ManaCost.Parse(colour));

    /// <summary>CR 903.4, 605.1a — it adds one mana of a colour in the colour
    /// identity of its controller's commander, and of no other colour.</summary>
    [Theory]
    [Validates("Command Tower", 1)]
    [Validates("Arcane Signet", 1)]
    [InlineData("Command Tower", "Aurelia, the Warleader", "RW")]
    [InlineData("Command Tower", "Tasigur, the Golden Fang", "UBG")]
    [InlineData("Arcane Signet", "Aurelia, the Warleader", "RW")]
    [InlineData("Arcane Signet", "Tasigur, the Golden Fang", "UBG")]
    public async Task ItAddsOneManaOfAColourOfItsControllersCommandersIdentity_AndOfNoOther(string name, string commander, string identity)
    {
        foreach (var colour in "WUBRG".Select(c => c.ToString()))
        {
            using var game = CommanderGame(commander);
            var card = (Permanent)game.Place(game.Alice, name);
            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, Adds(card, colour)));
            if (identity.Contains(colour, StringComparison.Ordinal))
            {
                game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse(colour)),
                    $"{{{colour}}} is in {commander}'s colour identity: {name} adds exactly one (CR 903.4)");
                card.IsTapped.Should().BeTrue("{T} is the cost (CR 107.5)");
                game.Services.Stack.GetAll().Should().BeEmpty("a mana ability does not use the stack (CR 605.3b)");
            }
            else
            {
                game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{{{colour}}} is not in {commander}'s colour identity: {name} cannot add it");
                card.IsTapped.Should().BeFalse();
            }
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((40, 40));
        }
    }

    /// <summary>The identity is its controller's commander's, not its
    /// owner's opponent's: across the table the same card adds other colours.</summary>
    [Theory]
    [Validates("Command Tower", 1)]
    [Validates("Arcane Signet", 1)]
    [InlineData("Command Tower")]
    [InlineData("Arcane Signet")]
    public async Task EachPlayersCopy_ReadsThatPlayersCommander(string name)
    {
        using var game = CommanderGame("Aurelia, the Warleader");
        var alices = (Permanent)game.Place(game.Alice, name);
        var bobs = (Permanent)game.Place(game.Bob, name);
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(alices, Adds(alices, "R")));
        await game.ActAsync(game.Bob, new PriorityAction.ActivateManaAbility(bobs, Adds(bobs, "R")));
        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("R")));
        game.Bob.ManaPool.IsEmpty.Should().BeTrue("red is not in Tasigur's colour identity");
        await game.ActAsync(game.Bob, new PriorityAction.ActivateManaAbility(bobs, Adds(bobs, "U")));
        game.Bob.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("U")));
    }

    /// <summary>CR 106.5, 903.4f — with no commander the colours are
    /// undefined and no mana is produced; the same with a commander that has
    /// no colour in its identity.</summary>
    [Theory]
    [Validates("Command Tower", 1)]
    [Validates("Arcane Signet", 1)]
    [InlineData("Command Tower")]
    [InlineData("Arcane Signet")]
    public async Task WithNoCommander_OrAColourlessOne_ItAddsNoMana(string name)
    {
        foreach (var colourless in new[] { false, true })
        {
            foreach (var colour in "WUBRG".Select(c => c.ToString()))
            {
                using var game = colourless ? CommanderGame("Kozilek, the Great Distortion") : new TestGame();
                var card = (Permanent)game.Place(game.Alice, name);
                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, Adds(card, colour)));
                game.Alice.ManaPool.IsEmpty.Should().BeTrue(colourless
                    ? "a colourless commander's identity has no colour (CR 903.4, 106.5)"
                    : "a player with no commander has no commander's colour identity (CR 903.4f, 106.5)");
                card.IsTapped.Should().BeFalse();
            }
        }
    }

    /// <summary>The mana pays for a spell of the commander's colours and for none of another colour.</summary>
    [Theory]
    [Validates("Command Tower", 1)]
    [Validates("Arcane Signet", 1)]
    [InlineData("Command Tower")]
    [InlineData("Arcane Signet")]
    public async Task ItsMana_PaysForASpellOfTheCommandersColours_Only(string name)
    {
        using (var game = CommanderGame("Aurelia, the Warleader"))
        {
            game.Place(game.Alice, name);
            var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
            (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue($"{name} makes {{R}} for Aurelia's player");
            await game.ResolveAsync();
            game.Bob.LifeTotal.Should().Be(37);
        }

        using (var game = CommanderGame("Aurelia, the Warleader"))
        {
            game.Place(game.Alice, name);
            var opt = game.Place(game.Alice, "Opt", ZoneType.Hand);
            (await game.CastAsync(game.Alice, opt)).Should().BeFalse($"{name} makes no {{U}} for Aurelia's player");
            opt.Zone.Should().Be(ZoneType.Hand);
        }
    }

    // ── Aurelia, the Warleader ──────────────────────────────────────────

    /// <summary>CR 603.2, 500.8, 506.1 — the first time she attacks in a
    /// turn, her controller's creatures untap and a combat phase is added
    /// after this one; attacking in that phase adds no third.</summary>
    [Fact]
    [Validates("Aurelia, the Warleader", 2)]
    public async Task Aurelia_AttackingForTheFirstTimeInATurn_UntapsHerControllersCreatures_AndAddsOneCombatPhase()
    {
        using var game = new TestGame(alice: new(Deck: Lands), bob: new(Deck: Lands));
        var aurelia = (Permanent)game.Place(game.Alice, "Aurelia, the Warleader");
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var elves = (Permanent)game.Place(game.Alice, "Llanowar Elves");
        var theirs = (Permanent)game.Place(game.Bob, "Llanowar Elves");
        var attacks = game.Record<CreatureAttacksEvent>();
        var steps = game.Record<StepStartedEvent>();
        var untapped = game.Record<PermanentUntappedEvent>();
        var script = game.Script(game.Alice);
        // Her Elves and the opponent's are tapped for mana before combat.
        script.QueuePriorityAt(StepStateType.PreCombatMain, _ => new PriorityAction.ActivateManaAbility(elves, elves.Abilities.OfType<ManaAbility>().Single()));
        game.Script(game.Bob).QueuePriorityAt(StepStateType.PreCombatMain, _ => new PriorityAction.ActivateManaAbility(theirs, theirs.Abilities.OfType<ManaAbility>().Single()));
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(aurelia, game.Bob), new AttackerDeclaration(bears, game.Bob)]));
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(aurelia, game.Bob), new AttackerDeclaration(bears, game.Bob)]));
        var untappedBeforeCombat = 0;
        game.Services.EventBus.Subscribe<CreatureAttacksEvent>(_ => untappedBeforeCombat = Math.Max(untappedBeforeCombat, untapped.Count));

        await game.RunTurnAsync(game.Alice);

        attacks.Count(a => ReferenceEquals(a.Attacker, aurelia)).Should().Be(2, "she attacks in the first combat phase and in the additional one");
        attacks.Count(a => ReferenceEquals(a.Attacker, bears)).Should().Be(2,
            "Grizzly Bears was tapped by attacking, untapped by her ability, and attacks again (CR 506.1)");
        steps.Count(s => s.StepType == StepStateType.BeginningOfCombat).Should().Be(2,
            "only her first attack of the turn adds a combat phase: the turn has two, not three (CR 500.8)");
        game.Bob.LifeTotal.Should().Be(20 - 2 * (3 + 2), "two combat damage steps: 3 from Aurelia and 2 from the Bears each");
        untapped.Should().Contain(u => ReferenceEquals(u.Permanent, elves), "her tapped creature that did not attack untaps too: \"all creatures you control\"");
        theirs.IsTapped.Should().BeTrue("the opponent's creature is not one \"you control\"");
        untapped.Should().NotContain(u => ReferenceEquals(u.Permanent, theirs));
    }

    /// <summary>It triggers once in each turn, not once in the game.</summary>
    [Fact]
    [Validates("Aurelia, the Warleader", 2)]
    public async Task Aurelia_TriggersAgainInALaterTurn_AndNotWhenAnotherCreatureAttacksAlone()
    {
        using var game = new TestGame(alice: new(Deck: [.. Lands, .. Lands]), bob: new(Deck: Lands));
        var aurelia = (Permanent)game.Place(game.Alice, "Aurelia, the Warleader");
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var steps = game.Record<StepStartedEvent>();
        int Combats() => steps.Count(s => s.StepType == StepStateType.BeginningOfCombat);
        var script = game.Script(game.Alice);

        // Only the Bears attack: no trigger, one combat phase.
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(bears, game.Bob)]));
        await game.RunTurnAsync(game.Alice, turn: 2);
        Combats().Should().Be(1, "Aurelia did not attack: the turn has its one combat phase");
        game.Bob.LifeTotal.Should().Be(18);

        // Aurelia attacks in each of the next two turns of hers: one more phase each turn.
        foreach (var turn in new[] { 4, 6 })
        {
            script.QueueAttackers(new CombatPlan([new AttackerDeclaration(aurelia, game.Bob)]));
            script.QueueAttackers(new CombatPlan([]));
            await game.RunTurnAsync(game.Alice, turn);
        }
        Combats().Should().Be(1 + 2 + 2, "\"for the first time each turn\" is counted in each turn: each of the two turns has one more combat phase");
        game.Bob.LifeTotal.Should().Be(12);
    }

    // ── Akroma, Angel of Wrath; Baneslayer Angel ────────────────────────

    /// <summary>CR 702.9, 702.7, 702.20, 702.19, 702.10 — each keyword of the line, in the combat-keyword family's games.</summary>
    [Theory]
    [Validates("Akroma, Angel of Wrath", 1)]
    [InlineData("flying")]
    [InlineData("first strike")]
    [InlineData("vigilance")]
    [InlineData("trample")]
    [InlineData("haste")]
    [ExpectsContainedFault]
    public Task Akroma_HasEachCombatKeywordOfHerLine(string keyword) =>
        CombatKeywordLinesInAGameTests.Plays("Akroma, Angel of Wrath", keyword);

    /// <summary>CR 702.16b-f — protection from black and from red: no black
    /// or red spell targets her, damage from a red source is prevented, and
    /// a black creature cannot block her. A white spell targets her.</summary>
    [Fact]
    [Validates("Akroma, Angel of Wrath", 1)]
    [ExpectsContainedFault]
    public async Task Akroma_HasProtectionFromBlackAndFromRed()
    {
        foreach (var (spell, mana, legal) in new[] { ("Lightning Bolt", "R", false), ("Murder", "1BB", false), ("Swords to Plowshares", "W", true) })
        {
            using var game = new TestGame();
            var akroma = (Permanent)game.Place(game.Alice, "Akroma, Angel of Wrath");
            var card = game.Place(game.Bob, spell, ZoneType.Hand);
            game.AddMana(game.Bob, mana);
            game.SetTurn(game.Bob);
            (await game.CastAsync(game.Bob, card, akroma)).Should().Be(legal,
                legal ? $"{spell} is white: it targets her" : $"{spell} is black or red: she cannot be its target (CR 702.16b)");
            if (!legal) card.Zone.Should().Be(ZoneType.Hand);
        }

        // Damage from a red source that does not target is prevented (CR 702.16e).
        using (var game = new TestGame())
        {
            var akroma = (Permanent)game.Place(game.Alice, "Akroma, Angel of Wrath");
            var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
            var damage = game.Record<DamageDealtEvent>();
            var clasm = game.Place(game.Bob, "Pyroclasm", ZoneType.Hand);
            game.AddMana(game.Bob, "1R");
            game.SetTurn(game.Bob);
            (await game.CastAsync(game.Bob, clasm)).Should().BeTrue();
            await game.ResolveAsync();
            bears.Zone.Should().Be(ZoneType.Graveyard, "Pyroclasm deals 2 damage to each creature");
            damage.Should().NotContain(d => ReferenceEquals(d.TargetCard, akroma), "damage from a red source is prevented (CR 702.16e)");
            akroma.MarkedDamage.Should().Be(0);
        }

        // A black creature with flying cannot block her; a blue one can (CR 702.16f).
        using (var game = new TestGame(alice: new(Deck: Lands), bob: new(Deck: Lands)))
        {
            var akroma = (Permanent)game.Place(game.Alice, "Akroma, Angel of Wrath");
            var nighthawk = (Permanent)game.Place(game.Bob, "Vampire Nighthawk");
            var crow = (Permanent)game.Place(game.Bob, "Storm Crow");
            var blocks = game.Record<CreatureBlocksEvent>();
            game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(akroma, game.Bob)]));
            game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(nighthawk, akroma), new BlockerDeclaration(crow, akroma)]));
            await game.RunTurnAsync(game.Alice);
            blocks.Should().NotContain(b => ReferenceEquals(b.Blocker, nighthawk), "a black creature cannot block her (CR 702.16f)");
            blocks.Should().Contain(b => ReferenceEquals(b.Blocker, crow), "a blue creature with flying blocks her");
        }
    }

    /// <summary>CR 702.9, 702.7, 702.15 — each keyword of the line, in the combat-keyword family's games.</summary>
    [Theory]
    [Validates("Baneslayer Angel", 1)]
    [InlineData("flying")]
    [InlineData("first strike")]
    [InlineData("lifelink")]
    [ExpectsContainedFault]
    public Task BaneslayerAngel_HasEachCombatKeywordOfItsLine(string keyword) =>
        CombatKeywordLinesInAGameTests.Plays("Baneslayer Angel", keyword);

    /// <summary>CR 702.16 — protection from Demons and from Dragons (a
    /// quality that is a creature type): a Dragon cannot block it, a Dragon's
    /// ability cannot target it, and a Demon's combat damage to it is prevented.</summary>
    [Fact]
    [Validates("Baneslayer Angel", 1)]
    [ExpectsContainedFault]
    public async Task BaneslayerAngel_HasProtectionFromDemonsAndFromDragons()
    {
        // A Dragon with flying cannot block it; a Bird with flying can (CR 702.16f).
        using (var game = new TestGame(alice: new(Deck: Lands), bob: new(Deck: Lands)))
        {
            var angel = (Permanent)game.Place(game.Alice, "Baneslayer Angel");
            var dragon = (Permanent)game.Place(game.Bob, "Shivan Dragon");
            var crow = (Permanent)game.Place(game.Bob, "Storm Crow");
            var blocks = game.Record<CreatureBlocksEvent>();
            game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(angel, game.Bob)]));
            game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(dragon, angel), new BlockerDeclaration(crow, angel)]));
            await game.RunTurnAsync(game.Alice);
            blocks.Should().NotContain(b => ReferenceEquals(b.Blocker, dragon), "a Dragon cannot block it (CR 702.16f)");
            blocks.Should().Contain(b => ReferenceEquals(b.Blocker, crow));
        }

        // A Dragon's ability cannot target it; it targets a creature beside it (CR 702.16b).
        using (var game = new TestGame(alice: new(Deck: Lands), bob: new(Deck: Lands)))
        {
            var angel = (Permanent)game.Place(game.Alice, "Baneslayer Angel");
            var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
            var drakuseth = (Permanent)game.Place(game.Bob, "Drakuseth, Maw of Flames");
            var bob = game.Script(game.Bob);
            bob.QueueAttackers(new CombatPlan([new AttackerDeclaration(drakuseth, game.Alice)]));
            bob.QueueTargets([bears]);
            bob.QueueTargets([]); // "up to two other targets": none
            bob.QueueTargets([]);
            await game.RunTurnAsync(game.Bob);
            var offered = bob.TargetRequestsSeen.SelectMany(r => r.LegalCandidates).ToList();
            offered.Should().Contain(bears, "Drakuseth's attack trigger deals 4 damage to any target");
            offered.Should().NotContain(angel, "it cannot be the target of a Dragon's ability (CR 702.16b)");
            bears.Zone.Should().Be(ZoneType.Graveyard);
            angel.Zone.Should().Be(ZoneType.Battlefield);
            angel.MarkedDamage.Should().Be(0);
        }

        // It blocks a Demon: the Demon's combat damage to it is prevented (CR 702.16e).
        using (var game = new TestGame(alice: new(Deck: Lands), bob: new(Deck: Lands)))
        {
            var angel = (Permanent)game.Place(game.Alice, "Baneslayer Angel");
            var demon = (Permanent)game.Place(game.Bob, "Abyssal Persecutor");
            var damage = game.Record<CombatDamageDealtEvent>();
            game.Script(game.Bob).QueueAttackers(new CombatPlan([new AttackerDeclaration(demon, game.Alice)]));
            game.Script(game.Alice).QueueBlockers(new BlockPlan([new BlockerDeclaration(angel, demon)]));
            await game.RunTurnAsync(game.Bob);
            damage.Should().Contain(d => ReferenceEquals(d.Source, angel) && ReferenceEquals(d.TargetCard, demon) && d.Amount == 5);
            damage.Should().NotContain(d => ReferenceEquals(d.TargetCard, angel), "damage a Demon would deal to it is prevented (CR 702.16e)");
            angel.Zone.Should().Be(ZoneType.Battlefield, "the 6/6 Demon's damage did not reach the 5/5 Angel");
        }
    }

    // ── Lightning Helix ─────────────────────────────────────────────────

    /// <summary>CR 120.3, 119.3 — 3 damage to the target, and its controller gains 3 life.</summary>
    [Fact]
    [Validates("Lightning Helix", 1)]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task LightningHelix_DealsThreeDamageToAnyTarget_AndItsControllerGainsThreeLife()
    {
        using (var game = new TestGame())
        {
            var helix = InHand(game, "Lightning Helix");
            var damage = game.Record<DamageDealtEvent>();
            (await game.CastAsync(game.Alice, helix, game.Bob)).Should().BeTrue();
            await game.ResolveAsync();
            damage.Should().ContainSingle().Which.Should().Match<DamageDealtEvent>(d =>
                ReferenceEquals(d.SourceCard, helix) && d.TargetPlayer == game.Bob && d.Amount == 3);
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((23, 17));
            helix.Zone.Should().Be(ZoneType.Graveyard);
        }

        // A creature: lethal damage to a 3/3, and the life is still gained.
        using (var game = new TestGame())
        {
            var helix = InHand(game, "Lightning Helix");
            var giant = (Permanent)game.Place(game.Bob, "Hill Giant");
            (await game.CastAsync(game.Alice, helix, giant)).Should().BeTrue();
            await game.ResolveAsync();
            giant.Zone.Should().Be(ZoneType.Graveyard, "3 damage is lethal to a 3/3 (CR 704.5g)");
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((23, 20));
        }

        // A planeswalker loses 3 loyalty (CR 120.3c).
        using (var game = new TestGame())
        {
            var helix = InHand(game, "Lightning Helix");
            var karn = (Permanent)await game.EnterAsync(game.Bob, "Karn Liberated");
            (await game.CastAsync(game.Alice, helix, karn)).Should().BeTrue();
            await game.ResolveAsync();
            karn.GetEffectiveLoyalty().Should().Be(3);
            game.Alice.LifeTotal.Should().Be(23);
        }

        // Its own caster: 3 damage and 3 life.
        using (var game = new TestGame())
        {
            var helix = InHand(game, "Lightning Helix");
            var changes = game.Record<LifeChangedEvent>();
            (await game.CastAsync(game.Alice, helix, game.Alice)).Should().BeTrue();
            await game.ResolveAsync();
            game.Alice.LifeTotal.Should().Be(20);
            changes.Should().HaveCount(2, "the life is lost to the damage and then gained");
        }

        // A land is no target (CR 115.4).
        using (var game = new TestGame())
        {
            var helix = InHand(game, "Lightning Helix");
            var forest = game.Place(game.Bob, "Forest");
            (await game.CastAsync(game.Alice, helix, forest)).Should().BeFalse();
            game.Alice.LifeTotal.Should().Be(20, "a spell that is not cast gains no life");
        }
    }

    // ── Beast Within ────────────────────────────────────────────────────

    /// <summary>CR 701.8, 111.1 — the permanent is destroyed and its
    /// controller, not the caster, creates a 3/3 green Beast.</summary>
    [Theory]
    [Validates("Beast Within", 1)]
    [InlineData("Forest", false)]
    [InlineData("Grizzly Bears", false)]
    [InlineData("Lotus Petal", false)]
    [InlineData("Seal of Fire", false)]
    [InlineData("Forest", true)]
    public async Task BeastWithin_DestroysTheTargetPermanent_AndItsControllerCreatesABeast(string permanent, bool own)
    {
        using var game = new TestGame();
        var beast = InHand(game, "Beast Within");
        var controller = own ? game.Alice : game.Bob;
        var other = own ? game.Bob : game.Alice;
        var target = (Permanent)game.Place(controller, permanent);
        (await game.CastAsync(game.Alice, beast, target)).Should().BeTrue($"{permanent} is a permanent");
        await game.ResolveAsync();

        target.Zone.Should().Be(ZoneType.Graveyard, "the target is destroyed (CR 701.8a)");
        var token = controller.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle(c => c.IsToken).Subject;
        token.Name.Should().Be("Beast");
        (token.GetEffectivePower(), token.GetEffectiveToughness()).Should().Be((3, 3));
        token.Controller.Should().Be(controller, "its controller creates the token, not the spell's");
        other.Zones.Battlefield.GetCards().OfType<Permanent>().Should().NotContain(c => c.IsToken);
        beast.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 702.12b, 608.2 — an indestructible permanent stays, and its
    /// controller still creates the Beast: the second sentence does not
    /// depend on the first.</summary>
    [Fact]
    [Validates("Beast Within", 1)]
    public async Task BeastWithin_OnAnIndestructiblePermanent_StillGivesItsControllerABeast()
    {
        using var game = new TestGame();
        var beast = InHand(game, "Beast Within");
        var citadel = (Permanent)game.Place(game.Bob, "Darksteel Citadel");
        (await game.CastAsync(game.Alice, beast, citadel)).Should().BeTrue();
        await game.ResolveAsync();
        citadel.Zone.Should().Be(ZoneType.Battlefield, "indestructible (CR 702.12b)");
        game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle(c => c.IsToken).Which.Name.Should().Be("Beast");
    }

    /// <summary>The token is a green Beast creature: its colour and types, as a player sees them.</summary>
    [Fact]
    [Validates("Beast Within", 1)]
    public async Task BeastWithin_TheToken_IsAGreenBeastCreature()
    {
        using var game = new TestGame();
        var beast = InHand(game, "Beast Within");
        var target = (Permanent)game.Place(game.Bob, "Forest");
        (await game.CastAsync(game.Alice, beast, target)).Should().BeTrue();
        await game.ResolveAsync();
        var token = game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.IsToken);
        token.Should().BeAssignableTo<Creature>();
        Majik.Core.Cards.CardColors.GetColors(token).Should().BeEquivalentTo([ManaColor.Green]);
        token.Subtypes.Select(s => s.ToString()).Should().BeEquivalentTo(["Beast"]);
    }

    // ── Putrefy ─────────────────────────────────────────────────────────

    /// <summary>CR 701.8 — it destroys an artifact or a creature and targets nothing else.</summary>
    [Theory]
    [Validates("Putrefy", 1)]
    [InlineData("Grizzly Bears", true)]
    [InlineData("Lotus Petal", true)]
    [InlineData("Memnite", true)]
    [InlineData("Seal of Fire", false)]
    [InlineData("Forest", false)]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task Putrefy_DestroysATargetArtifactOrCreature_AndTargetsNothingElse(string permanent, bool legal)
    {
        using var game = new TestGame();
        var putrefy = InHand(game, "Putrefy");
        var target = (Permanent)game.Place(game.Bob, permanent);
        (await game.CastAsync(game.Alice, putrefy, target)).Should().Be(legal);
        game.Services.Decisions.IllegalAnswers(Majik.Core.Decisions.SeatKind.Bot).Should().Be(legal ? 0 : 1);
        await game.ResolveAsync();
        target.Zone.Should().Be(legal ? ZoneType.Graveyard : ZoneType.Battlefield);
        putrefy.Zone.Should().Be(legal ? ZoneType.Graveyard : ZoneType.Hand);
    }

    /// <summary>CR 701.15 — "It can't be regenerated": a regeneration shield
    /// does not replace this destruction, though it replaces Murder's.</summary>
    [Theory]
    [Validates("Putrefy", 1)]
    [InlineData("Putrefy", ZoneType.Graveyard)]
    [InlineData("Murder", ZoneType.Battlefield)]
    public async Task Putrefy_DestroysACreatureWithARegenerationShield_WhichMurderDoesNot(string spell, ZoneType after)
    {
        using var game = new TestGame();
        var card = InHand(game, spell);
        var boa = (Permanent)game.Place(game.Bob, "River Boa");
        var regenerate = boa.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        (await game.CastAsync(game.Alice, card, boa)).Should().BeTrue();
        // In response, its controller regenerates it (CR 701.15a: a shield until end of turn).
        game.AddMana(game.Bob, "G");
        (await game.ActivateAsync(game.Bob, regenerate)).Should().BeTrue("River Boa: {G}: Regenerate this creature");
        await game.ResolveAsync();
        boa.Zone.Should().Be(after, spell == "Putrefy"
            ? "Putrefy's creature can't be regenerated: the shield does not apply (CR 701.15)"
            : "Murder's destruction is replaced by the regeneration shield (CR 701.15a)");
    }

    // ── Sign in Blood ───────────────────────────────────────────────────

    /// <summary>CR 121.1, 119.3 — the target player draws two cards and loses 2 life: its caster or an opponent.</summary>
    [Theory]
    [Validates("Sign in Blood", 1)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignInBlood_TheTargetPlayerDrawsTwoCards_AndLosesTwoLife(bool self)
    {
        string[] library = ["Forest", "Island", "Swamp"];
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: library));
        var sign = InHand(game, "Sign in Blood");
        var target = self ? game.Alice : game.Bob;
        var other = self ? game.Bob : game.Alice;
        var damage = game.Record<DamageDealtEvent>();
        (await game.CastAsync(game.Alice, sign, target)).Should().BeTrue();
        await game.ResolveAsync();

        target.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal("Forest", "Island");
        target.LifeTotal.Should().Be(18, "the target player loses 2 life (CR 119.3)");
        damage.Should().BeEmpty("loss of life is not damage (CR 120.2a)");
        other.Zones.Hand.GetCards().Should().BeEmpty();
        other.LifeTotal.Should().Be(20);
        other.Zones.Library.GetCards().Should().HaveCount(3);
        sign.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>It targets a player: a creature is no target, and it is not cast.</summary>
    [Fact]
    [Validates("Sign in Blood", 1)]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task SignInBlood_TargetsOnlyAPlayer()
    {
        using var game = new TestGame();
        var sign = InHand(game, "Sign in Blood");
        var bears = game.Place(game.Bob, "Grizzly Bears");
        (await game.CastAsync(game.Alice, sign, bears)).Should().BeFalse();
        sign.Zone.Should().Be(ZoneType.Hand);
    }

    // ── Eternal Witness ─────────────────────────────────────────────────

    /// <summary>CR 603.6a — as it enters, its controller may return a target card from their graveyard to their hand.</summary>
    [Theory]
    [Validates("Eternal Witness", 1)]
    [InlineData("Lightning Bolt")]
    [InlineData("Forest")]
    [InlineData("Grizzly Bears")]
    public async Task EternalWitness_Entering_ReturnsATargetCardFromItsControllersGraveyardToTheirHand(string returned)
    {
        using var game = new TestGame();
        var witness = InHand(game, "Eternal Witness");
        var card = game.Place(game.Alice, returned, ZoneType.Graveyard);
        var stays = game.Place(game.Alice, "Memnite", ZoneType.Graveyard);
        var theirs = game.Place(game.Bob, "Hill Giant", ZoneType.Graveyard);
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([card]);
        (await game.CastAsync(game.Alice, witness)).Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Graveyard, "nothing returns while Eternal Witness is a spell");
        await game.ResolveAsync();

        witness.Zone.Should().Be(ZoneType.Battlefield);
        card.Zone.Should().Be(ZoneType.Hand, $"{returned} is returned to its owner's hand: any card, whatever its type");
        game.Alice.Zones.Hand.GetCards().Should().Equal(card);
        stays.Zone.Should().Be(ZoneType.Graveyard, "one target");
        theirs.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>"You may": the card stays when its controller declines; an
    /// opponent's graveyard has no target for it ("your graveyard").</summary>
    [Fact]
    [Validates("Eternal Witness", 1)]
    public async Task EternalWitness_MayReturnNothing_AndNeverACardFromAnotherGraveyard()
    {
        using (var game = new TestGame())
        {
            var witness = InHand(game, "Eternal Witness");
            var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);
            game.Script(game.Alice).QueueYesNo(false);
            game.Script(game.Alice).QueueTargets([bolt]);
            (await game.CastAsync(game.Alice, witness)).Should().BeTrue();
            await game.ResolveAsync();
            bolt.Zone.Should().Be(ZoneType.Graveyard, "its controller chose not to return it");
            game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        }

        using (var game = new TestGame())
        {
            var witness = InHand(game, "Eternal Witness");
            var theirs = game.Place(game.Bob, "Lightning Bolt", ZoneType.Graveyard);
            var requests = game.Script(game.Alice).TargetRequestsSeen;
            (await game.CastAsync(game.Alice, witness)).Should().BeTrue();
            await game.ResolveAsync();
            witness.Zone.Should().Be(ZoneType.Battlefield);
            theirs.Zone.Should().Be(ZoneType.Graveyard, "a card in an opponent's graveyard is not in \"your graveyard\"");
            requests.SelectMany(r => r.LegalCandidates).Should().NotContain(theirs);
            game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        }
    }

    // ── Rampant Growth ──────────────────────────────────────────────────

    /// <summary>CR 701.19, 205.4a — a basic land card of the library, the
    /// searcher's choice, enters tapped, and the library is shuffled.</summary>
    [Fact]
    [Validates("Rampant Growth", 1)]
    public async Task RampantGrowth_PutsABasicLandCardOfTheLibraryOntoTheBattlefieldTapped_AndShuffles()
    {
        string[] library = ["Watery Grave", "Darksteel Citadel", "Island", "Forest", "Memnite"];
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: Lands));
        var growth = InHand(game, "Rampant Growth");
        var shuffled = game.Record<LibraryShuffledEvent>();
        var script = game.Script(game.Alice);
        script.QueueLibraryPick(offered => offered.Single(c => c.Name == "Forest"));
        (await game.CastAsync(game.Alice, growth)).Should().BeTrue();
        game.Alice.Zones.Library.GetCards().Should().HaveCount(5, "nothing is searched for while it is a spell");
        await game.ResolveAsync();

        script.LibraryPicksSeen.Should().ContainSingle().Which.Candidates.Select(c => c.Name).Should().BeEquivalentTo(
            ["Island", "Forest"], "a basic land card: not Watery Grave, an Island that is not basic, nor a land with no land type (CR 205.4a)");
        var forest = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle().Subject;
        forest.Name.Should().Be("Forest", "the card its controller chose, not the first one found");
        forest.IsTapped.Should().BeTrue("\"put that card onto the battlefield tapped\"");
        forest.Controller.Should().Be(game.Alice);
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        game.Alice.Zones.Library.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Watery Grave", "Darksteel Citadel", "Island", "Memnite"]);
        shuffled.Should().ContainSingle().Which.Player.Should().Be(game.Alice, "\"then shuffle\"");
        growth.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        game.Bob.Zones.Library.GetCards().Should().HaveCount(3);
    }

    /// <summary>CR 701.19b — the searcher may find nothing, and finds nothing
    /// in a library with no basic land card; the library is shuffled all the same.</summary>
    [Theory]
    [Validates("Rampant Growth", 1)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RampantGrowth_FindingNothing_StillShuffles(bool hasABasicLand)
    {
        string[] library = hasABasicLand ? ["Watery Grave", "Island", "Memnite"] : ["Watery Grave", "Darksteel Citadel", "Memnite"];
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: Lands));
        var growth = InHand(game, "Rampant Growth");
        var shuffled = game.Record<LibraryShuffledEvent>();
        var script = game.Script(game.Alice);
        script.QueueLibraryPick(_ => null);
        (await game.CastAsync(game.Alice, growth)).Should().BeTrue();
        await game.ResolveAsync();

        script.LibraryPicksSeen.Should().ContainSingle().Which.Candidates.Should().HaveCount(hasABasicLand ? 1 : 0);
        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
        game.Alice.Zones.Library.GetCards().Should().HaveCount(3);
        shuffled.Should().ContainSingle().Which.Player.Should().Be(game.Alice);
        growth.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ── Cultivate; Kodama's Reach ───────────────────────────────────────

    /// <summary>CR 701.19, 701.20 — two basic land cards are found and
    /// revealed; the one chosen for it enters tapped and the other goes to
    /// the hand; the library is shuffled once.</summary>
    [Theory]
    [Validates("Cultivate", 1)]
    [Validates("Kodama's Reach", 1)]
    [InlineData("Cultivate")]
    [InlineData("Kodama's Reach")]
    public async Task ItFindsTwoBasicLandCards_RevealsThem_PutsOneOntoTheBattlefieldTapped_AndTheOtherIntoTheHand(string name)
    {
        string[] library = ["Watery Grave", "Forest", "Darksteel Citadel", "Island", "Swamp"];
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: Lands));
        var spell = InHand(game, name);
        var revealed = game.Record<CardRevealedEvent>();
        var moved = game.Record<CardMovedEvent>();
        var shuffled = game.Record<LibraryShuffledEvent>();
        var script = game.Script(game.Alice);
        script.QueueLibraryPick(offered => offered.Single(c => c.Name == "Swamp"));
        script.QueueLibraryPick(offered => offered.Single(c => c.Name == "Forest"));
        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        await game.ResolveAsync();

        script.LibraryPicksSeen.Should().HaveCount(2);
        script.LibraryPicksSeen[0].Candidates.Select(c => c.Name).Should().BeEquivalentTo(["Forest", "Island", "Swamp"],
            "basic land cards only: Watery Grave is a Swamp that is not basic (CR 205.4a)");
        script.LibraryPicksSeen[1].Candidates.Select(c => c.Name).Should().BeEquivalentTo(["Forest", "Island"],
            "the second card is another card than the first");
        var swamp = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle().Subject;
        swamp.Name.Should().Be("Swamp");
        swamp.IsTapped.Should().BeTrue("\"put one onto the battlefield tapped\"");
        var forest = game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Subject;
        forest.Name.Should().Be("Forest", "\"and the other into your hand\"");
        revealed.Where(r => r.Player == game.Alice).Select(r => r.Card.Name).Should().BeEquivalentTo(["Swamp", "Forest"],
            "\"reveal those cards\": both, the one for the hand too (CR 701.20a)");
        moved.Should().Contain(m => ReferenceEquals(m.Card, forest) && m.FromZone == ZoneType.Library && m.ToZone == ZoneType.Hand,
            "the move to the hand is a zone change like any other (CR 400.7)");
        game.Alice.Zones.Library.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Watery Grave", "Darksteel Citadel", "Island"]);
        shuffled.Should().ContainSingle("one search, one shuffle").Which.Player.Should().Be(game.Alice);
        spell.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.Zones.Library.GetCards().Should().HaveCount(3);
    }

    /// <summary>"Up to two": one card found enters tapped and no card goes
    /// to the hand; none found changes nothing. The library is shuffled each time.</summary>
    [Theory]
    [Validates("Cultivate", 1)]
    [Validates("Kodama's Reach", 1)]
    [InlineData("Cultivate", "one in the library")]
    [InlineData("Cultivate", "one chosen")]
    [InlineData("Cultivate", "none chosen")]
    [InlineData("Cultivate", "none in the library")]
    [InlineData("Kodama's Reach", "one in the library")]
    [InlineData("Kodama's Reach", "one chosen")]
    [InlineData("Kodama's Reach", "none chosen")]
    [InlineData("Kodama's Reach", "none in the library")]
    public async Task ItFindsFewerThanTwo_WhenItsControllerChoosesSo_OrTheLibraryHasNoMore(string name, string how)
    {
        string[] library = how switch
        {
            "one in the library" => ["Watery Grave", "Forest", "Memnite"],
            "none in the library" => ["Watery Grave", "Darksteel Citadel", "Memnite"],
            _ => ["Forest", "Island", "Memnite"],
        };
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: Lands));
        var spell = InHand(game, name);
        var revealed = game.Record<CardRevealedEvent>();
        var shuffled = game.Record<LibraryShuffledEvent>();
        var script = game.Script(game.Alice);
        if (how == "none chosen") script.QueueLibraryPick(_ => null);
        else script.QueueLibraryPick(offered => offered.FirstOrDefault(c => c.Name == "Forest"));
        script.QueueLibraryPick(_ => null);
        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        await game.ResolveAsync();

        var found = how is "none chosen" or "none in the library" ? 0 : 1;
        var entered = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();
        entered.Should().HaveCount(found);
        if (found == 1)
        {
            entered[0].Name.Should().Be("Forest");
            entered[0].IsTapped.Should().BeTrue("the one card found is put onto the battlefield tapped");
        }
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty("there is no other card to put into the hand");
        revealed.Should().HaveCount(found);
        game.Alice.Zones.Library.GetCards().Should().HaveCount(3 - found);
        shuffled.Should().ContainSingle("the library is shuffled whether or not a card was found (CR 701.19)").Which.Player.Should().Be(game.Alice);
        spell.Zone.Should().Be(ZoneType.Graveyard);
    }
}
