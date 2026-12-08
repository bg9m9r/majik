using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game.Casting;

/// <summary>
/// CR 601.2 / 732.1 — a cast refused at any step leaves the game as it was
/// before it (#4603, #4457). One row for each step that can refuse, each in a
/// real game, compared by <see cref="StateFingerprint"/>.
/// <para>CR 601.2f only computes the total, and a spell is cast once CR 601.2i
/// has put it on the stack: neither refuses. A total that cannot be paid is
/// refused at CR 601.2g.</para>
/// </summary>
public sealed class CastRefusalTests : IDisposable
{
    private readonly TestGame _game = new();
    private readonly List<CastReversedEvent> _reversed;

    public CastRefusalTests()
    {
        _reversed = _game.Record<CastReversedEvent>();
        _game.SetTurn(Alice);
    }

    public void Dispose() => _game.Dispose();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private string State() =>
        StateFingerprint.Of([Alice, Bob], _game.Services.Stack, _game.Services.Triggers.PendingCount);

    private List<Card> Lands(string name, int count) =>
        Enumerable.Range(0, count).Select(_ => _game.Place(Alice, name)).ToList();

    private Card Hand(string name) => _game.Place(Alice, name, ZoneType.Hand);

    private Creature Bear(Player owner) => _game.Place(owner, new Creature("Bear", "{1}{G}", 2, 2));

    /// <summary>Casts and asserts the refusal at <paramref name="rule"/> left
    /// nothing behind.</summary>
    private async Task AssertRefusedAt(string rule, PriorityAction.CastSpell cast)
    {
        var before = State();

        var accepted = await Attempt(cast);

        accepted.Should().BeFalse();
        _reversed.Should().ContainSingle(Told()).Which.Rule.Should().Be(rule, _reversed[0].Reason);
        _reversed[0].Kept.Should().BeEmpty();
        State().Should().Be(before);
    }

    /// <summary>False when the engine refused the cast or the player backed
    /// out of it (CR 732.1).</summary>
    private async Task<bool> Attempt(PriorityAction.CastSpell cast)
    {
        try { return await _game.ActAsync(Alice, cast); }
        catch (CastCancelledException) { return false; }
    }

    private static PriorityAction.CastSpell Cast(ICard card) => new(card, []);

    /// <summary>What the engine told the player, for a failing assertion.</summary>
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
    public async Task At601_2a_ASorcerySpellProposedAtTheWrongTime_StaysInHand()
    {
        Lands("Mountain", 5);
        var axe = Hand("Lava Axe");
        _game.SetTurn(Bob);
        var before = State();

        (await Attempt(Cast(axe))).Should().BeFalse();

        State().Should().Be(before);
    }

    [Fact]
    public async Task At601_2b_BackingOutOfTheAnnouncementOfX_Rewinds()
    {
        Lands("Mountain", 4);
        var spell = _game.Place(Alice, new Artifact("Test Blaze", "{X}{R}"), ZoneType.Hand);
        BackOutAt(nameof(IPlayerAgent.ChooseXAsync));

        await AssertRefusedAt("601.2b", Cast(spell));
    }

    [Fact]
    public async Task At601_2c_AnEscapeCastCancelledAtItsTarget_LeavesTheGraveyard()
    {
        // #4457 — nothing of the escape cost is paid before the last step that
        // can be cancelled.
        Lands("Swamp", 4);
        var cling = _game.Place(Alice, "Cling to Dust", ZoneType.Graveyard);
        for (var i = 0; i < 5; i++) _game.Place(Alice, "Swamp", ZoneType.Graveyard);
        BackOutAt(nameof(IPlayerAgent.ChooseTargetsAsync));

        await AssertRefusedAt("601.2c",
            new PriorityAction.CastSpell(cling, [], AlternativeCost: new EscapeAlternativeCost(ManaCost.Parse("{3}{B}"), 5)));
    }

    [Fact]
    public async Task At601_2d_BackingOutOfTheDamageDivision_Rewinds()
    {
        Lands("Mountain", 2);
        var bolt = Hand("Forked Bolt");
        var bear = Bear(Bob);
        _game.Script(Alice).QueueTargets([bear, Bob]);
        BackOutAt(nameof(IPlayerAgent.ChooseDamageDivisionAsync));

        await AssertRefusedAt("601.2d", Cast(bolt));
    }

    [Fact]
    public async Task At601_2e_AnXThatMakesTheSpellProhibited_IsRefused()
    {
        // Void Winnower: even mana values. {X}{R} is odd until X is 3.
        _game.Enter(Bob, "Void Winnower");
        Lands("Mountain", 4);
        var spell = _game.Place(Alice, new Artifact("Test Blaze", "{X}{R}"), ZoneType.Hand);
        _game.Script(Alice).QueueX(3);

        await AssertRefusedAt("601.2e", Cast(spell));
    }

    [Fact]
    public async Task At601_2g_ATotalRaisedAt601_2fThatCannotBePaid_IsRefused()
    {
        _game.Enter(Bob, "Thalia, Guardian of Thraben");
        Lands("Mountain", 1);
        var bolt = Hand("Lightning Bolt");
        _game.Script(Alice).QueueTargets([Bob]);

        await AssertRefusedAt("601.2g", Cast(bolt));
    }

    [Fact]
    public async Task At601_2g_CancellingThePayment_Rewinds()
    {
        Lands("Mountain", 1);
        var bolt = Hand("Lightning Bolt");
        _game.Script(Alice).QueueTargets([Bob]);
        _game.Script(Alice).QueueMana(PaymentAnswer.Cancelled);

        await AssertRefusedAt("601.2g", Cast(bolt));
    }

    [Fact]
    public async Task At601_2g_AFailedPayment_LeavesTheCreatureItWouldHaveSacrificed()
    {
        // #4457 — Village Rites with no black mana.
        Lands("Mountain", 1);
        var bear = Bear(Alice);
        var rites = Hand("Village Rites");

        await AssertRefusedAt("601.2g", Cast(rites));

        bear.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task At601_2g_AManaAbilityThatFailsAfterAnother_PaysNothing()
    {
        // CR 732.1 — the first ability is taken back and the discard cost,
        // paid only after every mana ability (CR 601.2g-h), is not paid.
        var first = MadeLand("First", "{G}");
        var second = _game.Place(Alice, new Land("Second"));
        second.AddAbility(new ManaAbility(second, Alice, ManaCost.Parse("{G}"), () => !first.IsTapped));
        var spell = _game.Place(Alice, new Artifact("Test Bargain", "{G}{G}"), ZoneType.Hand);
        Hand("Forest");
        _game.Script(Alice).QueueManaFrom(first, second);

        await AssertRefusedAt("601.2g",
            new PriorityAction.CastSpell(spell, [], AdditionalCosts: [new DiscardACardAdditionalCost()]));
    }

    [Fact]
    public async Task At601_2g_ThePermanentAManaAbilitySacrifices_IsNotAlsoTheSpellsSacrifice()
    {
        var tower = _game.Place(Alice, "Phyrexian Tower");
        var bear = Bear(Alice);
        var rites = Hand("Village Rites");
        _game.Script(Alice).QueueManaFrom(tower);
        var before = State();

        (await Attempt(Cast(rites))).Should().BeFalse("one creature cannot pay both");

        bear.Zone.Should().Be(ZoneType.Battlefield);
        State().Should().Be(before);
    }

    [Fact]
    public async Task At601_2h_ACostAManaAbilityMadeUnpayable_RewindsAndNamesWhatStays()
    {
        // CR 601.2g-h, 732.1 — a mana ability whose own cost discards the hand
        // is activated first; the spell's discard can then not be paid. The
        // cast is reversed; the discard that paid for the mana stays.
        var diamond = _game.Place(Alice, new Artifact("Test Diamond", "{0}"));
        diamond.AddAbility(new ManaAbility(diamond, Alice, ManaCost.Parse("{G}"),
            () => true, DiscardHand) { CostSacrificesOrDiscards = true });
        var spell = _game.Place(Alice, new Artifact("Test Bargain", "{G}"), ZoneType.Hand);
        var forest = Hand("Forest");
        _game.Script(Alice).QueueManaFrom(diamond);

        var cast = await Attempt(
            new PriorityAction.CastSpell(spell, [], AdditionalCosts: [new DiscardACardAdditionalCost()]));

        cast.Should().BeFalse();
        var reversed = _reversed.Should().ContainSingle().Which;
        reversed.Rule.Should().Be("601.2h", reversed.Reason);
        reversed.Kept.Should().ContainSingle().Which.Should().Contain("Test Diamond");
        spell.Zone.Should().Be(ZoneType.Hand);
        forest.Zone.Should().Be(ZoneType.Graveyard);
        Alice.ManaPool.Total.Should().Be(1);
        _game.Services.Stack.IsEmpty.Should().BeTrue();
    }

    // ── What the order of the steps makes payable ────────────────────────

    [Fact]
    public async Task ADiscardCost_IsPaidAfterAManaAbilityWhoseOwnCostDiscards()
    {
        var well = _game.Place(Alice, new Land("Test Well"));
        var spell = _game.Place(Alice, new Artifact("Test Bargain", "{G}"), ZoneType.Hand);
        var first = Hand("Forest");
        var second = Hand("Mountain");
        well.AddAbility(new ManaAbility(well, Alice, ManaCost.Parse("{G}"),
            () => true, p => Discard(p, first)) { CostSacrificesOrDiscards = true });
        _game.Script(Alice).QueueManaFrom(well);
        var discard = new DiscardACardAdditionalCost { Target = second };

        var cast = await Attempt(new PriorityAction.CastSpell(spell, [], AdditionalCosts: [discard]));

        cast.Should().BeTrue(string.Join(" | ", _game.Script(Alice).ActionsReversed));
        new[] { first.Zone, second.Zone }.Should().AllBeEquivalentTo(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ATargetDependentIncrease_IsInTheTotalThePlayerPays()
    {
        // CR 601.2c then 601.2f — the total is locked in after targets.
        var warden = _game.Place(Bob, new Creature("Test Warden", "{2}{U}", 1, 4));
        warden.AddAbility(new SpellCostIncreaseAbility(
            spell => spell is Card { PendingCastTargets: { } slots }
                && slots.Any(slot => slot.Contains(warden)),
            (_, _) => 2,
            "Spells that target this creature cost {2} more to cast."));
        var mountains = Lands("Mountain", 3);
        var bolt = Hand("Lightning Bolt");

        var cast = await _game.CastAsync(Alice, bolt, warden);

        cast.Should().BeTrue(string.Join(" | ", _game.Script(Alice).ActionsReversed));
        mountains.Should().OnlyContain(m => ((Permanent)m).IsTapped);
    }

    [Fact]
    public async Task MysticalDisputeAimedAtABlueSpell_CostsOneBlueMana()
    {
        var islands = Lands("Island", 3);
        var blue = _game.PushSpell(Bob, _game.Place(Bob, new Instant("Blue Thing", "{U}"), ZoneType.Hand));
        var dispute = Hand("Mystical Dispute");

        var cast = await _game.CastAsync(Alice, dispute, blue);

        cast.Should().BeTrue(string.Join(" | ", _game.Script(Alice).ActionsReversed));
        islands.Count(i => ((Permanent)i).IsTapped).Should().Be(1);
    }

    [Fact]
    public async Task Escalate_IsPartOfTheOneTotalThePlayerIsAskedToPay()
    {
        var mountains = Lands("Mountain", 4);
        var spell = _game.Place(Alice, new Artifact("Test Escalator", "{1}{R}{R}"), ZoneType.Hand);

        var cast = await Attempt(new PriorityAction.CastSpell(
            spell, [], AdditionalCosts: [new EscalateManaAdditionalCost(ManaCost.Parse("{1}"))]));

        cast.Should().BeTrue(Told());
        _game.Script(Alice).PaymentsAsked.Should().ContainSingle()
            .Which.Cost.ManaToPay.CheapestTotal.Should().Be(4);
        mountains.Should().OnlyContain(m => ((Permanent)m).IsTapped);
    }

    private Land MadeLand(string name, string makes)
    {
        var land = _game.Place(Alice, new Land(name));
        land.AddAbility(new ManaAbility(land, Alice, ManaCost.Parse(makes)));
        return land;
    }

    private void Discard(Player player, ICard card) =>
        _game.Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Graveyard, controller: player);

    private void DiscardHand(Player player)
    {
        foreach (var card in player.Zones.Hand.GetCards().ToList()) Discard(player, card);
    }
}
