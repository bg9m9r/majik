using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards.Types;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5284 — CR 601.3e / 118.9a: a permission that names no price casts the card
/// as from the hand, so each way the card has of being cast is offered under it:
/// an adventure (CR 715.3), a half of a split card (CR 709.3) and a modal
/// double-faced card's back spell face (CR 712.8). The permission's own filter
/// is judged against the spell as it will be cast, so a face that does not meet
/// it is refused, and so is a card that meets it only as another face.
/// </summary>
public partial class CastOptionsInAGameTests
{
    private static readonly CardSubtype[] SevenForests = Enumerable.Repeat(CardSubtype.Forest, 7).ToArray();

    // Glarb, Calamity's Augur: spells with mana value 4 or greater from the top.
    private static Table UnderGlarb(CardSubtype[] lands, string onTop)
    {
        var t = Build([("Glarb, Calamity's Augur", ZoneType.Battlefield), (onTop, ZoneType.Exile)], lands, Nothing, NoLands);
        return t;
    }

    [Fact]
    public async Task UnderAugurOfAutumn_TheCreatureIsOffered_ButItsAdventureIsNot()
    {
        var t = Build([.. CovenCreatures, ("Bonecrusher Giant", ZoneType.Exile)],
            [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain], Nothing, NoLands);
        var giant = t.Find(t.Alice, "Bonecrusher Giant");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, giant, "normal"), Decide(OnTop(t, giant)));

        // Stomp is an instant: Augur of Autumn casts creature spells only (CR 601.3e).
        OptionsFor(prompts, giant).Select(o => o.Id).Should().Equal("normal");
        giant.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task UnderAugurOfAutumn_TheAdventureIsRefused_WhenProposed()
    {
        var t = Build([.. CovenCreatures, ("Bonecrusher Giant", ZoneType.Exile)],
            [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain], Nothing, NoLands);
        var giant = t.Find(t.Alice, "Bonecrusher Giant");
        var bob = t.Bob;

        var (refusal, _) = await SubmitOnce(t,
            () => new CastSpellCommand(giant.InstanceId, [bob.Id], null, null, CastOptionId: "adventure"),
            MainPhase, onRefused: null, decide: Decide(OnTop(t, giant)));

        refusal.Should().NotBeNull("Stomp is an instant, not a creature spell (CR 601.3e)");
        giant.Zone.Should().Be(ZoneType.Library);
        bob.LifeTotal.Should().Be(20);
    }

    // CR 601.3e / 118.9 — with Augur of Autumn (creatures, for their mana cost)
    // and Bolas's Citadel (any spell, for life), Stomp is covered only by the
    // Citadel: it may not borrow Augur's price because the card's other face is
    // a creature. The judge reads the face proposed, not any face.
    [Fact]
    public async Task UnderAugurAndCitadel_TheAdventureIsNotCastForItsManaCost()
    {
        var t = Build([.. CovenCreatures, ("Bolas's Citadel", ZoneType.Battlefield), ("Bonecrusher Giant", ZoneType.Exile)],
            [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain], Nothing, NoLands);
        var giant = t.Find(t.Alice, "Bonecrusher Giant");
        var bob = t.Bob;

        var (refusal, prompt) = await SubmitOnce(t,
            () => new CastSpellCommand(giant.InstanceId, [bob.Id], null, null, CastOptionId: "adventure"),
            MainPhase, onRefused: null, decide: Decide(OnTop(t, giant)));

        refusal.Should().NotBeNull("only the Citadel covers Stomp, and it casts for life, not mana (CR 118.9)");
        prompt.LegalActions!.CastOptions.Should().NotContain(o => o.CardInstanceId == giant.InstanceId && o.Id == "adventure");
        giant.Zone.Should().Be(ZoneType.Library);
        bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task UnderAPermissionForAnyCard_TheAdventureIsOffered_AsWellAsTheCreature()
    {
        // The Beast is {G}{G}; Heart's Desire ({G}) makes a 1/1 Human.
        var t = Build([("Lovestruck Beast", ZoneType.Exile)], [CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Forest], Nothing, NoLands);
        var beast = t.Find(t.Alice, "Lovestruck Beast");
        var onTop = OnTop(t, beast);
        var granted = false;

        // A grant of "play the top card" (Bolas's Citadel without its price), given inside the game.
        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, beast, "adventure"), (p, me) =>
        {
            if (!granted && p.ExpectedKinds.Contains(nameof(MulliganCommand)))
            {
                granted = true;
                LibraryTopPlayPermissions.AddGrant(new object(), t.Alice, TopPlayFilter.Any);
            }
            return onTop(p, me);
        });

        OptionsFor(prompts, beast).Select(o => o.Id).Should().BeEquivalentTo("normal", "adventure");
        OptionsFor(prompts, beast).Should().OnlyContain(o => o.Zone == "Library");
        beast.Zone.Should().Be(ZoneType.Exile, "an adventure that resolves exiles the card (CR 715.3d)");
    }

    [Fact]
    public async Task UnderGlarb_OneHalfOfASplitCard_IsOfferedAndCast_ButNotTheOtherNorBothFused()
    {
        // Beck // Call: {G}{U} and {4}{W}, with fuse. Only Call has mana value 4 or more.
        var t = UnderGlarb([.. SevenForests.Take(4), CardSubtype.Plains, CardSubtype.Plains, CardSubtype.Island], "Beck // Call");
        var card = t.Find(t.Alice, "Beck // Call");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, card, "split-right"), OnTop(t, card));

        var options = OptionsFor(prompts, card);
        // The left half is cheap, and fuse is cast only from the hand (CR 702.102a).
        options.Select(o => o.Id).Should().Equal("split-right");
        card.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name.Contains("Bird")).Should().Be(4);
    }

    [Fact]
    public async Task UnderMysticForge_OnlyTheBackFaceThatIsAnArtifact_IsOfferedAndCast()
    {
        // Birgi is a red creature ({2}{R}); Harnfel, Horn of Bounty ({4}{R}) is an artifact.
        var t = Build([("Mystic Forge", ZoneType.Battlefield), ("Birgi, God of Storytelling", ZoneType.Exile)],
            Enumerable.Repeat(CardSubtype.Mountain, 5).ToArray(), Nothing, NoLands);
        var birgi = t.Find(t.Alice, "Birgi, God of Storytelling");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, birgi, "back-face"), OnTop(t, birgi));

        var options = OptionsFor(prompts, birgi);
        options.Select(o => o.Id).Should().Equal("back-face");
        options[0].Zone.Should().Be("Library");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Harnfel, Horn of Bounty");
    }

    [Fact]
    public async Task AnAdventure_IsRefused_ForACardInTheGraveyardWithNoPermission()
    {
        var t = Build([("Bonecrusher Giant", ZoneType.Graveyard)],
            [CardSubtype.Mountain, CardSubtype.Mountain], Nothing, NoLands);
        var giant = t.Find(t.Alice, "Bonecrusher Giant");

        var (refusal, prompt) = await SubmitOnce(t,
            () => new CastSpellCommand(giant.InstanceId, [t.Bob.Id], null, null, CastOptionId: "adventure"), MainPhase);

        refusal.Should().NotBeNull("nothing lets Alice cast it from her graveyard (CR 601.3)");
        prompt.LegalActions!.CastOptions.Should().NotContain(o => o.CardInstanceId == giant.InstanceId);
        giant.Zone.Should().Be(ZoneType.Graveyard);
    }
}
