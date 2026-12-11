using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// #5540, CR 716 and 719. Classes and Cases built from their definitions, played in a game, as the card and as
/// a copy of it. No pool card of either layout has every line in the grammar yet, so the level and solve rules
/// are played with real cards where the line in question is read (level bars, "you control three or more
/// artifacts") and with cards made for the test, whose lines are read by the same build path, for the abilities
/// the sections give.
/// </summary>
public sealed class ClassAndCaseDefinitionGameTests
{
    private const string TopAbility = "{1}: Target creature you control gets +1/+0 until end of turn.";
    private const string LevelTwoAbility = "{2}: Target creature you control gets +0/+2 until end of turn.";

    private static readonly CardDefinition TestClass = Print("Pupil of the Test", "Enchantment — Class", "class",
        "(Gain the next level as a sorcery to add its ability.)\n"
        + TopAbility + "\n"
        + "{1}{W}: Level 2\n"
        + LevelTwoAbility + "\n"
        + "{2}{W}: Level 3\n"
        + "When this Class becomes level 3, creatures you control gain flying until end of turn.");

    private static readonly CardDefinition TestCase = Print("Case of the Test", "Enchantment — Case", "case",
        TopAbility + "\n"
        + "To solve — You control three or more artifacts. (If unsolved, solve at the beginning of your end step.)\n"
        + "Solved — " + LevelTwoAbility);

    // ── Class ────────────────────────────────────────────────────────────

    /// <summary>CR 716.2a. Wizard Class, whose level bars are {2}{U} and {4}{U}.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LevelsGoUpOneAtATime_AndOnlyAsASorcery(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var wizard = await Enter(game, copy, PoolPrint("Wizard Class"));
        Level(wizard).Should().Be(1);

        game.AddMana(game.Alice, "4U");
        (await game.ActivateAsync(game.Alice, LevelUp(wizard, 3))).Should().BeFalse("it is level 1, not 2");

        game.SetTurn(game.Alice, StepStateType.Upkeep);
        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, LevelUp(wizard, 2))).Should().BeFalse("only as a sorcery");
        game.SetTurn(game.Bob);
        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, LevelUp(wizard, 2))).Should().BeFalse("only as a sorcery");

        game.SetTurn(game.Alice);
        await Reach(game, game.Alice, wizard, 2, "2U");
        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, LevelUp(wizard, 2))).Should().BeFalse("it is level 2 already");
        await Reach(game, game.Alice, wizard, 3, "4U");
    }

    /// <summary>CR 716.2a, 716.3. The top section's ability is always there; a level's from that level on.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALevelsAbilityIsThereFromThatLevelOn_AndTheEarlierOnesStay(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game, game.Alice);
        var flights = game.Record<ClassLevelUpEvent>();
        game.SetTurn(game.Alice);
        var pupil = await Enter(game, copy, TestClass);

        Has(pupil, TopAbility).Should().BeTrue();
        Has(pupil, LevelTwoAbility).Should().BeFalse("it is level 1");

        await Reach(game, game.Alice, pupil, 2, "1W");
        Has(pupil, TopAbility).Should().BeTrue();
        await Use(game, game.Alice, pupil, LevelTwoAbility, "2", bears);
        bears.GetEffectiveToughness().Should().Be(4);
        bears.HasEffectiveKeyword("Flying").Should().BeFalse("it is not level 3");

        await Reach(game, game.Alice, pupil, 3, "2W");
        bears.HasEffectiveKeyword("Flying").Should().BeTrue("it became level 3");
        flights.Select(e => e.ToLevel).Should().Equal(2, 3);
        await Use(game, game.Alice, pupil, TopAbility, "1", bears);
        await Use(game, game.Alice, pupil, LevelTwoAbility, "2", bears);
        bears.GetEffectivePower().Should().Be(3);
        bears.GetEffectiveToughness().Should().Be(6);
    }

    /// <summary>CR 716.2b. A level is a designation: no counter, and no copiable value.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALevelIsNoCounter_AndIsNotCopied(bool byACopyEffect)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var original = await Enter(game, copy: false, TestClass);
        await Reach(game, game.Alice, original, 2, "1W");

        var copy = await CopyOf(game, original, byACopyEffect);

        original.Counters.All.Values.Sum().Should().Be(0);
        copy.Counters.All.Values.Sum().Should().Be(0);
        Level(copy).Should().Be(1);
        Level(original).Should().Be(2);
        Has(copy, LevelTwoAbility).Should().BeFalse();
        Has(copy, TopAbility).Should().BeTrue();
        await Reach(game, game.Alice, copy, 2, "1W");
        Has(copy, LevelTwoAbility).Should().BeTrue();
    }

    /// <summary>CR 716.2b, 400.7. The permanent that returns is a new object, with no level.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClassThatLeavesAndReturnsIsLevelOne(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var pupil = await Enter(game, copy: false, TestClass);
        if (copy) pupil = await CopyOf(game, pupil, byACopyEffect: true);
        await Reach(game, game.Alice, pupil, 2, "1W");

        using (game.Game.EnterScope())
        {
            game.Services.Zones.MoveCard(pupil, ZoneType.Battlefield, ZoneType.Exile, game.Alice);
            game.Services.Zones.MoveCard(pupil, ZoneType.Exile, ZoneType.Hand, game.Alice);
        }
        game.AddMana(game.Alice, "2U");
        // A copy effect ends as its permanent leaves: what returns is the Copy Enchantment card.
        if (copy)
        {
            pupil.Abilities.OfType<ActivatedAbility>().Should().BeEmpty();
            return;
        }
        await game.EnterAsync(game.Alice, pupil);

        Level(pupil).Should().Be(1);
        Has(pupil, LevelTwoAbility).Should().BeFalse();
        await Reach(game, game.Alice, pupil, 2, "1W");
    }

    /// <summary>CR 613.1f, 716.2b. A Class with no abilities has no level bar and nothing from its levels, and
    /// keeps its level.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClassThatLosesItsAbilitiesKeepsItsLevel(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var pupil = await Enter(game, copy, TestClass);
        await Reach(game, game.Alice, pupil, 2, "1W");
        var levelThree = LevelUp(pupil, 3);
        var loses = AbilityEffects.LoseAll(pupil);
        using (game.Game.EnterScope()) game.Services.Effects.Register(loses);

        Level(pupil).Should().Be(2);
        Has(pupil, LevelTwoAbility).Should().BeFalse();
        game.AddMana(game.Alice, "2W");
        (await game.ActivateAsync(game.Alice, levelThree)).Should().BeFalse();

        using (game.Game.EnterScope()) game.Services.Effects.Unregister(loses);
        Has(pupil, LevelTwoAbility).Should().BeTrue();
        await Reach(game, game.Alice, pupil, 3, "2W");
    }

    // ── Case ─────────────────────────────────────────────────────────────

    /// <summary>CR 719.3a. Case of the Filched Falcon: "To solve — You control three or more artifacts."</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACaseSolvesAtItsControllersEndStep_WhenItsConditionHolds(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var falcon = await Enter(game, copy, PoolPrint("Case of the Filched Falcon"));
        game.Place(game.Alice, "Ornithopter");
        game.Place(game.Alice, "Ornithopter");
        game.Place(game.Bob, "Ornithopter");

        await game.BeginStepAsync(StepStateType.End);
        falcon.IsSolved.Should().BeFalse("its controller has two artifacts");

        game.Place(game.Alice, "Ornithopter");
        game.SetTurn(game.Bob);
        await game.BeginStepAsync(StepStateType.End);
        falcon.IsSolved.Should().BeFalse("that was not its controller's end step");

        game.SetTurn(game.Alice, turn: 3);
        falcon.IsSolved.Should().BeFalse("only at the end step");
        await game.BeginStepAsync(StepStateType.End);
        falcon.IsSolved.Should().BeTrue();
    }

    /// <summary>CR 603.4, 719.3a. The condition is checked again as the ability resolves.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheConditionIsCheckedAgainAsTheAbilityResolves(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var theCase = await Enter(game, copy, TestCase);
        var artifacts = Artifacts(game, game.Alice, 3);
        var stacked = 0;
        game.Services.EventBus.Subscribe<StepStartedEvent>(e =>
        {
            if (e.StepType != StepStateType.End) return;
            stacked++;
            game.Services.Zones.MoveCard(artifacts[0], ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        });

        await game.BeginStepAsync(StepStateType.End);

        stacked.Should().Be(1);
        theCase.IsSolved.Should().BeFalse("two artifacts as it resolves");
    }

    /// <summary>CR 719.3b, 719.3c, 702.169d. Solved stays until it leaves, and gives the ability.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASolvedCaseStaysSolved_AndHasItsSolvedAbility(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game, game.Alice);
        game.SetTurn(game.Alice);
        var theCase = await Enter(game, copy, TestCase);
        Has(theCase, LevelTwoAbility).Should().BeFalse("it is not solved");
        var artifacts = Artifacts(game, game.Alice, 3);

        await game.BeginStepAsync(StepStateType.End);

        theCase.IsSolved.Should().BeTrue();
        Has(theCase, TopAbility).Should().BeTrue();
        await Use(game, game.Alice, theCase, LevelTwoAbility, "2", bears);
        bears.GetEffectiveToughness().Should().Be(4);

        foreach (var artifact in artifacts)
            using (game.Game.EnterScope())
                game.Services.Zones.MoveCard(artifact, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        game.SetTurn(game.Alice, turn: 3);
        await game.BeginStepAsync(StepStateType.End);
        theCase.IsSolved.Should().BeTrue("it stays solved");
        Has(theCase, LevelTwoAbility).Should().BeTrue();

        using (game.Game.EnterScope())
        {
            game.Services.Zones.MoveCard(theCase, ZoneType.Battlefield, ZoneType.Exile, game.Alice);
            if (copy) return; // A token goes no further (CR 111.8).
            game.Services.Zones.MoveCard(theCase, ZoneType.Exile, ZoneType.Hand, game.Alice);
        }
        await game.EnterAsync(game.Alice, theCase);
        theCase.IsSolved.Should().BeFalse("a new object (CR 400.7)");
        Has(theCase, LevelTwoAbility).Should().BeFalse();
    }

    /// <summary>CR 603.4. A solved Case does not trigger "to solve" again.</summary>
    [Fact]
    public async Task ASolvedCaseDoesNotTriggerAgain()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var theCase = await Enter(game, copy: false, TestCase);
        Artifacts(game, game.Alice, 3);
        var triggered = game.Record<TriggeredAbilityTriggeredEvent>();

        await game.BeginStepAsync(StepStateType.End);
        game.SetTurn(game.Alice, turn: 3);
        await game.BeginStepAsync(StepStateType.End);

        theCase.IsSolved.Should().BeTrue();
        triggered.Should().ContainSingle();
    }

    /// <summary>CR 719.3b. Solved is no copiable value.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACopyOfASolvedCaseIsNotSolved(bool byACopyEffect)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var original = await Enter(game, copy: false, TestCase);
        Artifacts(game, game.Alice, 3);
        await game.BeginStepAsync(StepStateType.End);
        original.IsSolved.Should().BeTrue();
        game.SetTurn(game.Alice, turn: 3);

        var copy = await CopyOf(game, original, byACopyEffect);

        copy.IsSolved.Should().BeFalse();
        Has(copy, LevelTwoAbility).Should().BeFalse();
        await game.BeginStepAsync(StepStateType.End);
        copy.IsSolved.Should().BeTrue("it solves for itself");
        Has(copy, LevelTwoAbility).Should().BeTrue();
    }

    /// <summary>CR 719.3b, 613.1f. A Case with no abilities does not solve; one that was solved stays so,
    /// with no "solved" ability while it has none.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACaseThatLosesItsAbilities(bool copy)
    {
        using var game = new TestGame();
        var bears = Bears(game, game.Alice);
        game.SetTurn(game.Alice);
        var theCase = await Enter(game, copy, TestCase);
        Artifacts(game, game.Alice, 3);
        var loses = AbilityEffects.LoseAll(theCase);
        using (game.Game.EnterScope()) game.Services.Effects.Register(loses);

        await game.BeginStepAsync(StepStateType.End);
        theCase.IsSolved.Should().BeFalse("it has no \"to solve\" ability");

        using (game.Game.EnterScope()) game.Services.Effects.Unregister(loses);
        game.SetTurn(game.Alice, turn: 3);
        await game.BeginStepAsync(StepStateType.End);
        theCase.IsSolved.Should().BeTrue();
        var solved = Ability(theCase, LevelTwoAbility);

        using (game.Game.EnterScope()) game.Services.Effects.Register(AbilityEffects.LoseAll(theCase));
        theCase.IsSolved.Should().BeTrue("solved is a designation, not an ability");
        game.SetTurn(game.Alice, turn: 5);
        game.AddMana(game.Alice, "2");
        (await game.ActivateAsync(game.Alice, solved, bears)).Should().BeFalse("it has lost the ability");
    }

    /// <summary>CR 109.5, 719.3a. "Your end step" and "you control" are its controller's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACaseThatChangesController(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var theCase = await Enter(game, copy, TestCase);
        Artifacts(game, game.Alice, 3);
        using (game.Game.EnterScope()) theCase.ChangeController(game.Bob);

        await game.BeginStepAsync(StepStateType.End);
        game.SetTurn(game.Bob);
        await game.BeginStepAsync(StepStateType.End);
        theCase.IsSolved.Should().BeFalse("Bob has no artifacts");

        Artifacts(game, game.Bob, 3);
        game.SetTurn(game.Alice, turn: 3);
        await game.BeginStepAsync(StepStateType.End);
        theCase.IsSolved.Should().BeFalse("it is Bob's Case");
        game.SetTurn(game.Bob, turn: 4);
        await game.BeginStepAsync(StepStateType.End);
        theCase.IsSolved.Should().BeTrue();

        using (game.Game.EnterScope()) theCase.ChangeController(game.Alice);
        theCase.IsSolved.Should().BeTrue("it stays solved");
        Has(theCase, LevelTwoAbility).Should().BeTrue();
        var hers = Bears(game, game.Alice);
        game.SetTurn(game.Alice, turn: 5);
        await Use(game, game.Alice, theCase, LevelTwoAbility, "2", hers);
        hers.GetEffectiveToughness().Should().Be(4, "the ability is its controller's");
    }

    /// <summary>CR 603.2, 719.3a. Each Case solves for itself; one that enters during the end step missed its
    /// beginning.</summary>
    [Fact]
    public async Task EachCaseSolvesForItself_AndOneThatEntersDuringTheEndStepWaits()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        Artifacts(game, game.Alice, 3);
        var first = await Enter(game, copy: false, TestCase);
        var second = await Enter(game, copy: true, TestCase);

        await game.BeginStepAsync(StepStateType.End);
        var late = await Enter(game, copy: false, TestCase);

        first.IsSolved.Should().BeTrue();
        second.IsSolved.Should().BeTrue();
        late.IsSolved.Should().BeFalse("it was not there as the end step began");
        game.SetTurn(game.Alice, turn: 3);
        await game.BeginStepAsync(StepStateType.End);
        late.IsSolved.Should().BeTrue();
    }

    /// <summary>CR 113.7a. An ability on the stack is there whatever its source has lost since.</summary>
    [Fact]
    public async Task ATriggerOnTheStackSolvesTheCase_ThatHasLostItsAbilitiesSince()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var theCase = await Enter(game, copy: false, TestCase);
        Artifacts(game, game.Alice, 3);
        var lost = 0;
        game.Services.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(_ =>
        {
            lost++;
            game.Services.Effects.Register(AbilityEffects.LoseAll(theCase));
        });

        await game.BeginStepAsync(StepStateType.End);

        lost.Should().Be(1);
        theCase.IsSolved.Should().BeTrue();
    }

    /// <summary>CR 603.10a, 716.2a. A section's leaves-the-battlefield ability looks back at the level the Class
    /// was as it left.</summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public async Task ASectionsLeavesAbilityLooksBackAtTheLevel(int level, int triggers)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var pupil = (Permanent)DefinitionBuild.Build(TestClass, game.Alice);
        var leaves = new TriggeredAbility(pupil, game.Alice, Triggers.OnDies(pupil),
            effects: [new Effect("leaves", _ => default(ValueTask))], activeZones: [ZoneType.Battlefield]);
        pupil.GateAbility(leaves, SectionGate.AtLevel(2));
        pupil.AddAbility(leaves);
        await game.EnterAsync(game.Alice, pupil);
        if (level == 2) await Reach(game, game.Alice, pupil, 2, "1W");
        var triggered = game.Record<TriggeredAbilityTriggeredEvent>();

        using (game.Game.EnterScope())
            game.Services.Zones.MoveCard(pupil, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        await game.ResolveAsync();

        triggered.Should().HaveCount(triggers);
    }

    /// <summary>A simulated copy of the game (the bot's) has each Class at its level and each Case solved or
    /// not, as states of its own.</summary>
    [Fact]
    public async Task ACopiedGameKeepsTheLevelAndTheSolvedDesignation()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var pupil = await Enter(game, copy: false, TestClass);
        await Reach(game, game.Alice, pupil, 2, "1W");
        var theCase = await Enter(game, copy: false, TestCase);
        Artifacts(game, game.Alice, 3);
        await game.BeginStepAsync(StepStateType.End);

        var cards = GameStateCloner.Clone([game.Alice, game.Bob]).CardMap;
        var (copiedClass, copiedCase) = ((Permanent)cards[pupil.InstanceId], (Permanent)cards[theCase.InstanceId]);

        Level(copiedClass).Should().Be(2);
        Has(copiedClass, LevelTwoAbility).Should().BeTrue();
        copiedCase.IsSolved.Should().BeTrue();
        Has(copiedCase, LevelTwoAbility).Should().BeTrue();

        LevelUp(copiedClass, 3).CanActivateNow().Should().BeTrue();
        copiedClass.ClassState!.LevelUpTo(3).Should().BeTrue();
        LevelUp(copiedClass, 3).CanActivateNow().Should().BeFalse("the copied ability reads the copied level");
        Level(pupil).Should().Be(2, "the copy is its own");
    }

    // ── Unread lines ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("Wizard Class", "You have no maximum hand size.")]
    [InlineData("Wizard Class", "When this Class becomes level 2, draw two cards.")]
    [InlineData("Case of the Filched Falcon", "When this Case enters, investigate.")]
    [InlineData("Case of the Filched Falcon", "Put four +1/+1 counters on target noncreature artifact.")]
    [InlineData("Case of the Crimson Pulse", "You have no cards in hand.")]
    public void ALineTheGrammarCannotRead_IsOnTheCard_AndRefusesIt(string name, string line)
    {
        using var game = new TestGame();
        var card = (Permanent)DefinitionBuild.Build(PoolPrint(name), game.Alice);

        card.AbilitiesOfEveryFace.OfType<UnreadSectionLine>().Select(unread => unread.Text)
            .Should().Contain(text => text.Contains(line));
        CardImplementation.IsImplementedInFull(card, out var reason).Should().BeFalse();
        reason.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ACaseWhoseConditionIsNotReadNeverSolves()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var pulse = await Enter(game, copy: false, PoolPrint("Case of the Crimson Pulse"));

        await game.BeginStepAsync(StepStateType.End);

        pulse.IsSolved.Should().BeFalse();
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static CardDefinition Print(string name, string typeLine, string layout, string text) => new CardEntity
    {
        Name = name,
        ManaCost = "{W}",
        TypeLine = typeLine,
        OracleText = text,
        Layout = layout,
    }.Print;

    private static CardDefinition PoolPrint(string name) => EmbeddedCardRepository.Shared.GetByName(name)!.Print;

    private static Creature Bears(TestGame game, Player player) => (Creature)game.Place(player, "Grizzly Bears");

    private static List<Card> Artifacts(TestGame game, Player player, int count) =>
        Enumerable.Range(0, count).Select(_ => game.Place(player, "Ornithopter")).ToList();

    // The card entering from hand, or a token copy of it.
    private static async Task<Permanent> Enter(TestGame game, bool copy, CardDefinition print)
    {
        var card = (Permanent)DefinitionBuild.Build(print, game.Alice);
        if (!copy)
        {
            await game.EnterAsync(game.Alice, card);
            await game.ResolveAsync();
            return card;
        }

        game.Place(game.Alice, card, ZoneType.Exile);
        Permanent token;
        using (game.Game.EnterScope())
            token = TokenFactory.CreateCopies(card, game.Alice, 1, game.Services.Zones).Single();
        await game.ResolveAsync();
        return token;
    }

    // A token copy, or Copy Enchantment cast and entering as a copy (CR 707.2).
    private static async Task<Permanent> CopyOf(TestGame game, Permanent original, bool byACopyEffect)
    {
        if (!byACopyEffect)
        {
            Permanent token;
            using (game.Game.EnterScope())
                token = TokenFactory.CreateCopies(original, game.Alice, 1, game.Services.Zones).Single();
            await game.ResolveAsync();
            return token;
        }

        var copier = (Permanent)game.Place(game.Alice, "Copy Enchantment", ZoneType.Hand);
        game.Script(game.Alice).QueueFromPile(original);
        game.AddMana(game.Alice, "2U");
        (await game.CastAsync(game.Alice, copier)).Should().BeTrue();
        await game.ResolveAsync();
        copier.Zone.Should().Be(ZoneType.Battlefield);
        return copier;
    }

    private static int Level(Permanent card) => card.ClassState?.CurrentLevel ?? 1;

    private static ActivatedAbility LevelUp(Permanent card, int level) =>
        card.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Effects.Any(e => e.Description.EndsWith($"level up to {level}", StringComparison.Ordinal)));

    private static async Task Reach(TestGame game, Player player, Permanent card, int level, string mana)
    {
        game.AddMana(player, mana);
        (await game.ActivateAsync(player, LevelUp(card, level))).Should().BeTrue();
        await game.ResolveAsync();
        Level(card).Should().Be(level);
    }

    private static bool Has(Permanent card, string line) =>
        card.Abilities.OfType<ActivatedAbility>().Any(a => a.Label == line);

    private static ActivatedAbility Ability(Permanent card, string line) =>
        card.Abilities.OfType<ActivatedAbility>().Single(a => a.Label == line);

    private static async Task Use(TestGame game, Player player, Permanent card, string line, string mana, Creature target)
    {
        game.AddMana(player, mana);
        (await game.ActivateAsync(player, Ability(card, line), target)).Should().BeTrue();
        await game.ResolveAsync();
    }
}
