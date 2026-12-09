using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.Factories;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5299 — hexproof, shroud and "hexproof from" protect every permanent, not
/// only creatures, and are judged against the permanent's controller now
/// (CR 702.11b, 702.11d, 702.18a, 608.2b). Real games through
/// <see cref="GameFacade"/>; the one predicate is
/// <see cref="Majik.Core.Rules.Targetability"/>.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private const string Jace = "Jace, the Mind Sculptor";

    private static List<PromptDto> WatchTargetPrompts(Table t, Guid player)
    {
        var prompts = new List<PromptDto>();
        t.Observe = p =>
        {
            if (p.PlayerId == player && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                lock (prompts) prompts.Add(p);
        };
        return prompts;
    }

    private static List<string> Offered(List<PromptDto> prompts)
    {
        lock (prompts) return prompts.SelectMany(p => p.Candidates ?? []).Select(c => c.Name).ToList();
    }

    /// <summary>Veil of Summer's grant, applied to Bob as Alice's Petty Theft
    /// (blue) waits on the stack aimed at Bob's planeswalker: as Petty Theft
    /// resolves Jace has hexproof from blue, so its only target is illegal and
    /// it does nothing (CR 702.11d, 608.2b). Veil of Summer itself is not
    /// castable in a player's game until its other clauses are (#3947), so the
    /// grant is its factory's resolution, run in the game.</summary>
    [Fact]
    public async Task VeilOfSummersGrant_InResponse_StopsAPlaneswalkerTargetingSpell()
    {
        var alice = new Seat { Hand = ["Brazen Borrower"], Lands = Lands(CardSubtype.Island, 2) };
        var bob = new Seat { Battlefield = [Jace] };
        var t = Build(alice, bob);
        var veiled = false;
        t.Facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (veiled || e.Spell.Card.Name is not ("Brazen Borrower" or "Petty Theft")) return;
            veiled = true;
            VeilOfSummerFactory.Resolve(t.Bob, turnState: null, t.Facade.Game.Services.Effects);
        });

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Brazen Borrower", () => true) { OptionKind = "Adventure", CastName = "Petty Theft", Targets = [Jace] });

        veiled.Should().BeTrue();
        t.Find(t.Bob, Jace, ZoneType.Battlefield).Should().NotBeNull("Petty Theft's only target gained hexproof from blue");
        t.Find(t.Alice, "Brazen Borrower", ZoneType.Graveyard).Should().NotBeNull(
            "a spell whose every target is illegal does not resolve (CR 608.2b) and is not exiled on an adventure (CR 715.4)");
    }

    /// <summary>Veil of Summer's grant applied to Bob before Alice acts: her
    /// Petty Theft then has no legal target (Jace has hexproof from blue) and is
    /// not offered (CR 601.2c, 702.11d).</summary>
    [Fact]
    public async Task VeilOfSummersGrant_First_LeavesAPlaneswalkerTargetingSpellUncastable()
    {
        var alice = new Seat { Hand = ["Brazen Borrower"], Lands = Lands(CardSubtype.Island, 2) };
        var bob = new Seat { Battlefield = [Jace] };
        var t = Build(alice, bob);
        using (t.Facade.Game.EnterScope())
            VeilOfSummerFactory.Resolve(t.Bob, turnState: null, t.Facade.Game.Services.Effects);
        var jace = (Permanent)t.Find(t.Bob, Jace, ZoneType.Battlefield)!;
        jace.HasEffectiveKeyword("Hexproof from Blue").Should().BeTrue("Veil gives every permanent of Bob's the grant, a planeswalker too");

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Brazen Borrower", () => true)
            { OptionKind = "Adventure", CastName = "Petty Theft", Targets = [Jace], Expected = false });

        t.Cast.Should().NotContain("Petty Theft", "its only possible target has hexproof from blue");
        t.Find(t.Bob, Jace, ZoneType.Battlefield).Should().NotBeNull();
    }

    /// <summary>Sterling Grove: "Other enchantments you control have shroud."
    /// Alice's Disenchant does not offer Bob's Leyline of Sanctity, a
    /// non-creature enchantment, and hits the Grove itself (CR 702.18a).</summary>
    [Fact]
    public async Task SterlingGrove_ProtectsANoncreatureEnchantment()
    {
        var alice = new Seat { Hand = ["Disenchant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Sterling Grove", "Leyline of Sanctity"] };
        var t = Build(alice, bob);
        var prompts = WatchTargetPrompts(t, t.Alice.Id);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Disenchant", () => true) { Targets = ["Sterling Grove"] });

        Offered(prompts).Should().Contain("Sterling Grove").And.NotContain("Leyline of Sanctity",
            "Sterling Grove gives Bob's other enchantments shroud (CR 702.18a)");
        t.Find(t.Bob, "Sterling Grove", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Leyline of Sanctity", ZoneType.Battlefield).Should().NotBeNull();
    }

    /// <summary>"Hexproof from multicolored" on Bob's artifact (granted, as
    /// Niv-Mizzet, Guildpact prints it): Alice's Assassin's Trophy, black and
    /// green, can't target it; her red Shatter can (CR 702.11d, 105.4).</summary>
    [Fact]
    public async Task HexproofFromMulticolored_StopsAMulticoloredSpell_NotAMonocoloredOne()
    {
        var alice = new Seat
        {
            Hand = ["Assassin's Trophy", "Shatter"],
            Lands = [CardSubtype.Swamp, CardSubtype.Forest, CardSubtype.Mountain, CardSubtype.Mountain],
        };
        var bob = new Seat { Battlefield = ["Mind Stone", "Ornithopter"] };
        var t = Build(alice, bob);
        var stone = (Permanent)t.Find(t.Bob, "Mind Stone", ZoneType.Battlefield)!;
        using (t.Facade.Game.EnterScope())
            stone.ActiveEffects!.Register(AbilityEffects.Grant(stone, "Hexproof from multicolored"));
        var prompts = WatchTargetPrompts(t, t.Alice.Id);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Assassin's Trophy", () => true) { Targets = ["Ornithopter"] },
            new Step(true, "Shatter", () => t.Find(t.Bob, "Ornithopter", ZoneType.Graveyard) is not null) { Targets = ["Mind Stone"] });

        prompts.Should().HaveCount(2, "Assassin's Trophy, then Shatter");
        (prompts[0].Candidates ?? []).Select(c => c.Name).Should().Contain("Ornithopter").And.NotContain("Mind Stone",
            "Assassin's Trophy is multicolored and Mind Stone has hexproof from multicolored");
        t.Find(t.Bob, "Mind Stone", ZoneType.Graveyard).Should().NotBeNull("Shatter is monocolored");
    }

    /// <summary>Alice steals Bob's Grizzly Bears with Malevolent Whispers and
    /// equips her Swiftfoot Boots to it: it has hexproof and Alice controls it.
    /// Bob, its owner, is now an opponent of its controller and his Lightning
    /// Bolt can't target it; Alice's own Lightning Bolt can (CR 702.11b:
    /// hexproof is about the controller now).</summary>
    [Fact]
    public async Task AStolenHexproofPermanent_IsTargetableByItsNewController_NotItsOwner()
    {
        var alice = new Seat
        {
            Hand = ["Malevolent Whispers", "Lightning Bolt"],
            Battlefield = ["Swiftfoot Boots"],
            Lands = Lands(CardSubtype.Mountain, 6),
        };
        var bob = new Seat { Hand = ["Lightning Bolt"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 1) };
        var t = Build(alice, bob);
        var bears = (Permanent)t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        bool Stolen() => ReferenceEquals(bears.Controller, t.Alice);
        bool Booted() => Stolen() && bears is Creature c && c.HasEffectiveKeyword("Hexproof");
        var bobsPrompts = new List<PromptDto>();
        var alicesPrompts = new List<PromptDto>();
        t.Observe = p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)) || !Booted()) return;
            var list = p.PlayerId == t.Bob.Id ? bobsPrompts : alicesPrompts;
            lock (list) list.Add(p);
        };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Malevolent Whispers", () => true) { Targets = ["Grizzly Bears"] },
            new Step(true, "Swiftfoot Boots", Stolen) { Activate = true, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] },
            new Step(false, "Lightning Bolt", Booted) { Targets = ["Alice"] },
            new Step(true, "Lightning Bolt", () => Booted() && t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand) is null) { Targets = ["Grizzly Bears"] });

        bobsPrompts.Should().NotBeEmpty("Bob's Lightning Bolt asked for its target after the Bears had hexproof");
        Offered(bobsPrompts).Should().NotContain("Grizzly Bears", "its owner is an opponent of its controller now");
        Offered(alicesPrompts).Should().Contain("Grizzly Bears", "its controller can target it");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("Alice's Lightning Bolt resolved on the stolen Bears");
        t.Alice.LifeTotal.Should().Be(17, "Bob's Lightning Bolt hit Alice instead");
    }
}
