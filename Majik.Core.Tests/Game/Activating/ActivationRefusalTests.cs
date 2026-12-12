using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game.Activating;

/// <summary>
/// CR 602.2 / 732.1 — an activation refused at any step leaves the game as it
/// was before it (#4605). One row for each step that can refuse, each in a real
/// game, compared by <see cref="StateFingerprint"/>.
/// </summary>
public sealed class ActivationRefusalTests : IDisposable
{
    private readonly TestGame _game = new();
    private readonly List<ActivationReversedEvent> _reversed;

    public ActivationRefusalTests()
    {
        _reversed = _game.Record<ActivationReversedEvent>();
        _game.SetTurn(Alice);
    }

    public void Dispose() => _game.Dispose();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private string State() =>
        StateFingerprint.Of([Alice, Bob], _game.Services.Stack, _game.Services.Triggers.PendingCount);

    private List<Card> Lands(string name, int count) =>
        Enumerable.Range(0, count).Select(_ => _game.Place(Alice, name)).ToList();

    private Creature Bear(Player owner) => _game.Place(owner, new Creature("Bear", "{1}{G}", 2, 2));

    private static ActivatedAbility AbilityOf(Card card) => card.Abilities.OfType<ActivatedAbility>().First();

    private ActivatedAbility Synthetic(
        ICost[]? costs = null, TargetRequest[]? targets = null,
        Majik.Core.Game.DamageDivisionSpec? division = null, bool sorcery = false)
    {
        var source = _game.Place(Alice, new Artifact("Test Rod", ""));
        return new ActivatedAbility(source, Alice, costs: costs, targetRequests: targets,
            damageDivision: division, sorcerySpeed: sorcery);
    }

    private async Task AssertRefusedAt(string rule, PriorityAction action)
    {
        var before = State();

        var accepted = await Attempt(action);

        accepted.Should().BeFalse();
        _reversed.Should().ContainSingle(Told()).Which.Rule.Should().Be(rule, _reversed[0].Reason);
        _reversed[0].Kept.Should().BeEmpty();
        State().Should().Be(before);
    }

    private async Task<bool> Attempt(PriorityAction action)
    {
        try { return await _game.ActAsync(Alice, action); }
        catch (CastCancelledException) { return false; }
    }

    private static PriorityAction.ActivateAbility Activate(IActivatedAbility ability) => new(ability, []);

    private string Told() => string.Join(" | ", _game.Script(Alice).ActionsReversed);

    /// <summary>The player backs out at <paramref name="prompt"/>.</summary>
    private void BackOutAt(string prompt)
    {
        var agent = DispatchProxy.Create<IPlayerAgent, BackingOutAgent>();
        var proxy = (BackingOutAgent)(object)agent;
        (proxy.Inner, proxy.Prompt) = (_game.Script(Alice), prompt);
        _game.SetAgent(Alice, agent);
    }

    public class BackingOutAgent : DispatchProxy
    {
        internal IPlayerAgent Inner = null!;
        internal string Prompt = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == Prompt) throw new CastCancelledException();
            return method.Invoke(Inner, args);
        }
    }

    // ── The table ────────────────────────────────────────────────────────

    [Fact]
    public async Task At602_2a_ASorcerySpeedAbilityAtTheWrongTime()
    {
        var ability = Synthetic(sorcery: true);
        _game.SetTurn(Bob);

        await AssertRefusedAt("602.2a", Activate(ability));
        Told().Should().Contain("Test Rod");
    }

    [Fact]
    public async Task At602_2a_ACostNothingCanPay()
    {
        var ability = Synthetic([new ManaCostCost("5")]);
        Lands("Mountain", 2);

        await AssertRefusedAt("602.2a", Activate(ability));
    }

    [Fact]
    public async Task At601_2b_BackingOutOfTheAnnouncementOfX()
    {
        var ability = Synthetic([new ManaCostCost("X")]);
        Lands("Mountain", 3);
        BackOutAt(nameof(IPlayerAgent.ChooseXAsync));

        await AssertRefusedAt("601.2b", Activate(ability));
    }

    [Fact]
    public async Task At601_2c_BackingOutOfTheTarget_PaysNothing()
    {
        var bombardment = _game.Place(Alice, "Goblin Bombardment");
        Bear(Alice);
        BackOutAt(nameof(IPlayerAgent.ChooseTargetsAsync));

        await AssertRefusedAt("601.2c", Activate(AbilityOf(bombardment)));
    }

    [Fact]
    public async Task At601_2d_BackingOutOfTheDamageDivision()
    {
        var ability = Synthetic(
            targets: [new TargetRequest("any target", 1, 2, new object[] { Alice, Bob })],
            division: new Majik.Core.Game.DamageDivisionSpec(2, TargetSlotIndex: 0));
        _game.Script(Alice).QueueTargets([Alice, Bob]);
        BackOutAt(nameof(IPlayerAgent.ChooseDamageDivisionAsync));

        await AssertRefusedAt("601.2d", Activate(ability));
        ability.ChosenTargets.Should().BeEmpty("the targets announced for it are taken back");
    }

    [Fact]
    public async Task At601_2h_BackingOutOfWhatToSacrifice()
    {
        var bombardment = _game.Place(Alice, "Goblin Bombardment");
        Bear(Alice);
        Bear(Alice);
        _game.Script(Alice).QueueTargets([Bob]);
        BackOutAt(nameof(IPlayerAgent.ChooseAsync));

        await AssertRefusedAt("601.2h", Activate(AbilityOf(bombardment)));
    }

    [Fact]
    public async Task At601_2g_BackingOutOfThePayment_TapsNothing()
    {
        var ability = Synthetic([new ManaCostCost("2")]);
        Lands("Mountain", 2);
        BackOutAt(nameof(IPlayerAgent.ChoosePaymentAsync));

        await AssertRefusedAt("601.2g", Activate(ability));
    }

    [Fact]
    public async Task At601_2g_AManaAbilityThatFailsAfterAnother_UntapsTheFirst()
    {
        // CR 732.1.
        var first = _game.Place(Alice, new Land("First"));
        first.AddAbility(new ManaAbility(first, Alice, ManaCost.Parse("{G}")));
        var second = _game.Place(Alice, new Land("Second"));
        second.AddAbility(new ManaAbility(second, Alice, ManaCost.Parse("{G}"), () => !first.IsTapped));
        var ability = Synthetic([new ManaCostCost("GG")]);
        _game.Script(Alice).QueueManaFrom(first, second);

        await AssertRefusedAt("601.2g", Activate(ability));
        Told().Should().Contain("the activation was illegal");
    }

    [Fact]
    public async Task At601_2h_ACostAManaAbilityMadeUnpayable_RewindsAndNamesWhatStays()
    {
        // CR 601.2g-h, 732.1 — a mana ability whose own cost discards the hand
        // is activated first; the ability's discard can then not be paid. The
        // activation is reversed; the discard that paid for the mana stays.
        var diamond = _game.Place(Alice, new Artifact("Test Diamond", "{0}"));
        diamond.AddAbility(new ManaAbility(diamond, Alice, ManaCost.Parse("{G}"),
            () => true, DiscardHand) { CostSacrificesOrDiscards = true });
        var forest = _game.Place(Alice, "Forest", ZoneType.Hand);
        var ability = Synthetic([new ManaCostCost("G"), new DiscardACardCost()]);
        _game.Script(Alice).QueueManaFrom(diamond);

        (await Attempt(Activate(ability))).Should().BeFalse();

        var reversed = _reversed.Should().ContainSingle().Which;
        reversed.Rule.Should().Be("601.2h", reversed.Reason);
        reversed.Kept.Should().ContainSingle().Which.Should().Contain("Test Diamond");
        forest.Zone.Should().Be(ZoneType.Graveyard);
        Alice.ManaPool.Total.Should().Be(1);
        _game.Services.Stack.IsEmpty.Should().BeTrue();
        Told().Should().Contain("the activation was illegal");
    }

    private void DiscardHand(Player player)
    {
        foreach (var card in player.Zones.Hand.GetCards().ToList())
            _game.Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Graveyard, controller: player);
    }

    [Fact]
    public async Task ALoyaltyAbilityCancelledAtItsTarget_KeepsItsLoyaltyAndItsActivation()
    {
        // CR 606.3, 732.1.
        var teferi = _game.Place(Alice, "Teferi, Hero of Dominaria");
        Bear(Bob);
        var minusThree = new PriorityAction.ActivateLoyaltyAbility(
            teferi.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -3), []);
        BackOutAt(nameof(IPlayerAgent.ChooseTargetsAsync));

        await AssertRefusedAt("601.2c", minusThree);
        ((Permanent)teferi).LoyaltyAbilityActivatedThisTurn.Should().BeFalse();
    }

    [Fact]
    public async Task ARefusedLoyaltyAbility_IsToldWhy()
    {
        var teferi = _game.Place(Alice, "Teferi, Hero of Dominaria");
        var plusOne = new PriorityAction.ActivateLoyaltyAbility(
            teferi.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1), []);
        _game.SetTurn(Bob);

        await AssertRefusedAt("602.2a", plusOne);
        Told().Should().Contain("606.3");
    }

    [Fact]
    public async Task AReversedActivation_LeavesTheChoicesOfTheOneAlreadyOnTheStack()
    {
        // CR 732.1 — an effect that reads its choices off the ability itself
        // still finds those of the activation on the stack.
        var rod = Synthetic(
            [new ManaCostCost("1")],
            [new TargetRequest("target player", 1, 1, new object[] { Alice, Bob })]);
        _game.AddMana(Alice, "1");
        (await _game.ActivateAsync(Alice, rod, Bob)).Should().BeTrue();

        Lands("Mountain", 1);
        _game.Script(Alice).QueueTargets([Alice]);
        BackOutAt(nameof(IPlayerAgent.ChoosePaymentAsync));
        (await Attempt(Activate(rod))).Should().BeFalse();

        rod.ChosenTargets.Should().ContainSingle().Which.Should().Equal(Bob);
    }
}
