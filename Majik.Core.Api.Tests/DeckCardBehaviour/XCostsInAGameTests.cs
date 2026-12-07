using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3961 — every spell whose mana cost has {X} is cast with an X prompt, for
/// permanents as for instants and sorceries (CR 107.3, 601.2b): each {X}
/// symbol is paid with X ({X}{X} with X = 2 is four mana), the cast option
/// shows the printed cost, and the permanent knows X as it enters
/// (CR 107.3m: "enters with X counters"). Before the fix a permanent with X
/// in its cost was cast at X = 0 with no prompt and no payment. Real games
/// through <see cref="GameFacade"/>, deck-built cards, scripted seats.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class XCostsInAGameTests
{
    /// <summary>The Yawgmoth deck's name for Walking Ballista.</summary>
    private const string Ballista = "Assaultron Invader";

    private static string[] Lands(string name, int n) => Enumerable.Repeat(name, n).ToArray();

    private static int TappedLands(Player p) =>
        p.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land) && ((Permanent)c).IsTapped);

    private static int PlusOnes(ICard c) => ((Permanent)c).Counters.Count(CounterType.PlusOnePlusOne);

    /// <summary>Casts <paramref name="name"/> in Alice's first main phase with
    /// X = <paramref name="x"/>; returns the table, the card and its cast option.</summary>
    private static async Task<(LiveTable T, ICard Card, CastOptionDto? Option)> CastWithX(
        string name, int x, string[] lands, Seat? bob = null)
    {
        var t = LiveTable.Create(new Seat(Hand: [name], Battlefield: lands), bob ?? new Seat());
        t.XAnswer = x;
        var card = t.In(t.Alice, ZoneType.Hand, name);
        CastOptionDto? option = null;
        await t.RunAsync(t.InMain(() =>
        {
            option = t.Prompts.Last().LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId);
            return LiveTable.Cast(card);
        }), maxTurns: 1);
        return (t, card, option);
    }

    private static PromptDto XPrompt(LiveTable t) =>
        t.Prompts.Single(p => p.ExpectedKinds.Contains(nameof(ChooseXCommand)));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [Validates(Ballista, 1)]
    public async Task XX_Creature_AsksX_PaysTwoManaPerX_AndEntersWithXCounters(int x)
    {
        var (t, card, option) = await CastWithX(Ballista, x, Lands("Wastes", 4));

        t.Problems.Should().BeEmpty();
        option.Should().NotBeNull("the card is offered for its printed cost");
        option!.ManaCost.Should().Be("{X}{X}", "the cast option shows the printed cost (CR 107.3)");
        var xPrompt = XPrompt(t);
        xPrompt.MinX.Should().Be(0);
        xPrompt.MaxX.Should().Be(2, "four mana pays X = 2 for {X}{X}");
        TappedLands(t.Alice).Should().Be(2 * x, "each {X} symbol is paid with X (CR 107.3)");
        if (x == 0)
        {
            card.Zone.Should().Be(ZoneType.Graveyard, "with X = 0 it enters as a 0/0 and dies (CR 704.5f)");
            return;
        }
        var manaPrompt = t.Prompts.FindIndex(p => p.ExpectedKinds.Contains(nameof(ChooseManaCommand)));
        manaPrompt.Should().BeGreaterThan(t.Prompts.IndexOf(xPrompt), "X is announced before the mana is paid (CR 601.2b, 601.2g)");
        card.Zone.Should().Be(ZoneType.Battlefield);
        PlusOnes(card).Should().Be(x, "it enters with X +1/+1 counters (CR 107.3m, 614.1c)");
        var creature = (Permanent)card;
        creature.HasType(CardType.Artifact).Should().BeTrue();
        creature.HasType(CardType.Creature).Should().BeTrue();
        ((Creature)creature).GetEffectivePower().Should().Be(x, "a 0/0 with X +1/+1 counters");
        ((Creature)creature).GetEffectiveToughness().Should().Be(x);
    }

    [Fact]
    public async Task XX_Creature_GenericCost_IsPaidWithAnyMana()
    {
        var (t, card, _) = await CastWithX(Ballista, 2, ["Swamp", "Swamp", "Wastes", "Wastes"]);

        t.Problems.Should().BeEmpty();
        TappedLands(t.Alice).Should().Be(4, "{X}{X} is generic: coloured and colourless mana both pay it");
        PlusOnes(card).Should().Be(2);
    }

    [Fact]
    public async Task XX_Creature_OneManaShort_IsNotCast()
    {
        var (t, card, _) = await CastWithX(Ballista, 2, Lands("Wastes", 3));

        XPrompt(t).MaxX.Should().Be(1, "three mana pays X = 1 for {X}{X}, not X = 2");
        card.Zone.Should().Be(ZoneType.Hand, "X = 2 costs four mana; three cannot pay it and the cast is reversed (CR 601.2h)");
        TappedLands(t.Alice).Should().Be(0);
    }

    [Fact]
    public async Task XX_Creature_IsCastOnlyAtSorceryTiming()
    {
        var t = LiveTable.Create(new Seat(Hand: [Ballista], Battlefield: Lands("Wastes", 4)), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, Ballista);
        bool? onOwnMain = null, onBobsTurn = null;
        await t.RunAsync(p =>
        {
            var castable = p.LegalActions?.CastableCardIds.Contains(card.InstanceId) == true;
            if (t.AliceTurn && t.IsMain && t.StackCount == 0) onOwnMain ??= castable;
            if (!t.AliceTurn) onBobsTurn = (onBobsTurn ?? false) || castable;
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.BobHadATurn.Should().BeTrue();
        onOwnMain.Should().BeTrue("a creature spell is cast in its controller's main phase");
        onBobsTurn.Should().BeFalse("a creature spell is not cast on the opponent's turn (CR 307.1, 302.1)");
    }

    [Fact]
    public async Task X_Creature_EndlessOne_PaysX_AndEntersWithXCounters()
    {
        var (t, card, option) = await CastWithX("Endless One", 3, Lands("Wastes", 4));

        t.Problems.Should().BeEmpty();
        option!.ManaCost.Should().Be("{X}");
        XPrompt(t).MaxX.Should().Be(4);
        TappedLands(t.Alice).Should().Be(3);
        PlusOnes(card).Should().Be(3);
    }

    [Fact]
    public async Task XX_Artifact_ChaliceOfTheVoid_PaysTwoManaPerX_AndEntersWithXChargeCounters()
    {
        var (t, card, option) = await CastWithX("Chalice of the Void", 1, Lands("Wastes", 3));

        t.Problems.Should().BeEmpty();
        option!.ManaCost.Should().Be("{X}{X}");
        XPrompt(t).MaxX.Should().Be(1);
        TappedLands(t.Alice).Should().Be(2);
        card.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)card).Counters.Count(CounterType.Charge).Should().Be(1, "it enters with X charge counters");
    }

    // Refused while miracle is never offered (#4859); runs as written once it is.
    [Fact]
    public Task XX_Sorcery_BonfireOfTheDamned_PaysTwoManaPerX() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Bonfire of the Damned", XX_Sorcery_BonfireOfTheDamned_PaysTwoManaPerX_WhenCast);

    private async Task XX_Sorcery_BonfireOfTheDamned_PaysTwoManaPerX_WhenCast()
    {
        var (t, _, option) = await CastWithX("Bonfire of the Damned", 1, ["Mountain", "Wastes", "Wastes", "Wastes"],
            new Seat(Battlefield: ["Memnite", "Grizzly Bears"]));

        t.Problems.Should().BeEmpty();
        option!.ManaCost.Should().Be("{X}{X}{R}");
        XPrompt(t).MaxX.Should().Be(1, "four mana pays {R} and X = 1 for {X}{X}");
        TappedLands(t.Alice).Should().Be(3, "{X}{X}{R} with X = 1 is three mana");
        t.Bob.LifeTotal.Should().Be(19, "X = 1 damage to the player");
        t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should().NotContain("Memnite").And.Contain("Grizzly Bears");
    }

    // ── Assaultron Invader's abilities ─────────────────────────────────────

    private static IActivatedAbility PutCounterAbility(ICard card) =>
        ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>()
            .First(a => a is not IManaAbility && a.Costs.OfType<ManaCostCost>().Any());

    private static IActivatedAbility PingAbility(ICard card) =>
        ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>()
            .First(a => a is not IManaAbility && !a.Costs.OfType<ManaCostCost>().Any());

    private static bool Offered(PromptDto p, ICard card, IActivatedAbility ability) =>
        p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id) == true;

    [Fact]
    [Validates(Ballista, 2)]
    public async Task PutACounter_ForFourGenericMana_AtInstantSpeed_OnTheOpponentsTurn()
    {
        // Six lands: X = 1 taps two; on Bob's turn the other four pay {4}.
        var t = LiveTable.Create(new Seat(Hand: [Ballista], Battlefield: ["Swamp", "Swamp", "Wastes", "Wastes", "Wastes", "Wastes"]), new Seat());
        t.XAnswer = 1;
        var card = t.In(t.Alice, ZoneType.Hand, Ballista);
        var activated = false;
        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain && t.StackCount == 0 && card.Zone == ZoneType.Hand) return LiveTable.Cast(card);
            if (t.AliceTurn || activated || card.Zone != ZoneType.Battlefield || t.StackCount > 0) return null;
            var ability = PutCounterAbility(card);
            if (!Offered(p, card, ability)) return null;
            activated = true;
            return new ActivateAbilityCommand(card.InstanceId, ability.Id);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue("{4}: put a +1/+1 counter is offered on the opponent's turn: it has no timing restriction");
        PlusOnes(card).Should().Be(2, "X = 1 on entry, plus one counter from the ability");
        TappedLands(t.Alice).Should().Be(6, "X = 1 is two mana, the ability four (one Swamp pays generic mana too)");
    }

    [Fact]
    [Validates(Ballista, 2)]
    public async Task PutACounter_ThreeManaIsOneShort()
    {
        var t = LiveTable.Create(new Seat(Hand: [Ballista], Battlefield: Lands("Wastes", 5)), new Seat());
        t.XAnswer = 1;
        var card = t.In(t.Alice, ZoneType.Hand, Ballista);
        bool? offered = null;
        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain && t.StackCount == 0 && card.Zone == ZoneType.Hand) return LiveTable.Cast(card);
            if (card.Zone == ZoneType.Battlefield && t.StackCount == 0) offered = (offered ?? false) || Offered(p, card, PutCounterAbility(card));
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        offered.Should().BeFalse("three untapped lands cannot pay {4}");
        PlusOnes(card).Should().Be(1);
    }

    public enum PingTarget { Opponent, Self, Creature, Planeswalker }

    [Theory]
    [InlineData(PingTarget.Opponent)]
    [InlineData(PingTarget.Self)]
    [InlineData(PingTarget.Creature)]
    [InlineData(PingTarget.Planeswalker)]
    [Validates(Ballista, 3)]
    public async Task RemoveACounter_DealsOneDamage_ToAnyTarget(PingTarget kind)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ballista], Battlefield: Lands("Wastes", 4)),
            new Seat(Battlefield: ["Memnite", "Teferi, Time Raveler"]));
        t.XAnswer = 2;
        var card = t.In(t.Alice, ZoneType.Hand, Ballista);
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        var teferi = (Planeswalker)t.In(t.Bob, ZoneType.Battlefield, "Teferi, Time Raveler");
        teferi.AddLoyalty(4 - teferi.Loyalty);
        switch (kind)
        {
            case PingTarget.Self: t.PreferTargets.Add(t.Alice.Id); break;
            case PingTarget.Creature: t.PreferTargets.Add(memnite.InstanceId); break;
            case PingTarget.Planeswalker: t.PreferTargets.Add(teferi.InstanceId); break;
        }
        var activated = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (card.Zone == ZoneType.Hand) return LiveTable.Cast(card);
            if (activated || card.Zone != ZoneType.Battlefield) return null;
            var ability = PingAbility(card);
            if (!Offered(p, card, ability)) return null;
            activated = true;
            return new ActivateAbilityCommand(card.InstanceId, ability.Id);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        PlusOnes(card).Should().Be(1, "the cost removes one of its two +1/+1 counters");
        t.Bob.LifeTotal.Should().Be(kind == PingTarget.Opponent ? 19 : 20);
        t.Alice.LifeTotal.Should().Be(kind == PingTarget.Self ? 19 : 20);
        memnite.Zone.Should().Be(kind == PingTarget.Creature ? ZoneType.Graveyard : ZoneType.Battlefield,
            "1 damage destroys a 1/1 (CR 704.5g)");
        teferi.Loyalty.Should().Be(kind == PingTarget.Planeswalker ? 3 : 4, "damage to a planeswalker removes loyalty (CR 120.3c)");
    }

    [Fact]
    [Validates(Ballista, 3)]
    public async Task RemoveACounter_IsNotOfferedWithoutACounter_AndTheLastOneKillsIt()
    {
        var t = LiveTable.Create(new Seat(Hand: [Ballista], Battlefield: Lands("Wastes", 2)), new Seat());
        t.XAnswer = 1;
        var card = t.In(t.Alice, ZoneType.Hand, Ballista);
        var activations = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (card.Zone == ZoneType.Hand) return LiveTable.Cast(card);
            if (card.Zone != ZoneType.Battlefield || !Offered(p, card, PingAbility(card))) return null;
            activations++;
            return new ActivateAbilityCommand(card.InstanceId, PingAbility(card).Id);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        activations.Should().Be(1, "one counter pays for one activation");
        t.Bob.LifeTotal.Should().Be(19);
        card.Zone.Should().Be(ZoneType.Graveyard, "with its last counter removed it is a 0/0 (CR 704.5f)");
    }

    // Hangarback Walker {X}{X}: like Walking Ballista, X is asked, each {X}
    // is paid with X, and it enters with X +1/+1 counters (CR 107.3m).
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task HangarbackWalker_AsksX_PaysTwoPerX_AndEntersWithXCounters(int x)
    {
        var (t, card, option) = await CastWithX("Hangarback Walker", x, Lands("Wastes", 4));

        t.Problems.Should().BeEmpty();
        option!.ManaCost.Should().Be("{X}{X}");
        XPrompt(t).MaxX.Should().Be(2);
        TappedLands(t.Alice).Should().Be(2 * x);
        card.Zone.Should().Be(ZoneType.Battlefield);
        PlusOnes(card).Should().Be(x);
    }

    // CR 601.2f — a minimum applies to the total including X: under
    // Trinisphere, Walking Ballista with X = 0 costs three mana, not nothing;
    // with X = 2 its total, four, is above the minimum.
    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    public async Task XX_Creature_UnderTrinisphere_PaysAtLeastThree(int x, int lands)
    {
        var (t, card, _) = await CastWithX(Ballista, x, Lands("Wastes", 4), new Seat(Battlefield: ["Trinisphere"]));

        t.Problems.Should().BeEmpty();
        TappedLands(t.Alice).Should().Be(lands, $"X = {x} under Trinisphere costs {lands}");
        if (x == 0) card.Zone.Should().Be(ZoneType.Graveyard, "a 0/0 dies (CR 704.5f)");
        else PlusOnes(card).Should().Be(x);
    }

    // Repeal {X}{U}: "Return target nonland permanent with mana value X to
    // its owner's hand. Draw a card." X is asked and paid; a target whose
    // mana value is not X is illegal at resolution and nothing happens.
    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task Repeal_AsksX_AndReturnsOnlyAPermanentWithManaValueX(int x, bool returned)
    {
        var bob = new Seat(Battlefield: ["Grizzly Bears"]);
        var t = LiveTable.Create(new Seat(Hand: ["Repeal"], Battlefield: Lands("Island", 3)), bob);
        t.XAnswer = x;
        var repeal = t.In(t.Alice, ZoneType.Hand, "Repeal");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        CastOptionDto? option = null;
        var handBefore = 0;
        await t.RunAsync(t.InMain(() =>
        {
            option = t.Prompts.Last().LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == repeal.InstanceId);
            handBefore = t.Alice.Zones.Hand.GetCards().Count();
            return LiveTable.Cast(repeal);
        }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        option!.ManaCost.Should().Be("{X}{U}");
        XPrompt(t).Should().NotBeNull("Repeal asks X (CR 601.2b)");
        TappedLands(t.Alice).Should().Be(x + 1, "X and {U}");
        repeal.Zone.Should().Be(ZoneType.Graveyard);
        if (returned)
        {
            bears.Zone.Should().Be(ZoneType.Hand, "Grizzly Bears has mana value 2 = X");
            t.Alice.Zones.Hand.GetCards().Count().Should().Be(handBefore, "Repeal left the hand and a card was drawn");
        }
        else
        {
            bears.Zone.Should().Be(ZoneType.Battlefield, "mana value 2 is not X = 1: the target is illegal (CR 608.2b)");
            t.Alice.Zones.Hand.GetCards().Count().Should().Be(handBefore - 1, "a spell with no legal target does nothing, so no card is drawn");
        }
    }

    // "Counter target spell unless its controller pays {X}" (Spectral Denial,
    // Logic Knot): X is asked and paid, and the amount is that X. Alice taps
    // both Forests for Grizzly Bears, so she cannot pay X = 1 and it is
    // countered; with X = 0 she pays {0} (CR 118.5) and it resolves.
    [Theory]
    [InlineData("Spectral Denial", 1, true)]
    [InlineData("Spectral Denial", 0, false)]
    [InlineData("Logic Knot", 1, true)]
    public async Task CounterUnlessPaysX_UsesTheChosenX(string counter, int x, bool countered)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: Lands("Forest", 2)),
            new Seat(Hand: [counter], Battlefield: Lands("Island", 4)));
        t.XAnswer = x;
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var spell = t.In(t.Bob, ZoneType.Hand, counter);
        var sent = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)), p =>
        {
            if (sent || t.StackCount != 1 || bears.Zone != ZoneType.Stack) return null;
            sent = true;
            return LiveTable.Cast(spell);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue();
        XPrompt(t).Should().NotBeNull($"{counter} asks X (CR 601.2b)");
        spell.Zone.Should().Be(ZoneType.Graveyard, "it was cast and resolved");
        TappedLands(t.Bob).Should().Be(x + (counter == "Logic Knot" ? 2 : 1), "X and its blue pips");
        bears.Zone.Should().Be(countered ? ZoneType.Graveyard : ZoneType.Battlefield,
            countered ? $"Alice cannot pay {{{x}}}" : "Alice pays {0} (CR 118.5)");
    }
    // "Counter target spell unless its controller pays {X}." binds whole
    // through the counter-unless template (#4011, #3538): Syncopate exiles
    // what it counters, Clash of Wills does not. Neither has its own
    // definition, so the template's {X} is what is asked and paid; Alice
    // tapped out for Grizzly Bears cannot pay X = 1, and pays {0} at X = 0.
    [Theory]
    [InlineData("Syncopate", 1, ZoneType.Exile)]
    [InlineData("Syncopate", 0, ZoneType.Battlefield)]
    [InlineData("Clash of Wills", 1, ZoneType.Graveyard)]
    public async Task CounterUnlessPaysX_BoundByTheTemplate_UsesTheChosenX(string counter, int x, ZoneType bearsEnd) =>
        await CounterUnlessTemplate(counter, x, bearsEnd, tapped: x + 1);

    // A listed spell type (CR 205.2a): Scatter Ray counters an artifact or
    // creature spell unless its controller pays {4}; Alice tapped out for
    // Grizzly Bears cannot.
    [Fact]
    public async Task CounterUnlessPays_ATypeListedSpell_IsCountered() =>
        await CounterUnlessTemplate("Scatter Ray", 0, ZoneType.Graveyard, tapped: 2);

    // Thassa's Rebuff: X is Bob's devotion to blue as it resolves (CR 700.5).
    // With Delver of Secrets ({U}) it is 1 and tapped-out Alice cannot pay;
    // with no blue permanent it is 0, and {0} is paid (CR 118.5).
    [Theory]
    [InlineData(true, ZoneType.Graveyard)]
    [InlineData(false, ZoneType.Battlefield)]
    public async Task ThassasRebuff_AsksBobsDevotionToBlue(bool delver, ZoneType bearsEnd) =>
        await CounterUnlessTemplate("Thassa's Rebuff", 0, bearsEnd, tapped: 2, bobAlso: delver ? ["Delver of Secrets"] : []);

    // "nonartifact spell" (Revolutionary Rebuff): Grizzly Bears is one.
    [Fact]
    public async Task RevolutionaryRebuff_CountersANonartifactSpell() =>
        await CounterUnlessTemplate("Revolutionary Rebuff", 0, ZoneType.Graveyard, tapped: 2);

    private async Task CounterUnlessTemplate(string counter, int x, ZoneType bearsEnd, int tapped, string[]? bobAlso = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: Lands("Forest", 2)),
            new Seat(Hand: [counter], Battlefield: [.. Lands("Island", 4), .. bobAlso ?? []]));
        t.XAnswer = x;
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var spell = t.In(t.Bob, ZoneType.Hand, counter);
        var sent = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)), p =>
        {
            if (sent || t.StackCount != 1 || bears.Zone != ZoneType.Stack) return null;
            sent = true;
            return LiveTable.Cast(spell);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue();
        if (counter is "Syncopate" or "Clash of Wills") XPrompt(t).Should().NotBeNull($"{counter} asks X (CR 601.2b)");
        spell.Zone.Should().Be(ZoneType.Graveyard, "it was cast and resolved");
        TappedLands(t.Bob).Should().Be(tapped, "its mana cost");
        bears.Zone.Should().Be(bearsEnd);
    }
}
