using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Targeting;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #5543, CR 613.1f: a permanent that loses all abilities has no triggered, activated, loyalty or mana
/// ability of its own, whether it was built by a factory or from a definition, original or copy. What a
/// later effect gives it stays (CR 613.7), what it had when it left is what looks back (CR 603.10a), and an
/// ability already on the stack resolves (CR 113.7a).
/// </summary>
public sealed partial class LostAbilitiesInAGameTests
{
    private const string Pump = "{1}: Target creature you control gets +1/+0 until end of turn.";
    private const string Turns = "At the beginning of your end step, if you gained 1 or more life this turn, transform ";

    // A transforming creature: a trigger, an activated and a mana ability on its front, built from its definition.
    private static readonly CardDefinition DefinedCreature = new CardEntity
    {
        Name = "Adept of the Test // Master of the Test", Layout = "transform", ManaCost = "{G}",
        TypeLine = "Creature — Human // Creature — Human",
        Faces =
        [
            new CardEntityFace("Adept of the Test", "{G}", "Creature — Human",
                Pump + "\n{T}: Add {G}.\n" + Turns + "this creature.", "1", "5"),
            new CardEntityFace("Master of the Test", null, "Creature — Human", Pump + "\n{T}: Add {R}.", "4", "4"),
        ],
    }.Print;

    // A Case: "to solve" is its trigger and the first line its activated ability. The grammar reads no mana
    // ability on a Case, and no ability at all on other noncreature layouts, so the noncreature mana rows are
    // the factory ones.
    private static readonly CardDefinition DefinedEnchantment = new CardEntity
    {
        Name = "Case of the Test", ManaCost = "{W}", TypeLine = "Enchantment — Case", Layout = "case",
        OracleText = Pump
            + "\nTo solve — You control three or more artifacts. (If unsolved, solve at the beginning of your end step.)\n"
            + "Solved — {2}: Target creature you control gets +0/+2 until end of turn.",
    }.Print;

    // ---- triggered, activated and mana abilities: creature and noncreature, factory and definition, original and copy

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATriggeredAbilityIsLost_OnAFactoryCreature(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var warden = await Enter(game, "Soul Warden", copy);
        var loses = Lose(game, warden);
        var life = game.Alice.LifeTotal;

        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life, "it has no abilities");

        End(game, loses);
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life + 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATriggeredAbilityIsLost_OnAFactoryEnchantment(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var tremors = await Enter(game, "Impact Tremors", copy);
        var loses = Lose(game, tremors);
        var life = game.Bob.LifeTotal;

        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        game.Bob.LifeTotal.Should().Be(life);

        End(game, loses);
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        game.Bob.LifeTotal.Should().Be(life - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActivatedAbilityIsLost_OnAFactoryCreature(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ballista = await Ballista(game, game.Alice, copy);
        var abilities = ballista.Abilities.OfType<ActivatedAbility>().ToList();
        abilities.Should().HaveCount(2);
        var loses = Lose(game, ballista);

        ballista.Abilities.OfType<ActivatedAbility>().Should().BeEmpty();
        game.AddMana(game.Alice, "4");
        foreach (var ability in abilities)
        {
            (await game.ActivateAsync(game.Alice, ability, game.Bob)).Should().BeFalse();
        }

        End(game, loses);
        ballista.Abilities.OfType<ActivatedAbility>().Should().HaveCount(2);
        var life = game.Bob.LifeTotal;
        (await game.ActivateAsync(game.Alice, Ping(ballista), game.Bob)).Should().BeTrue();
        await game.ResolveAsync();
        game.Bob.LifeTotal.Should().Be(life - 1);
    }

    [Theory]
    [InlineData("Llanowar Elves", false)]
    [InlineData("Llanowar Elves", true)]
    [InlineData("Darksteel Ingot", false)]
    [InlineData("Darksteel Ingot", true)]
    [InlineData("Forest", false)]
    [InlineData("Dryad Arbor", false)]
    public async Task AManaAbilityIsLost(string name, bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var source = await Enter(game, name, copy);
        game.SetTurn(game.Alice, turn: 3);
        var mana = Mana(game, source)[0];
        var loses = Lose(game, source);

        Mana(game, source).Should().BeEmpty("a basic land type's ability goes with the others (CR 613.1f)");
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(source, mana));
        source.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(0);

        End(game, loses);
        Mana(game, source).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task EveryAbilityOfADefinitionCardIsLost(bool creature, bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var bears = await Enter(game, "Grizzly Bears", copy: false);
        for (var i = 0; i < 3; i++) await Enter(game, "Ornithopter", copy: false);
        var card = await Enter(game, creature ? DefinedCreature : DefinedEnchantment, copy);
        game.SetTurn(game.Alice, turn: 3);
        var activated = card.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        var mana = Mana(game, card).SingleOrDefault();
        (mana is not null).Should().Be(creature);
        var triggered = game.Record<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>();
        using (game.Game.EnterScope()) game.Alice.GainLife(1);
        var loses = Lose(game, card);

        card.Abilities.Should().BeEmpty();
        Mana(game, card).Should().BeEmpty();
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, activated, bears)).Should().BeFalse();
        if (mana is not null) await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, mana));
        card.IsTapped.Should().BeFalse();
        await game.BeginStepAsync(StepStateType.End);
        triggered.Should().BeEmpty("it has no end step ability");

        End(game, loses);
        Mana(game, card).Should().HaveCount(creature ? 1 : 0);
        card.Abilities.OfType<ActivatedAbility>().Should().Contain(activated);
        game.SetTurn(game.Alice, turn: 5);
        using (game.Game.EnterScope()) game.Alice.GainLife(1);
        await game.BeginStepAsync(StepStateType.End);
        triggered.Should().ContainSingle();
    }

    [Fact]
    public async Task ALoyaltyAbilityIsLost_AndThePlaneswalkerKeepsItsLoyalty()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var jace = (Planeswalker)await Enter(game, "Jace Beleren", copy: false);
        var plusTwo = jace.Abilities.OfType<LoyaltyAbility>().First();
        var loyalty = jace.Loyalty;
        var loses = Lose(game, jace);

        jace.Abilities.OfType<LoyaltyAbility>().Should().BeEmpty();
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateLoyaltyAbility(plusTwo, []))).Should().BeFalse();
        jace.Loyalty.Should().Be(loyalty);
        jace.Zone.Should().Be(ZoneType.Battlefield, "loyalty is no ability (CR 306.5)");

        End(game, loses);
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateLoyaltyAbility(plusTwo, []))).Should().BeTrue();
    }

    // ---- the cards that are playable today

    [Fact]
    public async Task MerfolkTrickster_TakesWalkingBallistasAbilities_UntilEndOfTurn()
    {
        using var game = new TestGame();
        game.SetTurn(game.Bob);
        var ballista = await Ballista(game, game.Bob, copy: false);
        var ping = Ping(ballista);
        var trickster = game.Place(game.Alice, "Merfolk Trickster", ZoneType.Hand);
        game.AddMana(game.Alice, "UU");
        (await game.CastAsync(game.Alice, trickster, ballista)).Should().BeTrue();
        await game.ResolveAsync();

        ballista.IsTapped.Should().BeTrue("the trigger resolved");
        ballista.Abilities.Should().BeEmpty();
        game.AddMana(game.Bob, "4");
        (await game.ActivateAsync(game.Bob, ping, game.Alice)).Should().BeFalse();

        using (game.Game.EnterScope()) game.Services.Effects.ExpireEndOfTurn();
        ballista.Abilities.OfType<ActivatedAbility>().Should().HaveCount(2);
    }

    [Theory]
    [InlineData("Walking Ballista")]
    [InlineData("Sensei's Divining Top")]
    public async Task TishanasTidebinder_CountersTheAbility_AndItsPermanentLosesAllAbilities_WhileTheTidebinderStays(string name)
    {
        using var game = new TestGame();
        game.SetTurn(game.Bob);
        var source = name == "Walking Ballista" ? await Ballista(game, game.Bob, copy: false) : await Enter(game, name, false, game.Bob);
        var ability = name == "Walking Ballista" ? Ping(source) : source.Abilities.OfType<ActivatedAbility>().First();
        game.AddMana(game.Bob, "4");
        (await game.ActivateAsync(game.Bob, ability, name == "Walking Ballista" ? [game.Alice] : [])).Should().BeTrue();
        var onStack = game.Services.Stack.Top!;
        var tidebinder = (Permanent)game.Place(game.Alice, "Tishana's Tidebinder", ZoneType.Hand);
        game.AddMana(game.Alice, "2U");
        var life = game.Alice.LifeTotal;
        (await game.CastAsync(game.Alice, tidebinder, onStack)).Should().BeTrue();
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(life, "the ability was countered");
        source.Abilities.Should().BeEmpty();

        using (game.Game.EnterScope()) game.Services.Effects.ExpireEndOfTurn();
        source.Abilities.Should().BeEmpty("it lasts as long as the Tidebinder does");

        game.Leave(tidebinder, ZoneType.Graveyard);
        source.Abilities.OfType<ActivatedAbility>().Should().NotBeEmpty();
    }

    // ---- CR 113.7a, 603.10a

    [Fact]
    public async Task AnAbilityAlreadyOnTheStackResolves()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ballista = await Ballista(game, game.Alice, copy: false);
        var life = game.Bob.LifeTotal;
        (await game.ActivateAsync(game.Alice, Ping(ballista), game.Bob)).Should().BeTrue();

        Lose(game, ballista);
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(life - 1);
    }

    [Fact]
    public async Task ATriggerThatIsWaiting_StillResolves_AndOneThatDidNotTriggerDoesNotCatchUp()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var warden = await Enter(game, "Soul Warden", copy: false);
        var life = game.Alice.LifeTotal;
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        Lose(game, warden, untilEndOfTurn: true);
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life + 1, "it had triggered before");

        await game.EnterAsync(game.Alice, "Grizzly Bears");
        using (game.Game.EnterScope()) game.Services.Effects.ExpireEndOfTurn();
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life + 1, "it had no ability when the creature entered");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADiesAbilityIsLookedFor_OnThePermanentAsItLeft(bool lost)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var traveler = await Enter(game, "Doomed Traveler", copy: false);
        if (lost) Lose(game, traveler);
        var triggered = game.Record<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>();

        using (game.Game.EnterScope())
            game.Services.Zones.MoveCard(traveler, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        await game.ResolveAsync();

        triggered.Should().HaveCount(lost ? 0 : 1);
    }

    /// <summary>CR 702.79a: persist is a "dies" ability too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersistIsLookedFor_OnThePermanentAsItLeft(bool lost)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var finks = await Enter(game, "Kitchen Finks", copy: false);
        if (lost) Lose(game, finks);

        using (game.Game.EnterScope())
            game.Services.Zones.MoveCard(finks, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        await game.ResolveAsync();

        finks.Zone.Should().Be(lost ? ZoneType.Graveyard : ZoneType.Battlefield);
    }

    // ---- CR 613.7: timestamps

    [Fact]
    public async Task AnAbilityGivenEarlierIsLost_AndOneGivenLaterStays()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var bears = await Enter(game, "Grizzly Bears", copy: false);
        var earlier = Give(game, bears, "earlier");
        Lose(game, bears);
        var later = Give(game, bears, "later");

        Texts(bears).Should().Equal("later");
        earlier.GrantedTo(bears).Should().BeEmpty();
        later.GrantedTo(bears).Should().ContainSingle();
    }

    [Fact]
    public async Task TwoEffectsThatEndAtDifferentTimes()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ballista = await Ballista(game, game.Alice, copy: false);
        Give(game, ballista, "first");
        var lasting = Lose(game, ballista);
        Give(game, ballista, "between");
        Lose(game, ballista, untilEndOfTurn: true);
        Give(game, ballista, "after");

        Texts(ballista).Should().Equal("after");

        using (game.Game.EnterScope()) game.Services.Effects.ExpireEndOfTurn();
        Give(game, ballista, "next");
        Texts(ballista).Should().BeEquivalentTo(["next"], "every until-end-of-turn grant ended with the cleanup");
        ballista.Abilities.Should().HaveCount(1, "the lasting effect still applies");

        End(game, lasting);
        ballista.Abilities.OfType<ActivatedAbility>().Should().HaveCount(3);
    }

    [Fact]
    public async Task TheEffectsOwnAbilityStays_AndAnEarlierEquipmentsGoes()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ballista = await Ballista(game, game.Alice, copy: false);
        var sword = (Permanent)game.Place(game.Alice, "Short Sword");
        var aura = (Permanent)game.Place(game.Alice, "Short Sword");
        using (game.Game.EnterScope())
        {
            sword.AttachTo(ballista);
            game.Services.Effects.Register(AbilityEffects.AttachedHas(sword, Marked("from the sword")));
        }
        sword.Abilities.Should().NotBeEmpty();
        using (game.Game.EnterScope())
        {
            aura.AttachTo(ballista);
            game.Services.Effects.Register(AbilityEffects.AttachedLosesAll(aura, Marked("the effect's own")));
            game.Services.Effects.SyncAbilityGrants();
        }

        Texts(ballista).Should().Equal("the effect's own");
        ballista.Abilities.Should().HaveCount(1);
        sword.Abilities.Should().NotBeEmpty("the equipment's own abilities are the equipment's");

        using (game.Game.EnterScope()) aura.Unattach();
        Texts(ballista).Should().Contain("from the sword").And.NotContain("the effect's own");
        ballista.Abilities.OfType<ActivatedAbility>().Should().HaveCount(3);
    }

    /// <summary>CR 611.3a: "creatures lose all abilities" reaches a creature as it enters, so it has no
    /// enters ability either, and an animated land, and no noncreature.</summary>
    [Fact]
    public async Task AGroupEffect_TakesTheAbilitiesOfEveryPermanentItPicks_AsTheyEnterToo()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var humility = await Enter(game, "Glorious Anthem", copy: false);
        var ingot = await Enter(game, "Darksteel Ingot", copy: false);
        var arbor = await Enter(game, "Dryad Arbor", copy: false);
        var effect = AbilityEffects.PermanentsLoseAll(humility, ObjectFilter.Is(CardType.Creature));
        using (game.Game.EnterScope()) game.Services.Effects.Register(effect);
        var life = game.Alice.LifeTotal;

        var warden = (Permanent)await game.EnterAsync(game.Alice, "Soul Warden");
        var finks = (Permanent)await game.EnterAsync(game.Alice, "Kitchen Finks");
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(life, "neither the Warden nor the Finks has its enters ability");
        warden.Abilities.Should().BeEmpty();
        finks.Abilities.Should().BeEmpty();
        Mana(game, arbor).Should().BeEmpty("a land that is a creature");
        Mana(game, ingot).Should().NotBeEmpty("an artifact that is no creature");

        game.Leave(humility, ZoneType.Graveyard);
        warden.Abilities.Should().NotBeEmpty();
        Mana(game, arbor).Should().NotBeEmpty();
    }

    // ---- printed keywords go too, whatever kind of permanent

    [Fact]
    public async Task AnAnimatedLandThatLosesAllAbilities_HasNoneOfTheKeywordsItsAnimationGave()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var inkmoth = await Enter(game, "Inkmoth Nexus", copy: false);
        var animate = inkmoth.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, animate)).Should().BeTrue();
        await game.ResolveAsync();
        inkmoth.HasEffectiveKeyword("Flying").Should().BeTrue();

        Lose(game, inkmoth, untilEndOfTurn: true);

        inkmoth.HasEffectiveKeyword("Flying").Should().BeFalse("the removal is later than the animation (CR 613.7)");
        inkmoth.HasEffectiveKeyword("Infect").Should().BeFalse();
        game.Services.Effects.Compute(inkmoth).Keywords.Should().BeEmpty("the full layer pass answers the same");
        inkmoth.Abilities.Should().BeEmpty();
    }

    [Fact]
    public async Task ANoncreatureThatLosesAllAbilities_HasNoPrintedKeyword()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ingot = await Enter(game, "Darksteel Ingot", copy: false);
        ingot.HasEffectiveKeyword("Indestructible").Should().BeTrue();

        var loses = Lose(game, ingot);

        ingot.HasEffectiveKeyword("Indestructible").Should().BeFalse();
        End(game, loses);
        ingot.HasEffectiveKeyword("Indestructible").Should().BeTrue();
    }

    [Theory]
    [InlineData("Darksteel Citadel", "Indestructible")]
    [InlineData("Ketria Triome", "Cycling")]
    public async Task ALandWhoseTypeIsSet_HasNoPrintedKeyword_UntilTheEffectEnds(string name, string keyword)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var land = await Enter(game, name, copy: false);
        game.Services.Effects.Compute(land).Keywords.Should().Contain(keyword);

        var moon = (Permanent)await game.EnterAsync(game.Alice, "Blood Moon");
        await game.ResolveAsync();

        game.Services.Effects.Compute(land).Keywords.Should().NotContain(keyword, "its rules text is gone (CR 305.7)");
        land.HasEffectiveKeyword(keyword).Should().BeFalse();

        game.Leave(moon, ZoneType.Graveyard);
        land.HasEffectiveKeyword(keyword).Should().BeTrue();
    }

    // ---- CR 305.7

    [Fact]
    public async Task ALandWhoseTypeIsSetKeepsTheNewTypesManaAbility_UntilItLosesAllAbilities()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var mutavault = await Enter(game, "Mutavault", copy: false);
        var animate = mutavault.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        await game.EnterAsync(game.Alice, "Blood Moon");
        await game.ResolveAsync();

        mutavault.Abilities.Should().BeEmpty("its rules text is gone");
        Mana(game, mutavault).Should().ContainSingle().Which.ManaGenerated.ToString().Should().Contain("R");
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, animate)).Should().BeFalse();

        Lose(game, mutavault);
        Mana(game, mutavault).Should().BeEmpty();
    }

    // ---- CR 707.2, 712, 708

    [Fact]
    public async Task APermanentThatBecomesACopyWhileItHasNoAbilitiesHasNone()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var bears = await Enter(game, "Grizzly Bears", copy: false);
        var warden = await Enter(game, "Soul Warden", copy: false);
        var loses = Lose(game, bears);
        using (game.Game.EnterScope()) CopyEffects.RegisterCopy(game.Services.Effects, bears, warden);
        var life = game.Alice.LifeTotal;

        bears.Abilities.Should().BeEmpty();
        await game.EnterAsync(game.Alice, "Ornithopter");
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life + 1, "only the real Soul Warden triggers");

        End(game, loses);
        await game.EnterAsync(game.Alice, "Ornithopter");
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life + 3);
    }

    [Fact]
    public async Task ACopyOfAPermanentThatLostItsAbilitiesHasThem()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ballista = await Ballista(game, game.Alice, copy: false);
        ballista.Counters.Count(CounterType.PlusOnePlusOne).Should().BePositive();
        var elves = await Enter(game, "Llanowar Elves", copy: false);
        Lose(game, elves);

        Permanent token;
        using (game.Game.EnterScope())
            token = TokenFactory.CreateCopies(elves, game.Alice, 1, game.Services.Zones).Single();
        await game.ResolveAsync();

        Mana(game, token).Should().ContainSingle("losing abilities is no copiable value (CR 707.2)");
    }

    [Fact]
    public async Task AFaceDownPermanentKeepsItsOwnAbilitiesAndNoPrintedOne()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var warden = await Enter(game, "Soul Warden", copy: false);
        var life = game.Alice.LifeTotal;
        var own = new KeywordAbility("Ward", warden, game.Alice, arg: 2);
        using (game.Game.EnterScope())
        {
            warden.MarkFaceDown();
            warden.AddAbility(own);
            warden.MarkFaceDownIntrinsicAbility(own);
        }

        warden.Abilities.Should().Equal(own);
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life);

        Give(game, warden, "given");
        Texts(warden).Should().Equal("given");

        using (game.Game.EnterScope()) warden.TurnFaceUp();
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(life + 1);
    }

    // ---- the bot's copy of the game

    [Fact]
    public async Task ACopiedGameHasNoLostAbility()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var ballista = await Ballista(game, game.Alice, copy: false);
        var elves = await Enter(game, "Llanowar Elves", copy: false);
        Lose(game, ballista);
        Lose(game, elves);

        var cards = GameStateCloner.Clone([game.Alice, game.Bob]).CardMap;

        ((Permanent)cards[ballista.InstanceId]).Abilities.Should().BeEmpty();
        ((Permanent)cards[elves.InstanceId]).Abilities.Should().BeEmpty();
    }

    // ---- helpers

    private static ContinuousEffect Lose(TestGame game, Permanent permanent, bool untilEndOfTurn = false)
    {
        var effect = untilEndOfTurn ? AbilityEffects.LoseAllUntilEndOfTurn(permanent) : AbilityEffects.LoseAll(permanent);
        using (game.Game.EnterScope()) game.Services.Effects.Register(effect);
        return effect;
    }

    private static void End(TestGame game, ContinuousEffect effect)
    {
        using (game.Game.EnterScope()) game.Services.Effects.Unregister(effect);
    }

    private static GrantedAbility Marked(string text) => GrantedAbility.Activated(text,
        bearer => new ActivatedAbility(bearer, bearer.Controller!, effects: [new Effect(text, _ => default(ValueTask))]));

    private static DefinedEffect Give(TestGame game, Permanent permanent, string text)
    {
        var effect = AbilityEffects.Gains(permanent, Marked(text));
        using (game.Game.EnterScope())
        {
            game.Services.Effects.Register(effect);
            effect.Sync();
        }
        return effect;
    }

    private static List<string> Texts(Permanent permanent)
    {
        var effects = permanent.ActiveEffects!;
        effects.SyncAbilityGrants();
        return permanent.Abilities.OfType<ActivatedAbility>().SelectMany(a => a.Effects).Select(e => e.Description).ToList();
    }

    private static IReadOnlyList<IManaAbility> Mana(TestGame game, Permanent permanent)
    {
        using (game.Game.EnterScope()) return EffectiveManaAbilities.For(permanent, game.Services.Effects);
    }

    private static ActivatedAbility Ping(Permanent ballista) =>
        ballista.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count > 0);

    private static async Task<Permanent> Ballista(TestGame game, Player player, bool copy)
    {
        var ballista = (Permanent)game.Place(player, "Walking Ballista", ZoneType.Exile);
        Permanent entered;
        if (copy)
        {
            using (game.Game.EnterScope())
                entered = TokenFactory.CreateCopies(ballista, player, 1, game.Services.Zones).Single();
        }
        else
        {
            entered = ballista;
            using (game.Game.EnterScope())
                game.Services.Zones.MoveCard(ballista, ZoneType.Exile, ZoneType.Battlefield, player);
        }
        using (game.Game.EnterScope()) Majik.Core.Services.CountersService.Add(entered, CounterType.PlusOnePlusOne, 3);
        await game.ResolveAsync();
        return entered;
    }

    private static Task<Permanent> Enter(TestGame game, string name, bool copy, Player? player = null) =>
        EnterCard(game, (Card)game.Game.CreateCard(player ?? game.Alice, name), copy, player ?? game.Alice);

    private static Task<Permanent> Enter(TestGame game, CardDefinition print, bool copy) =>
        EnterCard(game, (Card)DefinitionBuild.Build(print, game.Alice), copy, game.Alice);

    // The card entering from hand, or a token copy of it.
    private static async Task<Permanent> EnterCard(TestGame game, Card card, bool copy, Player player)
    {
        if (!copy)
        {
            await game.EnterAsync(player, card);
            await game.ResolveAsync();
            return (Permanent)card;
        }

        game.Place(player, card, ZoneType.Exile);
        Permanent token;
        using (game.Game.EnterScope())
            token = TokenFactory.CreateCopies((Permanent)card, player, 1, game.Services.Zones).Single();
        await game.ResolveAsync();
        return token;
    }
}
