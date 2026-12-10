using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4619 (structural step 8.10) — the cards whose behaviour the engine used to
/// reach by naming their factory, played in a real game. Each card is built by
/// name, as a deck card is, and named here only as a string: these tests hold
/// whether the engine reaches the behaviour through a factory or through the
/// mechanism that replaced the reference.
/// </summary>
public class CardsBehindSharedMechanismsTests
{
    private readonly TestGame _game = new(
        alice: new(Deck: ["Mountain", "Grizzly Bears", "Lightning Bolt", "Island", "Forest", "Swamp"]),
        bob: new(Deck: ["Plains", "Plains", "Plains"]));

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private static IEnumerable<string> Names(IEnumerable<ICard> cards) => cards.Select(c => c.Name);

    // ── Spells whose definition a one-card template used to fetch ──────────

    [Theory]
    [InlineData("Arc Trail")]
    [InlineData("Boulder Dash")]
    public async Task TwoDamageToOneTarget_AndOneToAnother(string name)
    {
        var bear = _game.Place(Bob, new Creature("Bear", "{1}{G}", 2, 2));
        var spell = _game.Place(Alice, name, ZoneType.Hand);
        _game.AddMana(Alice, "1R");

        (await _game.CastAsync(Alice, spell, bear, Bob)).Should().BeTrue();
        await _game.ResolveAsync();

        bear.Zone.Should().Be(ZoneType.Graveyard, "2 damage to the first target (CR 704.5g)");
        Bob.LifeTotal.Should().Be(19, "1 damage to the other target");
    }

    [Fact]
    public async Task Exsanguinate_DrainsX_AndGainsWhatWasLost()
    {
        var spell = _game.Place(Alice, "Exsanguinate", ZoneType.Hand);
        _game.AddMana(Alice, "BBBBB");
        _game.Script(Alice).QueueX(3);

        (await _game.CastAsync(Alice, spell)).Should().BeTrue();
        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(17);
        Alice.LifeTotal.Should().Be(23);
    }

    [Fact]
    public async Task Stargaze_LooksAtTwiceX_KeepsX_AndLosesX()
    {
        var spell = _game.Place(Alice, "Stargaze", ZoneType.Hand);
        _game.AddMana(Alice, "BBBB");
        _game.Script(Alice).QueueX(2);

        (await _game.CastAsync(Alice, spell)).Should().BeTrue();
        await _game.ResolveAsync();

        Names(Alice.Zones.Hand.GetCards()).Should().BeEquivalentTo(["Mountain", "Grizzly Bears"]);
        Names(Alice.Zones.Graveyard.GetCards()).Should().Contain(["Lightning Bolt", "Island"]);
        Names(Alice.Zones.Library.GetCards()).Should().Equal("Forest", "Swamp");
        Alice.LifeTotal.Should().Be(18);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task WelcomeToTheFold_TakesACreatureOfToughnessTwoOrLess(int toughness, bool taken)
    {
        var creature = _game.Place(Bob, new Creature("Wall", "{1}{W}", 0, toughness));
        var spell = _game.Place(Alice, "Welcome to the Fold", ZoneType.Hand);
        _game.AddMana(Alice, "2UU");

        (await _game.CastAsync(Alice, spell, creature)).Should().BeTrue();
        await _game.ResolveAsync();

        // CR 613.2: control is a layer-2 effect, read through the effects service.
        _game.Services.Effects.EffectiveController(creature).Should().BeSameAs(taken ? Alice : Bob);
    }

    [Fact]
    public async Task Aetherize_ReturnsTheAttackers_ToTheirOwnersHand()
    {
        var attacker = _game.Place(Bob, new Creature("Raider", "{1}{R}", 2, 2));
        var bystander = _game.Place(Bob, new Creature("Guard", "{1}{W}", 1, 1));
        var spell = _game.Place(Alice, "Aetherize", ZoneType.Hand);
        _game.Place(Alice, "Island");
        _game.Place(Alice, "Island");
        _game.Place(Alice, "Island");
        _game.Place(Alice, "Island");

        _game.Script(Bob).QueueAttackers(new CombatPlan(new[] { new AttackerDeclaration(attacker, Alice) }));
        // Alice passes until attackers are declared, then casts.
        var cast = false;
        _game.Services.EventBus.Subscribe<Majik.Core.Events.StepStartedEvent>(e =>
        {
            if (e.StepType == StepStateType.DeclareAttackers && !cast)
            {
                cast = true;
                _game.Script(Alice).QueuePriority(new PriorityAction.CastSpell(spell, []));
            }
        });

        await _game.RunTurnAsync(Bob);

        cast.Should().BeTrue();
        attacker.Zone.Should().Be(ZoneType.Hand);
        Bob.Zones.Hand.GetCards().Should().Contain(attacker);
        bystander.Zone.Should().Be(ZoneType.Battlefield, "it was not attacking");
        Alice.LifeTotal.Should().Be(20, "the attacker left combat before damage");
    }

    // ── Resolution bodies a text template shares with a card ───────────────

    [Fact]
    public async Task GrappleWithThePast_MillsThree_ThenReturnsACreatureOrLand()
    {
        var spell = _game.Place(Alice, "Grapple with the Past", ZoneType.Hand);
        _game.AddMana(Alice, "1G");
        _game.Script(Alice).QueueFromPile(pile => pile.Single(c => c.Name == "Grizzly Bears"));

        (await _game.CastAsync(Alice, spell)).Should().BeTrue();
        await _game.ResolveAsync();

        Names(Alice.Zones.Hand.GetCards()).Should().Equal("Grizzly Bears");
        Names(Alice.Zones.Graveyard.GetCards()).Should().Contain(["Mountain", "Lightning Bolt"]);
        Names(Alice.Zones.Library.GetCards()).Should().Equal("Island", "Forest", "Swamp");
    }

    [Fact]
    public async Task PsychoticEpisode_PutsTheChosenRevealedCard_OnTheBottom()
    {
        var kept = _game.Place(Bob, "Mountain", ZoneType.Hand);
        var chosen = _game.Place(Bob, "Lightning Bolt", ZoneType.Hand);
        var spell = _game.Place(Alice, "Psychotic Episode", ZoneType.Hand);
        _game.AddMana(Alice, "1BB");
        _game.Script(Alice).QueueFromRevealed(chosen);

        (await _game.CastAsync(Alice, spell, Bob)).Should().BeTrue();
        await _game.ResolveAsync();

        Bob.Zones.Hand.GetCards().Should().Equal(kept);
        Bob.Zones.Library.GetCards().Last().Should().BeSameAs(chosen);
        Bob.Zones.Library.Count.Should().Be(4);
    }

    // ── Devotion (CR 700.5) ────────────────────────────────────────────────

    [Theory]
    [InlineData(true, 20)]
    [InlineData(false, 17)]
    public async Task ThassasRebuff_AsksForTheDevotionToBlue(bool devoted, int aliceLife)
    {
        if (devoted) _game.Place(Alice, new Creature("Adept", "{U}{U}", 1, 1));
        var rebuff = _game.Place(Alice, "Thassa's Rebuff", ZoneType.Hand);
        var bolt = _game.Place(Bob, "Lightning Bolt", ZoneType.Hand);
        _game.SetTurn(Bob);
        _game.AddMana(Bob, "R");
        _game.AddMana(Alice, "1U");

        (await _game.CastAsync(Bob, bolt, Alice)).Should().BeTrue();
        (await _game.CastAsync(Alice, rebuff, _game.Services.Stack.Top!)).Should().BeTrue();
        await _game.ResolveAsync();

        // Devotion 2: Bob cannot pay {2} and the Bolt is countered. Devotion 0
        // asks for nothing (CR 118.5).
        Alice.LifeTotal.Should().Be(aliceLife);
    }

    [Fact]
    public async Task GrayMerchant_DrainsTheDevotionToBlack()
    {
        _game.Place(Alice, new Creature("Shade", "{B}{B}", 1, 1));

        _game.Enter(Alice, "Gray Merchant of Asphodel");
        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(16, "devotion to black is 4: {B}{B} and the Merchant's own {3}{B}{B}");
        Alice.LifeTotal.Should().Be(24);
    }

    // ── Tokens and mana two cards make the same way ────────────────────────

    [Fact]
    public async Task KhalniGarden_MakesAZeroOneGreenPlant()
    {
        _game.Enter(Alice, "Khalni Garden");
        await _game.ResolveAsync();

        var plant = Alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Subject;
        plant.Name.Should().Be("Plant");
        plant.IsToken.Should().BeTrue();
        (plant.GetEffectivePower(), plant.GetEffectiveToughness()).Should().Be((0, 1));
        CardColors.GetColors(plant).Should().BeEquivalentTo([ManaColor.Green]);
    }

    [Fact]
    public async Task CrumblingVestige_AddsOneMana_AsItEnters()
    {
        _game.Enter(Alice, "Crumbling Vestige");
        await _game.ResolveAsync();

        Alice.ManaPool.Total.Should().Be(1, "one mana of any color (CR 106.1b)");
        Alice.ManaPool.Colorless.Should().Be(0);
    }

    [Fact]
    public async Task UrzasSaga_MakesAConstruct_ThatCountsArtifacts()
    {
        _game.Place(Alice, new Artifact("Bauble", "{0}"));
        var saga = (Permanent)_game.Place(Alice, "Urza's Saga");

        saga.SagaState!.AdvanceAndChapter();
        await DrainAsync();

        var construct = Alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Subject;
        construct.Name.Should().Be("Construct");
        construct.IsToken.Should().BeTrue();
        CurrentTypes.HasType(construct, CardType.Artifact).Should().BeTrue();
        CardColors.GetColors(construct).Should().BeEmpty();
        // The Bauble and the Construct itself.
        (construct.GetEffectivePower(), construct.GetEffectiveToughness()).Should().Be((2, 2));
    }

    // ── A Saga returns transformed (CR 714.4, 712.8) ───────────────────────

    [Theory]
    [InlineData("Fable of the Mirror-Breaker", "Reflection of Kiki-Jiki")]
    [InlineData("The Legend of Roku", "Avatar Roku")]
    [InlineData("The Restoration of Eiganjo", "Architect of Restoration")]
    public async Task FinalChapter_ExilesTheSaga_AndReturnsItsOtherFace(string front, string back)
    {
        var saga = (Permanent)_game.Place(Alice, front);
        saga.Counters.Add(CounterType.Loyalty, 2);
        var source = saga.Ref;
        await saga.SagaState!.AdvanceAndChapterAsync();
        await DrainAsync();

        Alice.Zones.Exile.GetCards().Should().BeEmpty();
        Alice.Zones.Battlefield.GetCards().Should().ContainSingle().Which.Should().BeSameAs(saga);
        saga.Ref.Should().NotBe(source);
        saga.GetEffectiveName().Should().Be(back);
        saga.Controller.Should().BeSameAs(Alice);
        CurrentTypes.HasType(saga, CardType.Creature).Should().BeTrue();

        _game.Services.Zones.MoveCardTo(saga, ZoneType.Graveyard);
        Alice.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Should().BeSameAs(saga);
        saga.GetEffectiveName().Should().Be(front);
        saga.MdfcState!.IsBackFace.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinalChapter_UsesTheSourceAndControllerFromWhenItTriggered(bool blink)
    {
        const string name = "Fable of the Mirror-Breaker // Reflection of Kiki-Jiki";
        var saga = (Permanent)_game.Place(Alice, name, ZoneType.Hand);
        var zones = _game.Services.Zones;
        zones.MoveCardTo(saga, ZoneType.Battlefield, Bob);
        var print = EmbeddedCardRepository.Shared.GetByName(name)!;
        SagaBinder.Bind(saga, print, zones: zones, triggers: _game.Services.Triggers).Should().BeTrue();
        saga.Counters.Add(CounterType.Loyalty, 2);
        await saga.SagaState!.AdvanceAndChapterAsync();
        _game.Services.Triggers.PutPendingTriggersOnStack(Bob);
        _game.Services.Stack.Count.Should().Be(1);

        if (blink)
        {
            zones.MoveCardTo(saga, ZoneType.Exile);
            zones.MoveCardTo(saga, ZoneType.Battlefield, Alice);
        }
        else
        {
            saga.ChangeController(Alice);
        }
        var beforeResolution = saga.Ref;
        await _game.ResolveAsync();

        saga.Zone.Should().Be(ZoneType.Battlefield);
        saga.MdfcState!.IsBackFace.Should().Be(!blink);
        if (blink) saga.Ref.Should().Be(beforeResolution);
        saga.Controller.Should().BeSameAs(blink ? Alice : Bob);
    }

    [Fact]
    public async Task ReflectionOfKikiJiki_FromTheSaga_CopiesThroughTheGamesServices()
    {
        var saga = (Permanent)_game.Place(Alice, "Fable of the Mirror-Breaker");
        _game.SetAgent(Alice, new DeterministicBotAgent());
        for (var chapter = 1; chapter <= 3; chapter++)
        {
            saga.SagaState?.AdvanceAndChapter();
            await DrainAsync();
        }

        var reflection = saga;
        reflection.GetEffectiveName().Should().Be("Reflection of Kiki-Jiki");
        reflection.HasSummoningSickness = false;
        var bear = _game.Place(Alice, new Creature("Bear", "{1}{G}", 2, 2));
        _game.SetAgent(Alice, _game.Script(Alice));
        _game.AddMana(Alice, "1");

        var copy = reflection.EffectiveAbilities.OfType<Majik.Core.Abilities.IActivatedAbility>().Single();
        (await _game.ActivateAsync(Alice, copy, bear)).Should().BeTrue();
        await _game.ResolveAsync();

        Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Bear").Should().Be(2, "a token copy of the Bear");
    }

    // ── A cost the card prints (CR 118.9) ──────────────────────────────────

    [Fact]
    public void Asmoranomardicadaistinaculdacar_OffersItsHybridCost_OnceACardWasDiscarded()
    {
        var card = _game.Place(Alice, "Asmoranomardicadaistinaculdacar", ZoneType.Hand);
        var probes = AlternativeCostProbeRegistry.CreateDefault();
        var context = _game.Context(Alice);

        probes.CandidatesFor(card, Alice, context).OfType<DiscardedThisTurnAlternativeCost>()
            .Should().BeEmpty("nothing was discarded this turn");

        context.TurnState!.RecordCardDiscarded(Alice);

        var cost = probes.CandidatesFor(card, Alice, context).OfType<DiscardedThisTurnAlternativeCost>()
            .Should().ContainSingle().Subject;
        cost.AlternativeManaCost.HybridPips.Should().ContainSingle();
        cost.CanCastFor(card, Alice).Should().BeTrue();

        // Another card in the same hand has no such cost.
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        probes.CandidatesFor(bolt, Alice, context).OfType<DiscardedThisTurnAlternativeCost>().Should().BeEmpty();
    }

    // ── "Tap it; it doesn't untap during its controller's next untap step" ─

    [Fact]
    public async Task FrostwalkBastionsRider_KeepsTheCreatureTapped_ThroughOneUntapStep()
    {
        var victim = _game.Place(Bob, new Creature("Bear", "{1}{G}", 2, 2));

        Majik.Core.CardData.Factories.FrostwalkBastionFactory.ApplyCombatRider(victim, _game.Services.EventBus, Alice);
        victim.IsTapped.Should().BeTrue("CR 701.21a");

        await _game.RunTurnAsync(Bob, turn: 2);
        victim.IsTapped.Should().BeTrue("it does not untap during its controller's next untap step (CR 502.3)");

        await _game.RunTurnAsync(Alice, turn: 3);
        await _game.RunTurnAsync(Bob, turn: 4);
        victim.IsTapped.Should().BeFalse("the step after that untaps it");
    }

    private async Task DrainAsync()
    {
        _game.Services.Triggers.PutPendingTriggersOnStack(Alice);
        await _game.ResolveAsync();
    }

    /// <summary>CR 702.139b — a companion's condition is found through the
    /// member its factory declares, not a list of names in the rules.</summary>
    [Theory]
    [InlineData("Kaheera, the Orphanguard")]
    [InlineData("Lurrus of the Dream-Den")]
    [InlineData("Yorion, Sky Nomad")]
    public void ACompanionsCondition_IsFoundByName(string name)
    {
        Majik.Core.Rules.CompanionRestrictions.For(name).Should().NotBeNull();
        Majik.Core.Rules.CompanionRestrictions.Names.Should().Contain(name);
        Majik.Core.Rules.CompanionRestrictions.For("Grizzly Bears").Should().BeNull();
    }
}
