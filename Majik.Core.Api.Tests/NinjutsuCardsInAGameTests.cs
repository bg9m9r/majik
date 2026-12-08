using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using CombatMembershipRegistryProvider = Majik.Core.Combat.CombatMembershipRegistryProvider;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4166 — every card of the pool that prints ninjutsu (CR 702.49), against
/// its printed text in a real game. A card whose whole text runs is played:
/// ninjutsu for its printed cost, then each other line. A card with another
/// line the engine does not run is refused by name
/// (<see cref="UnimplementedCards.Lines"/>, #4858, #4495) and its ninjutsu is not
/// offered. The pool decides the list: a card that prints ninjutsu and is in
/// neither table fails <see cref="EveryCardThatPrintsNinjutsu_IsPlayedOrRefused"/>.
/// </summary>
public sealed class NinjutsuCardsInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex PrintedNinjutsu = new(
        @"^Ninjutsu (?<cost>(?:\{[^}]+\})+)", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>What the turn leaves behind when the card is put in by
    /// ninjutsu for Memnite and deals its combat damage to Bob.</summary>
    public sealed record Played(string Card, int BobLife, int AliceLife = 20, bool? MayDraw = null)
    {
        public override string ToString() => Card;
    }

    /// <summary>The cards whose whole printed text runs.</summary>
    public static readonly Played[] PlayedCards =
    [
        new("Blade-Blizzard Kitsune", BobLife: 16),          // 2/2 double strike
        new("Dokuchi Shadow-Walker", BobLife: 15),           // 5/5
        new("Kaito, Bane of Nightmares", BobLife: 17),       // a 3/4 Ninja creature during his controller's turn
        new("Mukotai Ambusher", BobLife: 17, AliceLife: 23), // 3/2 lifelink
        new("Ninja of the Deep Hours", BobLife: 18, MayDraw: true),  // 2/2; "you may draw a card"
        new("Ninja of the New Moon", BobLife: 14),           // 6/3
    ];

    /// <summary>The cards refused for another printed line (#4858; Fallen
    /// Shinobi for #4495: the cards it exiles are never offered for play).</summary>
    public static readonly string[] RefusedCards =
    [
        "Azra Smokeshaper", "Biting-Palm Ninja", "Coiling Stalker", "Covert Technician", "Dokuchi Silencer",
        "Fallen Shinobi", "Higure, the Still Wind", "Ingenious Infiltrator", "Ink-Eyes, Servant of Oni", "Kappa Tech-Wrecker",
        "Mist-Syndicate Naga", "Mistblade Shinobi", "Moon-Circuit Hacker", "Moonblade Shinobi", "Moonsnare Specialist",
        "Nashi, Moon Sage's Scion", "Nezumi Prowler", "Okiba-Gang Shinobi", "Prosperous Thief", "Silver-Fur Master",
        "Skullsnatcher", "Spring-Leaf Avenger", "Thousand-Faced Shadow", "Throat Slitter", "Walker of Secret Ways",
    ];

    public static TheoryData<Played> PlayedRows() => new(PlayedCards);
    public static TheoryData<string> RefusedRows() => new(RefusedCards);

    private static string PrintedCost(string card) =>
        PrintedNinjutsu.Match(Repo.GetByName(card)!.OracleText!).Groups["cost"].Value;

    [Fact]
    public void EveryCardThatPrintsNinjutsu_IsPlayedOrRefused()
    {
        var rows = Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.OracleText is { } text && PrintedNinjutsu.IsMatch(text))
            .ToList();
        // A row a later refresh brought in without a definition is refused by the
        // new-card rule (#4633), whatever it prints (#4700).
        var awaiting = rows.Where(c => c.JoinedPool is not null && !ImplementedCardNames.Contains(c.Name)).ToList();
        awaiting.Select(c => c.Name).Should().Contain("Silent-Blade Oni");
        awaiting.Where(c => CardImplementation.IsImplementedInFull(c.Name, out _)).Should().BeEmpty();
        var printed = rows.Except(awaiting).Select(c => c.Name).Order(StringComparer.Ordinal).ToList();

        printed.Should().BeEquivalentTo(PlayedCards.Select(p => p.Card).Concat(RefusedCards),
            "a card that prints ninjutsu is played here against its text, or refused for the line that does not run");
        printed.Should().HaveCount(31);
    }

    // CR 702.49a — the printed cost and Memnite's return put the card onto the
    // battlefield tapped and attacking Bob; then the rest of its text.
    [Theory]
    [MemberData(nameof(PlayedRows))]
    public async Task Ninjutsu_PutsTheCardInForItsPrintedCost_AndItsOtherTextRuns(Played row)
    {
        var (game, alice, bob, memnite, ninja) = Table(row.Card);
        using var _ = game;
        CardImplementation.IsPlayable(ninja, out var reason).Should().BeTrue(reason);
        var cost = ManaCost.Parse(PrintedCost(row.Card));
        Ninjutsu.Of(ninja)!.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Single().Cost.ToString()
            .Should().Be(cost.ToString(), "the ability costs what the card prints");
        var handBefore = alice.Zones.Hand.GetCards().Count();
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(memnite, bob)]));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => new PriorityAction.ActivateAbility(Ninjutsu.Of(ninja)!, []));
        var entered = (Attacking: false, Tapped: false, Attacked: (object?)null);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => PriorityAction.Pass);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            var combat = CombatMembershipRegistryProvider.Current;
            entered = (combat.IsAttacking(ninja), ninja.IsTapped, combat.AttackedBy(ninja));
            return PriorityAction.Pass;
        });
        if (row.MayDraw is { } draw) script.QueueYesNo(draw);

        await game.RunTurnAsync(alice);

        entered.Should().Be((true, true, (object?)bob), "it enters tapped and attacking the player Memnite attacked");
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        memnite.Zone.Should().Be(ZoneType.Hand, "the unblocked attacker went back to its owner's hand");
        alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped)
            .Should().Be(cost.Generic + cost.White + cost.Blue + cost.Black + cost.Red + cost.Green, "the printed ninjutsu cost was paid");
        bob.LifeTotal.Should().Be(row.BobLife);
        alice.LifeTotal.Should().Be(row.AliceLife);
        // The Ninja left the hand, Memnite came back, the draw step drew one.
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 1 + (row.MayDraw == true ? 1 : 0));
    }

    // "You may draw a card": declined, nothing is drawn.
    [Fact]
    public async Task NinjaOfTheDeepHours_MayDeclineItsDraw()
    {
        var (game, alice, bob, memnite, ninja) = Table("Ninja of the Deep Hours");
        using var _ = game;
        var handBefore = alice.Zones.Hand.GetCards().Count();
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(memnite, bob)]));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => new PriorityAction.ActivateAbility(Ninjutsu.Of(ninja)!, []));
        script.QueueYesNo(false);

        await game.RunTurnAsync(alice);

        bob.LifeTotal.Should().Be(18);
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 1, "Memnite for the Ninja, and the draw step's card only");
    }

    // Kaito put in by ninjutsu is a planeswalker with his loyalty that is also
    // the 3/4 creature attacking; after combat his 0 ability sees the opponent
    // who lost life this turn: surveil 2, then draw one card.
    [Fact]
    public async Task Kaito_PutInByNinjutsu_HasHisLoyalty_AndHisZeroAbilityCountsTheDamagedOpponent()
    {
        var (game, alice, bob, memnite, kaito) = Table("Kaito, Bane of Nightmares");
        using var _ = game;
        var walker = (Planeswalker)kaito;
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(memnite, bob)]));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => new PriorityAction.ActivateAbility(Ninjutsu.Of(kaito)!, []));
        var (loyalty, hand) = (-1, -1);
        script.QueuePriorityAt(StepStateType.PostCombatMain, _ =>
        {
            (loyalty, hand) = (walker.Loyalty, alice.Zones.Hand.GetCards().Count());
            var zero = kaito.Abilities.OfType<Majik.Core.Abilities.LoyaltyAbility>().Single(a => a.LoyaltyChange == 0);
            return new PriorityAction.ActivateLoyaltyAbility(zero, []);
        });

        await game.RunTurnAsync(alice);

        loyalty.Should().Be(4, "he enters with his printed loyalty (CR 306.5b)");
        bob.LifeTotal.Should().Be(17);
        alice.Zones.Hand.GetCards().Count().Should().Be(hand + 1, "one opponent lost life this turn");
    }

    // #4858, #4495 — another printed line is not run: the card is not playable, so its
    // ninjutsu is not offered and an activation sent anyway does nothing.
    [Theory]
    [MemberData(nameof(RefusedRows))]
    public async Task ACardWithAnotherLineNotRun_IsRefused_AndItsNinjutsuIsNotOffered(string card)
    {
        var (game, alice, bob, memnite, ninja) = Table(card);
        using var _ = game;
        CardImplementation.IsPlayable(ninja, out var reason).Should().BeFalse();
        reason.Should().Contain($"#{UnimplementedCards.Lines[card].Issue}");
        Repo.GetByName(card)!.OracleText.Should().Contain(UnimplementedCards.Lines[card].Text, "the refusal quotes the printed line");
        Ninjutsu.Of(ninja).Should().NotBeNull("the keyword is bound; the card is refused for its other text");
        var offered = true;
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(memnite, bob)]));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            offered = PriorityLegalActions.Build(ctx).ActivatableAbilities.Any(a => a.PermanentInstanceId == ninja.InstanceId);
            return new PriorityAction.ActivateAbility(Ninjutsu.Of(ninja)!, []);
        });

        await game.RunTurnAsync(alice);

        offered.Should().BeFalse();
        ninja.Zone.Should().Be(ZoneType.Hand);
        memnite.Zone.Should().Be(ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(19, "Memnite dealt its 1");
    }

    /// <summary>Alice: Memnite to attack with, the card in hand, three of each
    /// basic land. Bob: three cards in the library and nothing to block with.</summary>
    private static (TestGame Game, Player Alice, Player Bob, Permanent Memnite, Permanent Ninja) Table(string card)
    {
        var game = new TestGame(
            alice: new(Deck: ["Island", "Island", "Island", "Island"]),
            bob: new(Deck: ["Swamp", "Swamp", "Swamp"]));
        var memnite = (Permanent)game.Place(game.Alice, "Memnite");
        var ninja = (Permanent)game.Place(game.Alice, card, ZoneType.Hand);
        foreach (var land in new[] { "Island", "Swamp", "Forest", "Plains" })
            for (var i = 0; i < 3; i++) game.Place(game.Alice, land);
        return (game, game.Alice, game.Bob, memnite, ninja);
    }
}
