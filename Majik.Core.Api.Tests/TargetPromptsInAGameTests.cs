using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3982 — every target prompt, for a spell or an ability, offers only what
/// that spell or ability can target (CR 115.4): no hexproof creature
/// (CR 702.11b), no shroud creature (CR 702.18a), no creature with protection
/// from the source's colour (CR 702.16b), no player with hexproof. Bob's
/// board: Slippery Bogle (hexproof), Auriok Champion (protection from black
/// and from red), Grizzly Bears (shroud from Lightning Greaves, equipped on
/// Bob's turn) and Llanowar Elves, the one legal target, which each source
/// then hits. Each source is red or black, so the Champion is protected from
/// all of them. A reflexive trigger takes the same path as the triggered
/// ability (TriggerManager → TargetCollection); a player with hexproof is #3908.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static readonly string[] Untargetable = ["Slippery Bogle", "Auriok Champion", "Grizzly Bears"];

    private static Seat ProtectedBoard(params string[] extra) => new()
    {
        Battlefield = ["Slippery Bogle", "Auriok Champion", "Grizzly Bears", "Llanowar Elves", "Lightning Greaves", .. extra],
    };

    /// <summary>Bob equips Lightning Greaves to Grizzly Bears on his turn (CR 702.6a).</summary>
    private static Step BobEquipsGreaves() =>
        new(false, "Lightning Greaves", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] };

    private static bool BearsHaveShroud(Table t) =>
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield) is Creature c && c.HasEffectiveKeyword("Shroud");

    /// <summary>Alice's target prompts, as the client receives them.</summary>
    private static List<PromptDto> WatchAlicesTargetPrompts(Table t)
    {
        var prompts = new List<PromptDto>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                lock (prompts) prompts.Add(p);
        };
        return prompts;
    }

    private static void OffersOnlyTheLegalTarget(Table t, List<PromptDto> prompts, string source)
    {
        BearsHaveShroud(t).Should().BeTrue("Bob equipped Lightning Greaves before Alice acted");
        prompts.Should().NotBeEmpty($"{source} asks for its target");
        var offered = prompts.SelectMany(p => p.Candidates ?? []).Select(c => c.Name).ToList();
        offered.Should().Contain("Llanowar Elves");
        offered.Should().NotContain(Untargetable,
            $"{source}'s prompt offers no hexproof, shroud or protected creature (CR 115.4, 702.11b, 702.18a, 702.16b)");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull($"{source} hit the legal target");
        foreach (var n in Untargetable)
            t.Find(t.Bob, n, ZoneType.Battlefield).Should().NotBeNull($"{n} could not be targeted");
    }

    /// <summary>A spell: Lightning Bolt, "any target".</summary>
    [Fact]
    public async Task ASpellsPrompt_OffersOnlyLegalTargets()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Lands = Lands(CardSubtype.Mountain, 1) };
        var bob = ProtectedBoard();
        var t = Build(alice, bob);
        var prompts = WatchAlicesTargetPrompts(t);

        await Play(t, alice, bob, 3, 0,
            BobEquipsGreaves(),
            new Step(true, "Lightning Bolt", () => BearsHaveShroud(t)) { Targets = ["Llanowar Elves"] });

        OffersOnlyTheLegalTarget(t, prompts, "Lightning Bolt");
    }
    /// <summary>An activated ability: Goblin Bombardment, "any target".</summary>
    [Fact]
    public async Task AnActivatedAbilitysPrompt_OffersOnlyLegalTargets()
    {
        var alice = new Seat { Battlefield = ["Goblin Bombardment", "Ornithopter"], Picks = ["Ornithopter"] };
        var bob = ProtectedBoard();
        var t = Build(alice, bob);
        var prompts = WatchAlicesTargetPrompts(t);

        await Play(t, alice, bob, 3, 0,
            BobEquipsGreaves(),
            new Step(true, "Goblin Bombardment", () => BearsHaveShroud(t))
            { Activate = true, From = ZoneType.Battlefield, Targets = ["Llanowar Elves"] });

        OffersOnlyTheLegalTarget(t, prompts, "Goblin Bombardment");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>A triggered ability: Ravenous Chupacabra's enters trigger,
    /// "destroy target creature an opponent controls".</summary>
    [Fact]
    public async Task ATriggeredAbilitysPrompt_OffersOnlyLegalTargets()
    {
        var alice = new Seat { Hand = ["Ravenous Chupacabra"], Lands = Lands(CardSubtype.Swamp, 4) };
        var bob = ProtectedBoard();
        var t = Build(alice, bob);
        var prompts = WatchAlicesTargetPrompts(t);

        await Play(t, alice, bob, 3, 0,
            BobEquipsGreaves(),
            new Step(true, "Ravenous Chupacabra", () => BearsHaveShroud(t)) { Targets = ["Llanowar Elves"] });

        OffersOnlyTheLegalTarget(t, prompts, "Ravenous Chupacabra");
    }

    /// <summary>A loyalty ability: Chandra, Torch of Defiance's −3, "4 damage
    /// to target creature".</summary>
    [Fact]
    public async Task ALoyaltyAbilitysPrompt_OffersOnlyLegalTargets()
    {
        var alice = new Seat { Hand = ["Chandra, Torch of Defiance"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = ProtectedBoard();
        var t = Build(alice, bob);
        var prompts = WatchAlicesTargetPrompts(t);

        await Play(t, alice, bob, 3, 0,
            BobEquipsGreaves(),
            new Step(true, "Chandra, Torch of Defiance", () => BearsHaveShroud(t)),
            new Step(true, "Chandra, Torch of Defiance", () => BearsHaveShroud(t))
            { Activate = true, Loyalty = true, Ability = 2, From = ZoneType.Battlefield, Targets = ["Llanowar Elves"] });

        OffersOnlyTheLegalTarget(t, prompts, "Chandra's −3");
    }

    /// <summary>#3990 review — CR 608.2b: Chandra's −3 targets Llanowar
    /// Elves; Bob responds with Snakeskin Veil, giving it hexproof. As the
    /// ability resolves its only target is illegal, so it does nothing.</summary>
    [Fact]
    public async Task ALoyaltyAbility_WhoseTargetGainsHexproofInResponse_DoesNothing()
    {
        var alice = new Seat { Hand = ["Chandra, Torch of Defiance"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat { Hand = ["Snakeskin Veil"], Battlefield = ["Llanowar Elves"], Lands = Lands(CardSubtype.Forest, 1) };
        var t = Build(alice, bob);
        bool AbilityOnTheStack() =>
            t.Find(t.Alice, "Chandra, Torch of Defiance", ZoneType.Battlefield) is Planeswalker { Loyalty: 1 }
            && t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield) is not null;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Chandra, Torch of Defiance", () => true),
            new Step(true, "Chandra, Torch of Defiance", () => true)
            { Activate = true, Loyalty = true, Ability = 2, From = ZoneType.Battlefield, Targets = ["Llanowar Elves"] },
            new Step(false, "Snakeskin Veil", AbilityOnTheStack) { Targets = ["Llanowar Elves"] });

        t.Find(t.Bob, "Snakeskin Veil", ZoneType.Graveyard).Should().NotBeNull("Bob cast Snakeskin Veil in response");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Battlefield).Should().NotBeNull(
            "the −3's only target gained hexproof, so the ability does nothing as it resolves (CR 608.2b)");
        ((Planeswalker)t.Find(t.Alice, "Chandra, Torch of Defiance", ZoneType.Battlefield)!).Loyalty.Should().Be(1,
            "the loyalty cost stays paid (CR 606.4)");
    }
}
