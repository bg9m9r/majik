using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Payments;

/// <summary>
/// CR 107.4h (#5451) — {S} is paid only with mana from a snow source, in
/// activation costs and mana costs alike. CR 107.4f (#5452) — a Phyrexian
/// symbol in an activation cost is paid with its colour or 2 life, as in a
/// spell's cost.
/// </summary>
public class SnowAndPhyrexianCostsTests : IDisposable
{
    private readonly TestGame _game = new();
    public void Dispose() => _game.Dispose();

    private Player Alice => _game.Alice;

    private Card[] Lands(string name, int count, Player? player = null) =>
        Enumerable.Range(0, count).Select(_ => _game.Place(player ?? Alice, name)).ToArray();

    private static IActivatedAbility Ability(ICard card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    // The lands under test are snow lands with a mana ability of their own:
    // tapped, they pay nothing towards their own animation.
    private Card TappedPermanent(string name)
    {
        var card = _game.Place(Alice, name);
        ((Permanent)card).Tap();
        return card;
    }

    private static int Tapped(IEnumerable<Card> lands) => lands.Cast<Permanent>().Count(l => l.IsTapped);

    private void TapForMana(Card land) =>
        _game.ActAsync(Alice, new PriorityAction.ActivateManaAbility(land, land.Abilities.OfType<IManaAbility>().First()))
            .GetAwaiter().GetResult().Should().BeTrue();

    // ── Snow ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SnowActivation_IsRefused_WithLandsThatAreNotSnow()
    {
        var haven = TappedPermanent("Faceless Haven");
        var forests = Lands("Forest", 4);

        var activated = await _game.ActivateAsync(Alice, Ability(haven));

        activated.Should().BeFalse("only mana from a snow source pays {S} (CR 107.4h)");
        Tapped(forests).Should().Be(0);
    }

    [Fact]
    public async Task SnowActivation_IsPaid_ByManaOfAnyTypeFromSnowSources()
    {
        var haven = TappedPermanent("Faceless Haven");
        var snow = new[] { Lands("Snow-Covered Forest", 1)[0], Lands("Snow-Covered Island", 1)[0], Lands("Scrying Sheets", 1)[0] };

        (await _game.ActivateAsync(Alice, Ability(haven))).Should().BeTrue("green, blue and colorless snow mana each pay {S}");
        await _game.ResolveAsync();

        Tapped(snow).Should().Be(3);
        ((Permanent)haven).IsEffectivelyCreature().Should().BeTrue();
    }

    [Fact]
    public async Task SnowAndGeneric_AutoPay_KeepsTheSnowManaForTheSnowSymbol()
    {
        var bastion = TappedPermanent("Frostwalk Bastion");
        var snow = Lands("Snow-Covered Forest", 1)[0];
        var plain = Lands("Forest", 1)[0];

        (await _game.ActivateAsync(Alice, Ability(bastion))).Should().BeTrue();

        Tapped([snow, plain]).Should().Be(2);
        Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task FloatingMana_PaysSnow_OnlyIfItWasMadeBySnowSource()
    {
        var bastion = TappedPermanent("Frostwalk Bastion");
        var plain = Lands("Forest", 2);
        TapForMana(plain[0]);
        TapForMana(plain[1]);

        (await _game.ActivateAsync(Alice, Ability(bastion))).Should().BeFalse();
        Alice.ManaPool.Total.Should().Be(2, "the refused activation spent nothing");

        var snow = Lands("Snow-Covered Forest", 1)[0];
        TapForMana(snow);
        (await _game.ActivateAsync(Alice, Ability(bastion))).Should().BeTrue();

        Alice.ManaPool.Units.Should().ContainSingle().Which.Snow.Should().BeFalse("the snow mana paid {S}, one Forest's the {1}");
    }

    [Fact]
    public async Task GenericCost_SpendsNonSnowMana_BeforeSnowMana()
    {
        var snow = Lands("Snow-Covered Forest", 1)[0];
        var plain = Lands("Forest", 1)[0];
        TapForMana(snow);
        TapForMana(plain);
        var elf = _game.Place(Alice, "Llanowar Elves", ZoneType.Hand);

        (await _game.CastAsync(Alice, elf)).Should().BeTrue();

        Alice.ManaPool.Units.Should().ContainSingle().Which.Snow.Should().BeTrue("a cost without {S} spends the other mana first");
    }

    // A spend that says nothing keeps a colour before it keeps snow.
    [Fact]
    public async Task GenericCost_SpendsColorlessSnowMana_BeforeAColour()
    {
        var sheets = Lands("Scrying Sheets", 1)[0];
        var forest = Lands("Forest", 1)[0];
        TapForMana(sheets);
        TapForMana(forest);
        var ornament = _game.Place(Alice, "Expedition Map", ZoneType.Hand);

        (await _game.CastAsync(Alice, ornament)).Should().BeTrue();

        Alice.ManaPool.Units.Should().ContainSingle().Which.Color.Should().Be(ManaColor.Green);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SnowMana_IsWhatItsSourceWas_AsItMadeTheMana(bool snowWhenTapped)
    {
        var bastion = TappedPermanent("Frostwalk Bastion");
        var land = Lands(snowWhenTapped ? "Snow-Covered Forest" : "Forest", 1)[0];
        TapForMana(land);
        TapForMana(Lands("Forest", 1)[0]);
        _game.Services.Effects.Register(new SnowChange((Permanent)land, snow: !snowWhenTapped));
        Majik.Core.Mana.ManaUnit.IsSnowSource(land).Should().Be(!snowWhenTapped, "the land has changed since");

        (await _game.ActivateAsync(Alice, Ability(bastion))).Should().Be(snowWhenTapped, "CR 106.3, 107.4h");
    }

    private sealed class SnowChange(Permanent land, bool snow) : ContinuousEffect
    {
        public override Layer Layer => Layer.Type;
        public override bool AppliesTo(Creature creature) => false;
        public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, land);
        public override void Apply(CreatureCharacteristics chars) => Apply((PermanentCharacteristics)chars);
        public override void Apply(PermanentCharacteristics chars)
        {
            if (snow) chars.Supertypes.Add(Majik.Core.Cards.Types.CardSupertype.Snow);
            else chars.Supertypes.Remove(Majik.Core.Cards.Types.CardSupertype.Snow);
        }
    }

    [Fact]
    public async Task SnowCreature_IsASnowSource()
    {
        var sheets = _game.Place(Alice, "Scrying Sheets");
        _game.Place(Alice, "Forest");
        var druid = (Permanent)_game.Place(Alice, "Boreal Druid");
        druid.HasSummoningSickness = false;

        (await _game.ActivateAsync(Alice, Ability(sheets))).Should().BeTrue();

        druid.IsTapped.Should().BeTrue();
    }

    [Theory]
    [InlineData("Forest", false)]
    [InlineData("Snow-Covered Forest", true)]
    public async Task SnowManaCost_OfASpell_NeedsSnowMana_EvenWithAGenericReduction(string land, bool cast)
    {
        _game.Place(Alice, "Etherium Sculptor");
        // Icehide Golem's shape: an artifact creature that costs {S}.
        var golem = new Creature("Snow Golem", "{S}", 2, 2);
        golem.AddCardType(Majik.Core.Cards.Types.CardType.Artifact);
        _game.Place(Alice, golem, ZoneType.Hand);
        _game.Place(Alice, land);

        (await _game.CastAsync(Alice, golem)).Should().Be(cast,
            "a reduction of generic mana does not reduce {S} (CR 107.4h)");
    }

    [Fact]
    public async Task SnowManaCost_ReducedUnderTrinisphere_StillCostsThree()
    {
        _game.Place(Alice, "Trinisphere");
        _game.Place(Alice, "Etherium Sculptor");
        var golem = new Creature("Snow Golem", "{S}", 2, 2);
        golem.AddCardType(Majik.Core.Cards.Types.CardType.Artifact);
        _game.Place(Alice, golem, ZoneType.Hand);
        Lands("Snow-Covered Forest", 1);
        Lands("Forest", 1);

        (await _game.CastAsync(Alice, golem)).Should().BeFalse("the least it costs is three mana (CR 601.2f)");
        Lands("Forest", 1);
        (await _game.CastAsync(Alice, golem)).Should().BeTrue();
    }

    [Fact]
    public void Convoke_PaysNeitherTheSnowNorTheColorlessSymbol()
    {
        var creatures = Enumerable.Range(0, 3).Select(_ => (Permanent)_game.Place(Alice, "Grizzly Bears")).ToList();
        var cost = ManaCost.Parse("{1}{C}{S}");

        new Majik.Core.Costs.ConvokeAdditionalCost(new Creature("Convoked", "{1}{C}{S}", 1, 1), creatures)
            .ApplyTo(cost).ToBraceString().Should().Be("{C}{S}", "CR 702.51a");
        Majik.Core.Costs.ConvokeAlternativeCost.ReduceCost(cost, creatures).ToBraceString().Should().Be("{C}{S}");
    }

    [Fact]
    public void ACopyOfTheGame_KeepsWhichFloatingManaIsSnow()
    {
        var snow = Lands("Snow-Covered Forest", 1)[0];
        var plain = Lands("Forest", 1)[0];
        TapForMana(snow);
        TapForMana(plain);

        var (copy, state) = GameBuilder.BuildCopy(_game.Game.Players);

        state.PlayerMap[Alice].ManaPool.Units.Select(u => u.Snow).Should().BeEquivalentTo(new[] { true, false });
    }

    [Theory]
    [InlineData("Forest", false)]
    [InlineData("Snow-Covered Forest", true)]
    public async Task SnowActivation_OnACopy_AsOnTheOriginal(string land, bool paid)
    {
        var haven = TappedPermanent("Faceless Haven");
        Lands(land, 3);

        var (copy, state) = GameBuilder.BuildCopy(_game.Game.Players);

        (await ActivateOnCopyAsync(copy, state, haven)).Should().Be(paid);
    }

    // ── Phyrexian ───────────────────────────────────────────────────────

    [Fact]
    public async Task PhyrexianActivation_WithNoMana_PaysTwoLife()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");

        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeTrue();

        Alice.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task PhyrexianActivation_WithTheColourFloating_PaysMana_WhenTheProposalIsTaken()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");
        _game.AddMana(Alice, "R");

        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeTrue();

        Alice.LifeTotal.Should().Be(20);
        Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task PhyrexianActivation_WithTheColourFloating_ThePlayerMayStillPayLife()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");
        _game.AddMana(Alice, "R");
        _game.Script(Alice).QueueMana(r => PaymentAnswer.Of(r.PlanWith([], [ManaColor.Red])));

        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeTrue();

        Alice.LifeTotal.Should().Be(18, "the player announces how the Phyrexian symbol is paid (CR 601.2b, 602.2b)");
        Alice.ManaPool.Total.Should().Be(1);
    }

    [Fact]
    public async Task PhyrexianActivation_WithOneLife_IsNotPayableWithLife()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");
        Alice.LoseLife(19);

        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeFalse("life is paid only if there is enough (CR 119.4)");

        Alice.LifeTotal.Should().Be(1);
    }

    [Fact]
    public async Task PhyrexianActivation_WithExactlyTwoLife_IsThePlayersToPay_NeverProposed()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");
        Alice.LoseLife(18);
        PaymentAnswer? proposed = null;
        _game.Script(Alice).QueueMana(r =>
        {
            r.AutoPayAvailable.Should().BeFalse("the engine never proposes the last life");
            return proposed = PaymentAnswer.Of(r.PlanWith([], [ManaColor.Red]));
        });

        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeTrue("life equal to the life total can be paid (CR 119.4)");

        proposed.Should().NotBeNull();
        Alice.LifeTotal.Should().Be(0);
    }

    [Fact]
    public async Task PhyrexianActivation_WhenLifeCannotBeLost_NeedsMana()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");
        _game.Services.Replacements.Register<LifeLossIntent>(
            new LambdaReplacement<LifeLossIntent>((_, _) => true, (_, _) => null, prohibition: true));

        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeFalse();
        _game.Place(Alice, "Mountain");
        (await _game.ActivateAsync(Alice, Ability(eater))).Should().BeTrue();

        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task PhyrexianActivation_CancelledAtPayment_CostsNothing()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");
        _game.Script(Alice).QueueMana(PaymentAnswer.Cancelled);

        await FluentActions.Awaiting(() => _game.ActivateAsync(Alice, Ability(eater)))
            .Should().ThrowAsync<CastCancelledException>();

        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task PhyrexianActivation_OnACopy_PaysTheCopysLife()
    {
        var eater = _game.Place(Alice, "Immolating Souleater");

        var (copy, state) = GameBuilder.BuildCopy(_game.Game.Players);

        (await ActivateOnCopyAsync(copy, state, eater)).Should().BeTrue();
        state.PlayerMap[Alice].LifeTotal.Should().Be(18);
        Alice.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData(false, 18)]
    [InlineData(true, 20)]
    public async Task Spellskite_PaysWithManaOrLife_AndTakesTheBolt(bool island, int lifeLeft)
    {
        var skite = _game.Place(Alice, "Spellskite");
        var bear = _game.Place(Alice, "Grizzly Bears");
        if (island) Lands("Island", 1);
        Lands("Mountain", 1);
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        (await _game.CastAsync(Alice, bolt, bear)).Should().BeTrue();

        (await _game.ActivateAsync(Alice, Ability(skite), _game.Services.Stack.Top!)).Should().BeTrue();
        Alice.LifeTotal.Should().Be(lifeLeft);
        await _game.ResolveAsync();

        ((Creature)skite).Damage.Should().Be(3, "its one {U/P} ability redirected the spell");
        ((Creature)bear).Damage.Should().Be(0);
    }

    [Fact]
    public async Task PhyrexianActivation_InFourSeats_CostsOnlyItsControllerLife()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var carol = game.Carol;
        var eater = game.Place(carol, "Immolating Souleater");
        game.SetTurn(carol);

        (await game.ActivateAsync(carol, Ability(eater))).Should().BeTrue();

        game.Players.Select(p => p.LifeTotal).Should().Equal(20, 20, 18, 20);
    }

    [Fact]
    public async Task PhyrexianActivation_WhosePaymentFails_TakesNoLife_AndUntapsTheLand()
    {
        // Says it adds {R} and adds {G}: the payment fails once it is tapped.
        var land = new Land("Liar's Grove");
        land.SetOwner(Alice);
        land.SetController(Alice);
        land.AddAbility(new ManaAbility(land, Alice, () => ManaCost.Parse("{G}"),
            printedManaGenerated: ManaCost.Parse("{R}")));
        _game.Place(Alice, land);
        var ability = TestAbility("{R}{B/P}");

        var paid = false;
        try { paid = await _game.ActivateAsync(Alice, ability); }
        catch (InvalidOperationException) { }

        paid.Should().BeFalse();
        Alice.LifeTotal.Should().Be(20);
        land.IsTapped.Should().BeFalse("the mana ability is reversed with the activation (CR 732.1)");
        Alice.ManaPool.Total.Should().Be(0);
    }

    [Theory]
    [InlineData("Forest", 20)]
    [InlineData("Plains", 20)]
    [InlineData("Island", 18)]
    public async Task HybridPhyrexian_IsPaidWithEitherColour_OrTwoLife(string land, int lifeLeft)
    {
        var mana = Lands(land, 1);
        var ability = TestAbility("{G/W/P}");

        (await _game.ActivateAsync(Alice, ability)).Should().BeTrue();

        Alice.LifeTotal.Should().Be(lifeLeft);
        Tapped(mana).Should().Be(lifeLeft == 20 ? 1 : 0);
    }

    [Fact]
    public void HybridPhyrexian_IsOneManaOfBothColours()
    {
        var cost = ManaCost.Parse("{2}{G/W/P}");

        cost.ToBraceString().Should().Be("{2}{G/W/P}");
        cost.TotalValue.Should().Be(3, "CR 202.3g");
        Majik.Core.Cards.CardColors.GetColors(new Creature("Pip Walker", "{2}{G/W/P}", 1, 1))
            .Should().BeEquivalentTo(new[] { ManaColor.Green, ManaColor.White });
    }

    private ActivatedAbility TestAbility(string cost)
    {
        var source = new Creature("Pip Tester", "{1}", 1, 1);
        _game.Place(Alice, source);
        var ability = new ActivatedAbility(source, Alice, costs: [new Majik.Core.Costs.ManaCostCost(cost)]);
        source.AddAbility(ability);
        return ability;
    }

    private async Task<bool> ActivateOnCopyAsync(Majik.Core.Game.Game copy, Majik.Core.Simulation.ClonedGame state, ICard original)
    {
        var agents = copy.Players.ToDictionary(p => p, p => (IPlayerAgent)new ScriptedAgent { PlainAnswers = true });
        var driver = copy.Drive(agents, new GameRandom(1));
        using var open = driver.Open();
        using var scope = copy.EnterScope();
        var active = state.PlayerMap[Alice];
        driver.SetPosition(active, 1, StepStateType.PreCombatMain);
        var card = state.CardMap[((Card)original).InstanceId];
        return await driver.ActAsync(active, new PriorityAction.ActivateAbility(Ability(card), []));
    }
}
