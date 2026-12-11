using Majik.Core.Costs;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// L5 (#4623) — each leaf of the definition records, run in a real game. A fixture definition
/// is built by the one path (<see cref="DefinitionBuild.Build(CardDefinition, Player)"/>), placed
/// with <c>Game.Place</c> and played through the game's own activation and resolution.
/// </summary>
public class DefinitionNodeGameTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private static EffectDef PumpThis(int p, int t) =>
        EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(p), QuantityDef.Of(t));

    private Creature Build(CardDefinition definition, Player? owner = null) =>
        (Creature)DefinitionBuild.Build(definition, owner ?? Alice);

    private Creature OnBattlefield(CardDefinition definition, Player? owner = null)
    {
        var card = Build(definition, owner);
        _game.Place(owner ?? Alice, card);
        return card;
    }

    private static ActivatedAbility AbilityOf(Creature card) => card.Abilities.OfType<ActivatedAbility>().Single();

    private Creature Bear(Player? owner = null)
    {
        var bear = new Creature("Fixture Bear", "{1}{G}", 2, 2);
        bear.SetOwner(owner ?? Alice);
        bear.SetController(owner ?? Alice);
        return _game.Place(owner ?? Alice, bear);
    }

    // CR 514.2 — the cleanup step's sweep of "until end of turn" effects.
    private void EndOfTurn() => _game.Services.Effects.ExpireEndOfTurn();

    // ---- costs: each paid, and refused one short ----

    [Fact]
    public async Task ManaCost_IsPaid_AndRefusedWithoutTheMana()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Firebreather", "{2}{R}", 2, 2)
            .Activated(static c => c.Mana("{R}"), static t => { }, PumpThis(1, 0)));
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeFalse("no mana in the pool");
        _game.AddMana(Alice, "R");
        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();

        card.GetEffectivePower().Should().Be(3);
    }

    [Fact]
    public async Task TapSelf_IsRefusedForACreatureThatCameUnderYourControlThisTurn_AndPaidOtherwise()
    {
        var def = CardDefinition.Creature("Fixture Tapper", "{1}", 1, 1)
            .Activated(static c => c.Tap(), static t => { }, PumpThis(3, 3));
        var sick = Build(def);
        _game.Enter(Alice, sick);
        _game.SetTurn(Alice);
        (await _game.ActivateAsync(Alice, AbilityOf(sick))).Should().BeFalse("CR 302.6: summoning sick");

        var ready = OnBattlefield(def);
        (await _game.ActivateAsync(Alice, AbilityOf(ready))).Should().BeTrue();
        ready.IsTapped.Should().BeTrue();
        await _game.ResolveAsync();
        ready.GetEffectivePower().Should().Be(4);
    }

    [Fact]
    public async Task SacrificeSelf_IsPaid_AndTheSourceIsInTheGraveyard()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Martyr", "{W}", 1, 1)
            .Activated(static c => c.SacrificeSelf(), static t => t.Target("target creature"),
                EffectDef.Grant(new Affected.Target(0), "Indestructible")));
        var bear = Bear();
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card), bear)).Should().BeTrue();
        await _game.ResolveAsync();

        card.Zone.Should().Be(ZoneType.Graveyard);
        bear.HasEffectiveKeyword("Indestructible").Should().BeTrue();
    }

    [Fact]
    public async Task SacrificeAnArtifact_IsRefusedWithoutOne_AndSacrificesOneWithIt()
    {
        var atog = OnBattlefield(CardDefinition.Creature("Fixture Atog", "{1}{R}", 1, 2)
            .Activated(static c => c.Sacrifice(ObjectFilter.Is(CardType.Artifact), "an artifact"), static t => { }, PumpThis(2, 2)));
        _game.SetTurn(Alice);
        (await _game.ActivateAsync(Alice, AbilityOf(atog))).Should().BeFalse("no artifact to sacrifice");

        var rock = new Artifact("Fixture Rock", "{1}");
        rock.SetOwner(Alice);
        rock.SetController(Alice);
        _game.Place(Alice, rock);
        (await _game.ActivateAsync(Alice, AbilityOf(atog))).Should().BeTrue();
        await _game.ResolveAsync();

        rock.Zone.Should().Be(ZoneType.Graveyard);
        atog.GetEffectivePower().Should().Be(3);
    }

    [Fact]
    public async Task SacrificeAnotherCreature_NeverSacrificesTheSourceItself()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Cannibal", "{B}", 1, 1)
            .Activated(static c => c.Sacrifice(ObjectFilter.Is(CardType.Creature) & ObjectFilter.Other, "another creature"),
                static t => { }, PumpThis(2, 2)));
        _game.SetTurn(Alice);
        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeFalse("\"another\" excludes the source");

        var bear = Bear();
        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();
        bear.Zone.Should().Be(ZoneType.Graveyard);
        card.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task SacrificeAnotherCreatureYouControl_IsPaidByTheSourcesNewController()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Cannibal", "{B}", 1, 1)
            .Activated(static c => c.Sacrifice(
                    ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl & ObjectFilter.Other, "another creature you control"),
                static t => { }, PumpThis(2, 2)));
        var alicesBear = Bear();
        _game.Services.Effects.Register(Majik.Core.Effects.ControlEffects.Gain(card, Bob));
        card.Controller.Should().BeSameAs(Bob);
        var bobsBear = Bear(Bob);
        _game.SetTurn(Bob);

        // CR 109.5, 602.2 — "you" is the controller paying the cost, not the one the card was built for.
        (await _game.ActivateAsync(Bob, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();

        bobsBear.Zone.Should().Be(ZoneType.Graveyard);
        alicesBear.Zone.Should().Be(ZoneType.Battlefield);
        card.GetEffectivePower().Should().Be(3);
    }

    [Fact]
    public async Task Discard_IsRefusedWithAnEmptyHand_AndDiscardsTheCard()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Imp", "{1}{B}", 1, 1)
            .Activated(static c => c.Mana("{B}").Discard(), static t => { }, EffectDef.Grant(new Affected.ThisObject(), "Flying")));
        _game.SetTurn(Alice);
        _game.AddMana(Alice, "B");
        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeFalse("nothing to discard");

        var spare = _game.Place(Alice, new Creature("Fixture Spare", "{1}", 1, 1), ZoneType.Hand);
        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();

        spare.Zone.Should().Be(ZoneType.Graveyard);
        card.HasEffectiveKeyword("Flying").Should().BeTrue();
    }

    [Fact]
    public void FilteredDiscard_AndSacrificeOfSeveral_BindSharedCosts()
    {
        var filtered = CardDefinition.Creature("Fixture Filtered", "{1}", 1, 1)
            .Activated(static c => c.Mana("{1}"), static t => { }, PumpThis(1, 1));
        var discard = new CostDef.Discard(1, ObjectFilter.Is(CardType.Creature));
        var several = new CostDef.Sacrifice(ObjectFilter.Any, 2, "two permanents");
        var card = Build(filtered);

        var context = new CostContext(card, Alice);
        discard.Bind(context).Should().BeOfType<DiscardFilteredCost>();
        several.Bind(context).Should().BeOfType<SacrificeFilteredCost>().Which.SacrificeCount.Should().Be(2);
    }

    // ---- ModifyPt ----

    [Theory]
    [InlineData(1, 0, 3, 2)]
    [InlineData(-2, -1, 0, 1)]
    [InlineData(0, 0, 2, 2)]
    public async Task ModifyPt_GivesTheNumbersAsPrinted_AndEndsInCleanup(int p, int t, int power, int toughness)
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Shifter", "{1}", 2, 2)
            .Activated(static c => c.Mana("{0}"), static t => { }, PumpThis(p, t)));
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();
        card.GetEffectivePower().Should().Be(power);
        card.GetEffectiveToughness().Should().Be(toughness);

        EndOfTurn();
        card.GetEffectivePower().Should().Be(2, "CR 514.2: until end of turn");
        card.GetEffectiveToughness().Should().Be(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task ModifyPt_WithX_FixesTheAnnouncedXAsItResolves(int x)
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Witch", "{1}{B}", 1, 1)
            .Activated(static c => c.Mana("{X}{B}"), static t => t.Target("target creature"),
                EffectDef.Pump(new Affected.Target(0), QuantityDef.AnnouncedX, QuantityDef.Of(0))));
        var bear = Bear();
        _game.SetTurn(Alice);
        _game.AddMana(Alice, new string('B', x + 1));
        _game.Script(Alice).QueueX(x);

        (await _game.ActivateAsync(Alice, AbilityOf(card), bear)).Should().BeTrue();
        await _game.ResolveAsync();

        bear.GetEffectivePower().Should().Be(2 + x);
        EndOfTurn();
        bear.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task ModifyPt_WithNegatedX_TakesPowerAway()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Drainer", "{1}{B}", 1, 1)
            .Activated(static c => c.Mana("{X}"), static t => t.Target("target creature"),
                EffectDef.Pump(new Affected.Target(0), new QuantityDef.Negated(QuantityDef.AnnouncedX), QuantityDef.Of(0))));
        var bear = Bear();
        _game.SetTurn(Alice);
        _game.AddMana(Alice, "11");
        _game.Script(Alice).QueueX(2);

        (await _game.ActivateAsync(Alice, AbilityOf(card), bear)).Should().BeTrue();
        await _game.ResolveAsync();

        bear.GetEffectivePower().Should().Be(0);
    }

    // ---- GrantKeywords ----

    [Fact]
    public async Task GrantKeywords_GrantsEachKeyword_AndTheyEndInCleanup()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Teacher", "{1}", 1, 1)
            .Activated(static c => c.Mana("{0}"), static t => t.Target("target creature"),
                EffectDef.Grant(new Affected.Target(0), "Flying", "First strike")));
        var bear = Bear();
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card), bear)).Should().BeTrue();
        await _game.ResolveAsync();
        bear.HasEffectiveKeyword("Flying").Should().BeTrue();
        bear.HasEffectiveKeyword("First strike").Should().BeTrue();

        EndOfTurn();
        bear.HasEffectiveKeyword("Flying").Should().BeFalse();
        bear.HasEffectiveKeyword("First strike").Should().BeFalse();
    }

    // ---- who is affected ----

    [Fact]
    public async Task ThisObject_AfterTheSourceLeft_IsNothing()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Goner", "{B}", 1, 1)
            .Activated(static c => c.SacrificeSelf(), static t => { }, PumpThis(5, 5)));
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();

        card.Zone.Should().Be(ZoneType.Graveyard);
        _game.Services.Effects.EffectCount.Should().Be(0, "CR 400.7: last-known information is for reading, never for being affected");
    }

    [Fact]
    public async Task ThisObject_ThatIsNotACreatureAsItResolves_IsStillAffected_AndCountsOnceItIsOne()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Firebreather", "{2}{R}", 2, 2)
            .Activated(static c => c.Mana("{0}"), static t => { }, PumpThis(1, 0)));
        var notACreature = Majik.Core.Effects.TypeEffects.NotACreature(card);
        card.ActiveEffects!.Register(notACreature);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();
        card.ActiveEffects.Unregister(notACreature);

        // CR 611.2c, 208.3 — the effect modifies the object the words name; its power counts once it is a creature.
        card.GetEffectivePower().Should().Be(3);
    }

    [Fact]
    public async Task Target_ThatIsIllegalAsTheAbilityResolves_IsNotAffected()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Pointer", "{1}", 1, 1)
            .Activated(static c => c.Mana("{0}"), static t => t.Target("target creature"),
                EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(3), QuantityDef.Of(3))));
        var bear = Bear();
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card), bear)).Should().BeTrue();
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();

        _game.Services.Effects.EffectCount.Should().Be(0, "CR 608.2b: an illegal target does nothing");
    }

    [Fact]
    public async Task Each_IsLockedAsItResolves_ACreatureEnteringAfterwardsIsNotAffected()
    {
        var card = OnBattlefield(CardDefinition.Creature("Fixture Herald", "{2}{W}", 2, 2)
            .Activated(static c => c.Mana("{0}"), static t => { },
                EffectDef.Grant(new Affected.Each(Selector.Permanents(ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl)), "Vigilance")));
        var bear = Bear();
        var enemy = Bear(Bob);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(card))).Should().BeTrue();
        await _game.ResolveAsync();
        var late = Bear();

        card.HasEffectiveKeyword("Vigilance").Should().BeTrue();
        bear.HasEffectiveKeyword("Vigilance").Should().BeTrue();
        enemy.HasEffectiveKeyword("Vigilance").Should().BeFalse("only creatures you control");
        late.HasEffectiveKeyword("Vigilance").Should().BeFalse("CR 611.2c: the set is locked in as the effect resolves");
    }

    // ---- links ----

    private CardDefinition Bodyguard() => CardDefinition.Creature("Fixture Bodyguard", "{W}", 2, 1)
        .WithAbility(new AsEntersChoiceDef(
            ChoiceSlot.Creature, ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl & ObjectFilter.Other,
            "Choose another creature you control"))
        .Activated(static c => c.SacrificeSelf(), static t => { },
            EffectDef.Grant(new Affected.Linked(new LinkDef.Chosen(ChoiceSlot.Creature)), "Indestructible"));

    [Fact]
    public async Task Linked_IsReadAfterTheSourceWasSacrificedAsACost()
    {
        var chosen = Bear();
        var other = Bear();
        var guard = Build(Bodyguard());
        _game.Script(Alice).QueueChoice(options => [options.Single(o => ReferenceEquals(o, chosen))]);
        await _game.EnterAsync(Alice, guard);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(guard))).Should().BeTrue();
        await _game.ResolveAsync();

        guard.Zone.Should().Be(ZoneType.Graveyard);
        chosen.HasEffectiveKeyword("Indestructible").Should().BeTrue("CR 113.7a: the sacrificed Bodyguard still reads its choice");
        other.HasEffectiveKeyword("Indestructible").Should().BeFalse();
    }

    [Fact]
    public async Task AsEntersChoice_NeverOffersTheEnteringCreatureItself_AndWithNoOtherNothingIsChosen()
    {
        var guard = Build(Bodyguard());
        await _game.EnterAsync(Alice, guard);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, AbilityOf(guard))).Should().BeTrue();
        await _game.ResolveAsync();

        guard.Zone.Should().Be(ZoneType.Graveyard);
        // No creature to choose: no prompt was raised (an unqueued choice would have thrown) and nothing was granted.
        Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().NotContain(p => p.HasEffectiveKeyword("Indestructible"));
    }

    // ---- modal spells ----

    private CardDefinition ModalTrick() => CardDefinition.Instant("Fixture Trick", "{R}")
        .Spell(static t => { }, new EffectDef.Modal(1, 1, Seq.Of(
            new ModeDef("Target creature gets +1/+1 and gains first strike.", Seq.Of(TargetSpec.Target("target creature")),
                new EffectDef.Sequence(Seq.Of(
                    EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)),
                    EffectDef.Grant(new Affected.Target(0), "First strike")))),
            new ModeDef("Target Pirate gets +1/+1 and gains double strike.", Seq.Of(TargetSpec.Target("target Pirate")),
                new EffectDef.Sequence(Seq.Of(
                    EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)),
                    EffectDef.Grant(new Affected.Target(0), "Double strike")))))));

    private Instant Trick()
    {
        var spell = (Instant)DefinitionBuild.Build(ModalTrick(), Alice);
        return _game.Place(Alice, spell, ZoneType.Hand);
    }

    [Fact]
    public async Task Modal_FirstMode_DoesWhatItSays()
    {
        var spell = Trick();
        var bear = Bear();
        _game.SetTurn(Alice);
        _game.AddMana(Alice, "R");
        _game.Script(Alice).QueueMode(0);

        (await _game.CastAsync(Alice, spell, bear)).Should().BeTrue();
        await _game.ResolveAsync();

        bear.GetEffectivePower().Should().Be(3);
        bear.HasEffectiveKeyword("First strike").Should().BeTrue();
        bear.HasEffectiveKeyword("Double strike").Should().BeFalse();
    }

    [Fact]
    public async Task Modal_SecondMode_UsesItsOwnTarget()
    {
        var spell = Trick();
        var pirate = new Creature("Fixture Pirate", "{1}{B}", 2, 1, subtypes: [CardSubtype.Pirate]);
        pirate.SetOwner(Alice);
        pirate.SetController(Alice);
        _game.Place(Alice, pirate);
        var bear = Bear();
        _game.SetTurn(Alice);
        _game.AddMana(Alice, "R");
        _game.Script(Alice).QueueMode(1);

        (await _game.CastAsync(Alice, spell, pirate)).Should().BeTrue();
        await _game.ResolveAsync();

        pirate.HasEffectiveKeyword("Double strike").Should().BeTrue();
        pirate.GetEffectivePower().Should().Be(3);
        bear.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task Modal_AModeWithNoLegalTarget_CannotBeChosen()
    {
        var spell = Trick();
        Bear();
        _game.SetTurn(Alice);
        _game.AddMana(Alice, "R");
        _game.Script(Alice).QueueMode(1);

        (await _game.CastAsync(Alice, spell)).Should().BeFalse("CR 700.2a: no Pirate to target, so that mode is not available");
    }
}
