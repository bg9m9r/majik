using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using ManaCost = Majik.Core.ValueObjects.ManaCost;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4455 — the class: every way of paying from the pool spends the same units
/// (CR 106.4, 106.6, 601.2h).
/// </summary>
[Trait("Category", "Guard")]
public class ManaUnitSelectionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private T OnBattlefield<T>(T card) where T : Permanent
    {
        _game.Place(_alice, card);
        return card;
    }

    private static ICard Instant() => new Instant("Test Instant", manaCost: "R");

    private static Creature Eldrazi() =>
        new("Test Eldrazi", manaCost: "1", power: 2, toughness: 2, subtypes: [CardSubtype.Eldrazi]);

    private void Activate(Permanent source, Func<ManaAbility, bool> which) =>
        new ManaAbilityActivator().ActivateManaAbility(source.Abilities.OfType<ManaAbility>().Single(which), _alice);

    /// <summary>Arena's exert {R}{R} in the pool, then a plain {R}.</summary>
    private void FloatExertAndPlainRed()
    {
        var arena = OnBattlefield(ArenaOfGloryFactory.Create(_alice));
        _alice.AddManaToPool(ManaCost.Parse("R"));
        Activate(arena, a => a.Rider is not null);
        _alice.AddManaToPool(ManaCost.Parse("R"));
    }

    private int ExertUnitsLeft => _alice.ManaPool.Units.Count(u => u.Rider is not null);

    public enum EntryPoint
    {
        Resolver,
        ResolverNotForASpell,
        PlayerPayMana,
        AbilitySpend,
        ManaCostCost,
        ManaAbilityCost,
    }

    private bool Pay(EntryPoint how, ManaCost cost)
    {
        var source = new Creature("Test Source", manaCost: "R", power: 1, toughness: 1);
        switch (how)
        {
            case EntryPoint.Resolver:
                return new ManaPaymentResolver().Pay(_alice, cost, Array.Empty<ICard>(), spentOn: Instant(), out _, out _);
            case EntryPoint.ResolverNotForASpell:
                return new ManaPaymentResolver().Pay(_alice, cost, Array.Empty<ICard>());
            case EntryPoint.PlayerPayMana:
                return _alice.PayMana(cost);
            case EntryPoint.AbilitySpend:
                return _alice.PayManaUnderSpendContext(cost, ManaSpendContext.ForAbilityCost(source));
            case EntryPoint.ManaCostCost:
                new ManaCostCost(cost).Pay(_alice);
                return true;
            default:
                var land = OnBattlefield(new Land("Test Filter"));
                land.SetController(_alice);
                var filter = new ManaAbility(land, _alice, ManaCost.Parse("G"), () => true,
                    additionalCostPayer: ManaAbilityCosts.PayMana(cost));
                filter.Activate();
                return true;
        }
    }

    [Theory]
    [InlineData(EntryPoint.Resolver)]
    [InlineData(EntryPoint.ResolverNotForASpell)]
    [InlineData(EntryPoint.PlayerPayMana)]
    [InlineData(EntryPoint.AbilitySpend)]
    [InlineData(EntryPoint.ManaCostCost)]
    [InlineData(EntryPoint.ManaAbilityCost)]
    public void EveryEntryPoint_KeepsManaWhoseEffectDoesNothing_WhileOtherManaPays(EntryPoint how)
    {
        FloatExertAndPlainRed();

        Pay(how, ManaCost.Parse("R")).Should().BeTrue();

        _alice.ManaPool.Red.Should().Be(2);
        ExertUnitsLeft.Should().Be(2, "the plain {R} paid");
    }

    [Theory]
    [InlineData(EntryPoint.Resolver)]
    [InlineData(EntryPoint.PlayerPayMana)]
    [InlineData(EntryPoint.AbilitySpend)]
    [InlineData(EntryPoint.ManaCostCost)]
    public void WhenNothingElseCanPay_TheManaWithAnEffectPays_AndLeavesThePool(EntryPoint how)
    {
        FloatExertAndPlainRed();

        Pay(how, ManaCost.Parse("RR")).Should().BeTrue();

        _alice.ManaPool.Red.Should().Be(1);
        ExertUnitsLeft.Should().Be(1, "one exert {R} paid with the plain one");
    }

    [Theory]
    [InlineData(EntryPoint.PlayerPayMana)]
    [InlineData(EntryPoint.ManaCostCost)]
    [InlineData(EntryPoint.ResolverNotForASpell)]
    public void NoEntryPoint_SpendsRestrictedManaOnSomethingItForbids(EntryPoint how)
    {
        var cavern = OnBattlefield(CavernOfSoulsFactory.Create(_alice, _ => CardSubtype.Eldrazi));
        Activate(cavern, a => a.SpendRestriction is not null && a.ManaGenerated.Red > 0);

        var paid = how == EntryPoint.ManaCostCost
            ? new ManaCostCost("R").CanPay(_alice)
            : Pay(how, ManaCost.Parse("R"));

        paid.Should().BeFalse("CR 106.6: Cavern's mana casts creature spells of the chosen type only");
        _alice.ManaPool.Red.Should().Be(1);
    }

    [Fact]
    public void AManaEffect_IsNotAppliedToTheSourceOfAnAbility()
    {
        // Boseiju's {C} paying an ability of an instant card (cycling) is not "spent on an instant spell".
        var boseiju = OnBattlefield(BoseijuWhoSheltersAllFactory.Create(_alice));
        Activate(boseiju, _ => true);
        var instant = new Instant("Test Cycler", manaCost: "1");

        _alice.PayManaUnderSpendContext(ManaCost.Parse("1"), ManaSpendContext.ForAbilityCost(instant)).Should().BeTrue();

        instant.PendingCastUncounterable.Should().BeFalse();
        _alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void AnApplicableEffect_IsSpentBeforePlainMana()
    {
        var boseiju = OnBattlefield(BoseijuWhoSheltersAllFactory.Create(_alice));
        _alice.AddManaToPool(ManaCost.Parse("1"));
        Activate(boseiju, _ => true);
        var instant = new Instant("Test Instant", manaCost: "1");

        new ManaPaymentResolver().Pay(_alice, ManaCost.Parse("1"), Array.Empty<ICard>(), spentOn: instant, out _, out _)
            .Should().BeTrue();

        instant.PendingCastUncounterable.Should().BeTrue();
        _alice.ManaPool.Total.Should().Be(1);
    }

    [Fact]
    public async System.Threading.Tasks.Task AnAdditionalManaCost_IsPaidForTheSpell_SoItsRestrictedManaPays()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var flow = new Majik.Core.Game.SpellCastFlow(stack, _game.Services.Zones, bus);
        // {0}: a card with no mana cost can't be cast at all (CR 118.6).
        var creature = new Creature("Test Creature", manaCost: "{0}", power: 1, toughness: 1) { Owner = _alice };
        _game.Place(_alice, creature, ZoneType.Hand);
        creature.SetPrintedCastCosts(ManaCost.Parse("RR"), evoke: null);
        _alice.AddManaToPool(ManaCost.Parse("RR"),
            restriction: new SpendRestriction("creature spells", s => s.Card.HasType(CardType.Creature)));
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new Majik.Core.Game.GameContext(_alice, new[] { _alice }, _alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, stack);

        await flow.CastAsync(_alice, creature,
            Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>()),
            agent, ctx, additionalCosts: [new KickerAdditionalCost(creature, ManaCost.Parse("RR"))],
            payment: Majik.Core.Game.CastPayment.InFlow(PaymentContext.For(_alice)));

        _alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public void RestrictedManaThatMayPay_IsSpentBeforeFlexibleManaOfAnotherColour()
    {
        var creature = Eldrazi();
        _alice.AddManaToPool(ManaCost.Parse("R"));
        _alice.AddManaToPool(ManaCost.Parse("G"),
            restriction: new SpendRestriction("creature spells", s => s.Card.HasType(CardType.Creature)));

        _alice.PayManaUnderSpendContext(ManaCost.Parse("1"), ManaSpendContext.ForProspectiveCast(creature, _alice))
            .Should().BeTrue();

        _alice.ManaPool.Red.Should().Be(1, "the {R} can still pay anything; the {G} could only have cast a creature");
        _alice.ManaPool.Green.Should().Be(0);
        _alice.ManaPool.Units.Should().ContainSingle().Which.Restriction.Should().BeNull();
    }

    [Fact]
    public async System.Threading.Tasks.Task EscalateMana_IsPaidForTheSpell_SoAManaEffectAppliesToIt()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var flow = new Majik.Core.Game.SpellCastFlow(stack, _game.Services.Zones, bus);
        var instant = new Instant("Test Kicked", manaCost: "{0}") { Owner = _alice };
        _game.Place(_alice, instant, ZoneType.Hand);
        instant.SetPrintedCastCosts(ManaCost.Parse("1"), evoke: null);
        var boseiju = OnBattlefield(BoseijuWhoSheltersAllFactory.Create(_alice));
        Activate(boseiju, _ => true);
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new Majik.Core.Game.GameContext(_alice, new[] { _alice }, _alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, stack);

        var spell = await flow.CastAsync(_alice, instant,
            Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>()),
            agent, ctx, additionalCosts: [new KickerAdditionalCost(instant, ManaCost.Parse("1"))],
            payment: Majik.Core.Game.CastPayment.Asked(PaymentContext.For(_alice)));

        _alice.ManaPool.Total.Should().Be(0);
        spell.CannotBeCountered.Should().BeTrue("CR 601.2f: escalate is part of the spell's total cost");
    }

    /// <summary>
    /// Hold-backs are greedy, so the policy must never make a payable cost
    /// unpayable: over random pools mixing restricted, rider and plain mana and
    /// costs with hybrid, Phyrexian, colorless and generic symbols, the payment
    /// succeeds exactly when the mana the spend permits can pay, and forbidden
    /// mana always stays (CR 106.4, 601.2h).
    /// </summary>
    [Fact]
    public void ThePolicy_PaysWheneverThePermittedManaCan_AndNeverSpendsForbiddenMana()
    {
        var creatureOnly = new SpendRestriction("creature spells", s => s.Card.HasType(CardType.Creature));
        var instantOnly = new SpendRestriction("instant spells", s => s.Card.HasType(CardType.Instant));
        string[] colours = ["W", "U", "B", "R", "G", "C"];
        string[] costs = ["{R/G}{G}{1}", "{G/W}{G}", "{G/P}{1}", "{C}{2}", "{R}{R/G}{G/W}", "{2/G}{G}", "{W}{U}{1}", "{3}"];
        var random = new System.Random(4455);
        for (var round = 0; round < 400; round++)
        {
            using var game = new TestGame();
            var alice = game.Alice;
            for (var unit = random.Next(1, 7); unit > 0; unit--)
            {
                var mana = ManaCost.Parse(colours[random.Next(colours.Length)]);
                switch (random.Next(3))
                {
                    case 0: alice.AddManaToPool(mana); break;
                    case 1: alice.AddManaToPool(mana, restriction: creatureOnly); break;
                    default: alice.AddManaToPool(mana, restriction: instantOnly); break;
                }
            }
            var cost = ManaCost.Parse(costs[random.Next(costs.Length)]);
            var spend = ManaSpendContext.ForProspectiveCast(Eldrazi(), alice);
            var payable = alice.SpendablePool(spend).CanPay(cost);
            var forbidden = alice.ManaPool.Units.Count(u => u.Restriction == instantOnly);
            var before = alice.ManaPool.Total;

            alice.PayManaUnderSpendContext(cost, spend).Should().Be(payable, $"round {round}, cost {cost}");

            alice.ManaPool.Units.Count(u => u.Restriction == instantOnly).Should().Be(forbidden);
            alice.ManaPool.Total.Should().BeGreaterThanOrEqualTo(forbidden);
            if (!payable) alice.ManaPool.Total.Should().Be(before);
        }
    }

    /// <summary>The engine files that call <paramref name="call"/>.</summary>
    private static IEnumerable<string> EngineFilesWith(Regex call, [CallerFilePath] string here = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "Majik.Core"));
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (File: f, Name: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Name.StartsWith("bin/") && !f.Name.StartsWith("obj/"))
            .Where(f => File.ReadLines(f.File).Any(l => !l.TrimStart().StartsWith("//") && call.IsMatch(l)))
            .Select(f => f.Name)
            .Order(StringComparer.Ordinal);
    }

    [Fact]
    public void OnlyThePlayer_SpendsThroughThePolicy()
    {
        // The payment proposes the units with the policy (Payment.Propose,
        // CR 601.2g) and the player spends them; nothing else chooses units.
        EngineFilesWith(new Regex(@"ManaUnitSelection\.Select\(")).Should().Equal("Payments/Payment.cs", "Players/Player.cs");
        EngineFilesWith(new Regex(@"\b_manaPool\.Pay\(")).Should().BeEmpty("a second way to spend would skip the policy");
    }

    [Fact]
    public void ARestrictionIsReadFromThePrintedSentence_OnlyWhenACardIsBuilt()
    {
        // #4598 — a restriction is data on the unit; no payment parses text.
        EngineFilesWith(new Regex(@"PrintedSpendRestriction\.Parse\(")).Should()
            .NotBeEmpty().And.OnlyContain(f => f.StartsWith("CardData/"));
    }

    [Fact]
    public void ManaLeavesThePoolUnspent_OnlyWhenItExpiresOrIsReversed()
    {
        // Expiry is Player.EmptyManaPool's, by ManaDuration (CR 500.4).
        EngineFilesWith(new Regex(@"\.TakeBackMana\(")).Should().Equal(
            "Payments/ProducedMana.cs"); // a reversed mana ability (CR 732.1)
    }
}
