using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — Karn, the Great Creator in real games with deck-built cards: the static that stops the opponents'
/// artifacts' activated abilities, +1 (animate a noncreature artifact) and -2 (a wish: an artifact card from the
/// sideboard or face-up in exile, CR 400.11b, 701.20).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronKarnInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    private static ActivateLoyaltyAbilityCommand Loyalty(ICard karn, int change) =>
        new(karn.InstanceId, ((Planeswalker)karn).EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == change).Id);

    private static void Sideboard(LiveTable t, params string[] names) =>
        t.Facade.PopulateSideboard(t.Alice, names.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList());

    // ── static: activated abilities of artifacts your opponents control can't be activated ──

    private static async Task<bool?> BobsMapOffered(bool karnInPlay)
    {
        var t = LiveTable.Create(
            new Seat(Hand: karnInPlay ? ["Karn, the Great Creator"] : [], Battlefield: Wastes(4)),
            new Seat(Battlefield: ["Expedition Map", .. Wastes(2)]));
        var karn = karnInPlay ? t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator") : null;
        var map = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Expedition Map");
        var ability = map.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        bool? offered = null;
        await t.RunAsync(karn is null ? _ => null : t.InMain(() => LiveTable.Cast(karn)), p =>
        {
            if (offered is null && !t.AliceTurn && t.IsMain && t.StackCount == 0)
                offered = p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == map.InstanceId && a.AbilityId == ability.Id);
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        karn?.Zone.Should().Be(ZoneType.Battlefield);
        return offered;
    }

    [Fact]
    [Validates("Karn, the Great Creator", 1)]
    public async Task Karn_TheOpponentsArtifactsActivatedAbility_IsNotOffered_AndIsOfferedWithoutKarn()
    {
        (await BobsMapOffered(karnInPlay: false)).Should().BeTrue("the control: with no Karn, Bob's Expedition Map can be activated");
        (await BobsMapOffered(karnInPlay: true)).Should().BeFalse("CR 602.5c: activated abilities of artifacts Karn's opponents control can't be activated");
    }

    [Fact]
    [Validates("Karn, the Great Creator", 1)]
    public async Task Karn_ItsControllersOwnArtifacts_AreUnaffected()
    {
        // Karn is cast, so its static registers in the game (a starting-position Karn's would not).
        var t = LiveTable.Create(
            new Seat(Hand: ["Karn, the Great Creator"], Battlefield: ["Expedition Map", .. Wastes(6)]), new Seat());
        var karn = t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        var map = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        var ability = map.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        bool? offered = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(karn), () => { offered = t.Prompts.Last().LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == ability.Id); return null; }));
        t.Problems.Should().BeEmpty();
        karn.Zone.Should().Be(ZoneType.Battlefield);
        offered.Should().BeTrue();
    }

    [Fact]
    [Validates("Karn, the Great Creator", 1)]
    public async Task Karn_TheOpponentsArtifactsManaAbility_IsNotOffered_ThoughTheControllersIs()
    {
        // Mind Stone pays Expedition Map's {1}; under Karn it makes no mana for Bob. The control is the same
        // table without Karn: Bob can cast the Map. (Karn is cast, so its static registers in the game.)
        async Task<(bool? Castable, bool? Own)> Run(bool karnInPlay)
        {
            var t = LiveTable.Create(
                new Seat(Hand: karnInPlay ? ["Karn, the Great Creator"] : [], Battlefield: ["Mind Stone", .. Wastes(4)]),
                new Seat(Hand: ["Expedition Map"], Battlefield: ["Mind Stone"]));
            var karn = karnInPlay ? t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator") : null;
            var map = t.In(t.Bob, ZoneType.Hand, "Expedition Map");
            bool? castable = null;
            bool? own = null;
            await t.RunAsync(karn is null ? _ => null : t.InMain(() => LiveTable.Cast(karn), () =>
            {
                own = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == "Mind Stone")
                    .Abilities.OfType<IManaAbility>().Single() is var m && !Majik.Core.Rules.ActivatedAbilityRestrictions.IsManaAbilityRestricted(m);
                return null;
            }), p =>
            {
                if (castable is null && !t.AliceTurn && t.IsMain && t.StackCount == 0)
                    castable = p.LegalActions?.CastableCardIds.Contains(map.InstanceId);
                return null;
            }, maxTurns: 2);
            t.Problems.Should().BeEmpty();
            return (castable, own);
        }

        (await Run(karnInPlay: false)).Castable.Should().BeTrue("the control: with no Karn, Mind Stone pays for the Map");
        var (castable, own) = await Run(karnInPlay: true);
        castable.Should().BeFalse("Mind Stone's {T}: Add {C} is an activated ability of an artifact Bob controls (CR 605.1a)");
        own.Should().BeTrue("Karn's controller's own artifacts are unaffected");
    }

    // ── +1 ──────────────────────────────────────────────────────────────

    [Fact]
    [Validates("Karn, the Great Creator", 2)]
    public async Task Karn_PlusOne_TheTargetNoncreatureArtifact_BecomesAnArtifactCreature_WithPowerAndToughnessEqualToItsManaValue()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Karn, the Great Creator"], Battlefield: ["Mind Stone", "Memnite", .. Wastes(4)]), new Seat());
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        var stone = t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        t.PreferTargets.Add(stone.InstanceId);
        CardSnapshotDto? seen = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(karn), () => Loyalty(karn, 1), () =>
        {
            seen = t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards).Single(c => c.InstanceId == stone.InstanceId);
            return null;
        }));
        t.Problems.Should().BeEmpty();
        karn.Loyalty.Should().Be(6, "+1");
        var offered = t.Prompts.Where(p => p.Candidates is { Count: > 0 } && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).SelectMany(p => p.Candidates!).Select(c => c.Name).ToList();
        offered.Should().Contain("Mind Stone");
        offered.Should().NotContain("Memnite", "the target must be a noncreature artifact");
        seen.Should().NotBeNull();
        seen!.Types.Should().Contain(["Artifact", "Creature"]);
        (seen.Power, seen.Toughness).Should().Be((2, 2), "Mind Stone has mana value 2");
    }

    [Fact]
    [Validates("Karn, the Great Creator", 2)]
    public async Task Karn_PlusOne_OffersOnlyNoncreatureArtifacts_AsTargets_AndAddsOneLoyalty()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Karn, the Great Creator"], Battlefield: ["Mind Stone", "Memnite", "Wastes", .. Wastes(4)]), new Seat(Battlefield: ["Expedition Map"]));
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Mind Stone").InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(karn), () => Loyalty(karn, 1)));
        t.Problems.Should().BeEmpty();
        karn.Loyalty.Should().Be(6, "+1");
        var offered = t.Prompts.Where(p => p.Candidates is { Count: > 0 } && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).SelectMany(p => p.Candidates!).Select(c => c.Name).ToList();
        offered.Should().Contain(["Mind Stone", "Expedition Map"], "either player's noncreature artifacts");
        offered.Should().NotContain(["Memnite", "Wastes"], "a creature artifact and a land are not noncreature artifacts");
    }

    [Fact]
    [Validates("Karn, the Great Creator", 2)]
    public async Task Karn_PlusOne_UpToOneTarget_NoTargetAnimatesNothing_AndStillAddsLoyalty()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator", "Mind Stone"]), new Seat());
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var stone = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        t.DeclineTargets = true;
        await t.RunAsync(t.InMain(() => Loyalty(karn, 1)));
        t.Problems.Should().BeEmpty();
        karn.Loyalty.Should().Be(6);
        stone.HasType(CardType.Creature).Should().BeFalse("no target was chosen");
    }

    [Fact]
    [Validates("Karn, the Great Creator", 2)]
    public async Task Karn_PlusOne_TheArtifactStaysACreature_ThroughTheOpponentsTurn_AndIsNotOneOnKarnsControllersNextTurn()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator", "Mind Stone"]), new Seat());
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var stone = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        t.PreferTargets.Add(stone.InstanceId);
        bool? duringBobsTurn = null, atAlicesNextTurn = null;
        (int, int)? bobsTurnPt = null;
        await t.RunAsync(t.InMain(() => Loyalty(karn, 1)), p =>
        {
            if (duringBobsTurn is null && !t.AliceTurn && t.IsMain && t.StackCount == 0)
            {
                duringBobsTurn = stone.IsEffectivelyCreature();
                bobsTurnPt = (stone.GetEffectivePower(), stone.GetEffectiveToughness());
            }
            else if (duringBobsTurn is not null && atAlicesNextTurn is null && t.AliceTurn && t.IsMain && t.StackCount == 0)
                atAlicesNextTurn = stone.IsEffectivelyCreature();
            return null;
        }, maxTurns: 3);
        t.Problems.Should().BeEmpty();
        duringBobsTurn.Should().BeTrue("\"until your next turn\" (CR 611.2b): it is still an artifact creature during Bob's turn, after the cleanup step");
        bobsTurnPt.Should().Be((2, 2));
        atAlicesNextTurn.Should().BeFalse("it is a noncreature artifact again when Karn's controller's next turn begins");
    }

    // ── -2 ──────────────────────────────────────────────────────────────

    [Fact]
    [Validates("Karn, the Great Creator", 3)]
    public async Task Karn_MinusTwo_PutsAnArtifactCardFromTheSideboard_IntoTheHand_AndOnlyAnArtifact()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator"]), new Seat());
        Sideboard(t, "Dismember", "Wurmcoil Engine");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var wurmcoil = t.In(t.Alice, ZoneType.Sideboard, "Wurmcoil Engine");
        var dismember = t.In(t.Alice, ZoneType.Sideboard, "Dismember");
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        karn.Loyalty.Should().Be(3, "-2");
        wurmcoil.Zone.Should().Be(ZoneType.Hand, "the artifact card from outside the game is put into the hand");
        dismember.Zone.Should().Be(ZoneType.Sideboard, "an instant is not an artifact card");
        var shown = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && (p.RevealView is not null || p.ChoiceView is not null)).ToList();
        shown.Should().NotBeEmpty("the card is chosen (and revealed) through a prompt: the sideboard held one eligible artifact");
    }

    [Fact]
    [Validates("Karn, the Great Creator", 3)]
    public async Task Karn_MinusTwo_ThePersonChoosesAmongSeveralArtifactCards()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator"]), new Seat());
        Sideboard(t, "Wurmcoil Engine", "Pithing Needle", "Cursed Totem");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var needle = t.In(t.Alice, ZoneType.Sideboard, "Pithing Needle");
        t.PreferTargets.Add(needle.InstanceId);
        t.PreferNames.Add("Pithing Needle");
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        needle.Zone.Should().Be(ZoneType.Hand, "the card she chose, not the first one");
        t.Alice.Zones.Hand.GetCards().Count(c => c.Zone == ZoneType.Hand && c.Name is "Wurmcoil Engine" or "Cursed Totem").Should().Be(0);
        t.Alice.Zones.Sideboard.Count.Should().Be(2);
    }

    [Fact]
    [Validates("Karn, the Great Creator", 3)]
    public async Task Karn_MinusTwo_AFaceUpArtifactCardInExile_CanBeChosen()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator"], Graveyard: ["Mind Stone"]), new Seat());
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var stone = t.In(t.Alice, ZoneType.Graveyard, "Mind Stone");
        t.Alice.Zones.Graveyard.RemoveCard(stone);
        t.Alice.Zones.Exile.AddCard(stone);
        stone.SetZone(ZoneType.Exile);
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        stone.Zone.Should().Be(ZoneType.Hand, "CR 400.11b: a face-up artifact card the controller owns in exile");
        karn.Loyalty.Should().Be(3);
    }

    [Fact]
    [Validates("Karn, the Great Creator", 3)]
    public async Task Karn_MinusTwo_OffersTheSideboardAndFaceUpExileTogether_AndOnlyArtifactCardsTheControllerOwnsFaceUp()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Karn, the Great Creator"], Graveyard: ["Mind Stone", "Dismember", "Pithing Needle"]),
            new Seat(Graveyard: ["Expedition Map"]));
        Sideboard(t, "Wurmcoil Engine");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var stone = Exile(t, t.Alice, "Mind Stone");
        var dismember = Exile(t, t.Alice, "Dismember");
        var needle = Exile(t, t.Alice, "Pithing Needle");
        ((Card)needle).MarkExiledFaceDown([]);
        var map = Exile(t, t.Bob, "Expedition Map");
        var wurmcoil = t.In(t.Alice, ZoneType.Sideboard, "Wurmcoil Engine");
        t.PreferTargets.Add(stone.InstanceId);
        t.PreferNames.Add("Mind Stone");
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        var offered = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ChoiceOptions is { Count: > 0 }).SelectMany(p => p.ChoiceOptions!).Select(o => o.Label).ToList();
        offered.Should().BeEquivalentTo(["Wurmcoil Engine", "Mind Stone"], "the sideboard and a face-up exiled artifact card are one list; an instant, a face-down card and the opponent's exile are not eligible");
        stone.Zone.Should().Be(ZoneType.Hand, "her pick");
        wurmcoil.Zone.Should().Be(ZoneType.Sideboard);
        dismember.Zone.Should().Be(ZoneType.Exile);
        needle.Zone.Should().Be(ZoneType.Exile);
        map.Zone.Should().Be(ZoneType.Exile);
    }

    // ── -2: the choice as a client sees it (#4396) ──

    private static (LiveTable Table, Planeswalker Karn, ICard Wurmcoil, ICard Stone) KarnWithBothPiles()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator"], Graveyard: ["Mind Stone"]), new Seat());
        Sideboard(t, "Wurmcoil Engine");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        return (t, karn, t.In(t.Alice, ZoneType.Sideboard, "Wurmcoil Engine"), Exile(t, t.Alice, "Mind Stone"));
    }

    private static List<CardRevealedEvent> Reveals(LiveTable t)
    {
        var seen = new List<CardRevealedEvent>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => { lock (seen) seen.Add(e); });
        return seen;
    }

    [Fact]
    public async Task Karn_MinusTwo_TheChoiceSaysWhichZoneAndOwnerEachCardHas()
    {
        var (t, karn, wurmcoil, stone) = KarnWithBothPiles();
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        var choice = t.Prompts.Single(p => p.PlayerId == t.Alice.Id && p.ChoiceView is not null);
        choice.Candidates!.Select(c => (c.InstanceId, c.Zone, c.OwnerId)).Should().BeEquivalentTo(
            [(wurmcoil.InstanceId, "Sideboard", (Guid?)t.Alice.Id), (stone.InstanceId, "Exile", (Guid?)t.Alice.Id)],
            "the client shows the two sources as two piles");
    }

    [Fact]
    public async Task Karn_MinusTwo_CanBeDeclined_AndThenNothingMovesOrIsRevealed()
    {
        var (t, karn, wurmcoil, stone) = KarnWithBothPiles();
        var reveals = Reveals(t);
        int? min = null;
        t.ChoiceAnswer = p =>
        {
            min = p.ChoiceView!.Min;
            return new ChoiceCommand(p.ChoiceView.Kind, Array.Empty<Guid>());
        };
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        min.Should().Be(0, "\"You may\": a client offers to take nothing only when the choice's minimum is 0");
        wurmcoil.Zone.Should().Be(ZoneType.Sideboard);
        stone.Zone.Should().Be(ZoneType.Exile);
        reveals.Should().BeEmpty();
        karn.Loyalty.Should().Be(3, "the cost was paid (CR 606.3)");
    }

    [Fact]
    public async Task Karn_MinusTwo_ACardTakenFromOutsideTheGame_IsRevealedToEveryPlayer()
    {
        var (t, karn, wurmcoil, _) = KarnWithBothPiles();
        var reveals = Reveals(t);
        t.PreferTargets.Add(wurmcoil.InstanceId);
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        wurmcoil.Zone.Should().Be(ZoneType.Hand);
        var reveal = reveals.Should().ContainSingle("\"reveal an artifact card you own from outside the game\" (CR 701.20)").Subject;
        reveal.Card.Should().BeSameAs(wurmcoil);
        reveal.From.Should().Be(ZoneType.Sideboard);
        reveal.Player.Should().BeSameAs(t.Alice);
        reveal.Viewers.Should().BeNull("a reveal is public");
    }

    [Fact]
    public async Task Karn_MinusTwo_ACardTakenFromExile_IsNotRevealed()
    {
        var (t, karn, _, stone) = KarnWithBothPiles();
        var reveals = Reveals(t);
        t.PreferTargets.Add(stone.InstanceId);
        await t.RunAsync(t.InMain(() => Loyalty(karn, -2)));
        t.Problems.Should().BeEmpty();
        stone.Zone.Should().Be(ZoneType.Hand);
        reveals.Should().BeEmpty("it was already face up (CR 406.3): the text only chooses it");
    }

    private static ICard Exile(LiveTable t, Player owner, string name)
    {
        var card = t.In(owner, ZoneType.Graveyard, name);
        owner.Zones.Graveyard.RemoveCard(card);
        owner.Zones.Exile.AddCard(card);
        card.SetZone(ZoneType.Exile);
        return card;
    }

    [Fact]
    [Validates("Karn, the Great Creator", 3)]
    public async Task Karn_MinusTwo_WithNoArtifactCardOutsideTheGame_StillCostsTheLoyalty_AndGetsNothing()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Karn, the Great Creator"]), new Seat());
        Sideboard(t, "Dismember", "Ceremonious Rejection");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, "Karn, the Great Creator");
        var handBefore = -1;
        await t.RunAsync(t.InMain(() => { handBefore = t.Alice.Zones.Hand.Count; return Loyalty(karn, -2); }));
        t.Problems.Should().BeEmpty();
        karn.Loyalty.Should().Be(3);
        t.Alice.Zones.Hand.Count.Should().Be(handBefore, "no artifact card to take (the ability says \"you may\")");
        t.Alice.Zones.Sideboard.Count.Should().Be(2);
    }
}
