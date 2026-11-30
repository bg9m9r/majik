using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3981 — every printed line of the lands in the Yawgmoth and Burn lists, in
/// real games with the deck-built card played from the hand (CR 305.1): what
/// it is (line 0: a land, its types, no mana cost), how it enters, and each
/// ability, with the case where it must not work.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DeckLandLinesInAGameTests
{
    // ------------------------------------------------------------------
    // Shapes
    // ------------------------------------------------------------------

    /// <summary>The outcome of playing a land and, optionally, casting a spell after.</summary>
    private sealed record Played(LiveTable T, ICard Land, bool? EnteredTapped, bool CastOffered, bool CastOfferedTurnOne, ICard? Spell);

    /// <summary>
    /// Alice plays <paramref name="land"/> from her hand in her first main
    /// phase; then, if <paramref name="spell"/> is given, casts it as soon as
    /// it is offered with an empty stack in one of her main phases. Records
    /// whether the land entered tapped (CR 614.1c) and whether the spell was
    /// ever offered while it was in her hand.
    /// </summary>
    private static async Task<Played> PlayThenCast(
        string land, string? spell = null, string[]? battlefield = null, string[]? hand = null,
        string[]? library = null, string[]? graveyard = null, int wastes = 20, int turns = 1,
        Seat? bob = null, Action<LiveTable>? setup = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [land, .. spell is null ? Array.Empty<string>() : [spell], .. hand ?? []],
                Battlefield: battlefield, Graveyard: graveyard, Library: library, Wastes: wastes),
            bob ?? new Seat());
        setup?.Invoke(t);
        var card = t.In(t.Alice, ZoneType.Hand, land);
        var spellCard = spell is null ? null : t.In(t.Alice, ZoneType.Hand, spell);
        bool? tapped = null;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield && tapped is null)
                tapped = (e.Card as Permanent)?.IsTapped;
        });
        var played = false;
        var cast = false;
        var offered = false;
        var offeredTurnOne = false;
        var aliceTurns = 0;
        var lastActive = Guid.Empty;
        await t.RunAsync(p =>
        {
            if (t.Facade.ActivePlayerId != lastActive)
            {
                lastActive = t.Facade.ActivePlayerId;
                if (t.AliceTurn) aliceTurns++;
            }
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!played)
            {
                played = true;
                return new PlayLandCommand(card.InstanceId);
            }
            if (spellCard is null || cast) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == spellCard.InstanceId) != true) return null;
            offered = true;
            if (aliceTurns <= 1) offeredTurnOne = true;
            cast = true;
            return LiveTable.Cast(spellCard);
        }, maxTurns: turns);
        t.Problems.Should().BeEmpty();
        played.Should().BeTrue();
        return new Played(t, card, tapped, offered, offeredTurnOne, spellCard);
    }

    /// <summary>
    /// Alice activates <paramref name="permanent"/>'s activated (non-mana)
    /// ability once in her first main phase with an empty stack, if it is
    /// offered; returns whether it was offered.
    /// </summary>
    private static async Task<bool> Activate(LiveTable t, ICard permanent, Func<PromptDto, bool>? before = null)
    {
        var sent = false;
        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (before is not null && !before(p)) return null;
            var r = p.LegalActions?.ActivatableAbilities
                .FirstOrDefault(a => a.PermanentInstanceId == permanent.InstanceId && a.Kind == "Activated");
            if (r is null) return null;
            sent = true;
            return new ActivateAbilityCommand(permanent.InstanceId, r.AbilityId);
        });
        t.Problems.Should().BeEmpty();
        return sent;
    }

    private static Permanent Perm(ICard c) => (Permanent)c;

    private static void IsALandWithNoManaCost(ICard land, params CardSubtype[] subtypes)
    {
        land.Zone.Should().Be(ZoneType.Battlefield, "it was played as the turn's land (CR 305.1), not cast");
        land.HasType(CardType.Land).Should().BeTrue();
        land.ManaCost.Should().BeNullOrEmpty("a land has no mana cost (CR 202.1a)");
        foreach (var s in subtypes) land.HasSubtype(s).Should().BeTrue($"it is a {s}");
    }

    // ------------------------------------------------------------------
    // Basic lands: line 0 (CR 305.6 — the basic land type gives the mana ability)
    // ------------------------------------------------------------------

    [Theory]
    [Validates("Forest", 0)]
    [Validates("Swamp", 0)]
    [Validates("Mountain", 0)]
    [InlineData("Forest", "Llanowar Elves")]
    [InlineData("Swamp", "Duress")]
    [InlineData("Mountain", "Lightning Bolt")]
    public async Task ABasicLand_IsPlayed_AndTapsForItsColour(string land, string spell)
    {
        var r = await PlayThenCast(land, spell);

        IsALandWithNoManaCost(r.Land, Enum.Parse<CardSubtype>(land));
        r.Land.HasSupertype(CardSupertype.Basic).Should().BeTrue();
        r.EnteredTapped.Should().BeFalse();
        r.CastOffered.Should().BeTrue($"{land} pays the one coloured pip of {spell}");
        r.Spell!.Zone.Should().NotBe(ZoneType.Hand);
        Perm(r.Land).IsTapped.Should().BeTrue("it was tapped for the spell");
    }

    [Theory]
    [Validates("Forest", 0)]
    [Validates("Swamp", 0)]
    [Validates("Mountain", 0)]
    [InlineData("Forest", "Duress")]
    [InlineData("Swamp", "Llanowar Elves")]
    [InlineData("Mountain", "Llanowar Elves")]
    public async Task ABasicLand_DoesNotMakeAnotherColour(string land, string spell)
    {
        var r = await PlayThenCast(land, spell);
        r.CastOffered.Should().BeFalse($"{land} makes only its own colour");
    }

    // ------------------------------------------------------------------
    // Fetch lands: line 0 and line 1 (CR 701.23 search, 119.4 pay life)
    // ------------------------------------------------------------------

    public static TheoryData<string, string, string> Fetches() => new()
    {
        { "Misty Rainforest", "Forest", "Swamp" },
        { "Verdant Catacombs", "Swamp", "Island" },
        { "Windswept Heath", "Plains", "Mountain" },
        { "Arid Mesa", "Mountain", "Forest" },
        { "Bloodstained Mire", "Swamp", "Forest" },
        { "Scalding Tarn", "Island", "Plains" },
        { "Wooded Foothills", "Forest", "Island" },
    };

    [Theory]
    [Validates("Misty Rainforest", 0)][Validates("Misty Rainforest", 1)]
    [Validates("Verdant Catacombs", 0)][Validates("Verdant Catacombs", 1)]
    [Validates("Windswept Heath", 0)][Validates("Windswept Heath", 1)]
    [Validates("Arid Mesa", 0)][Validates("Arid Mesa", 1)]
    [Validates("Bloodstained Mire", 0)][Validates("Bloodstained Mire", 1)]
    [Validates("Scalding Tarn", 0)][Validates("Scalding Tarn", 1)]
    [Validates("Wooded Foothills", 0)][Validates("Wooded Foothills", 1)]
    [MemberData(nameof(Fetches))]
    public async Task AFetchLand_PaysOneLife_SacrificesItself_AndPutsALandOfItsTypesOntoTheBattlefieldUntapped(
        string fetch, string finds, string _)
    {
        var r = await PlayThenCast(fetch, library: [finds]);
        IsALandWithNoManaCost(r.Land);
        r.EnteredTapped.Should().BeFalse();

        var t = LiveTable.Create(new Seat(Battlefield: [fetch], Library: [finds]), new Seat());
        var land = t.In(t.Alice, ZoneType.Battlefield, fetch);
        (await Activate(t, land)).Should().BeTrue($"{fetch}'s ability is offered");

        t.Alice.LifeTotal.Should().Be(19, "it costs 1 life");
        land.Zone.Should().Be(ZoneType.Graveyard, "it sacrifices itself");
        var found = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().SingleOrDefault(c => c.Name == finds);
        found.Should().NotBeNull($"it finds a {finds}");
        found!.IsTapped.Should().BeFalse("the land is put onto the battlefield untapped");
    }

    [Theory]
    [Validates("Misty Rainforest", 1)]
    [Validates("Verdant Catacombs", 1)]
    [Validates("Windswept Heath", 1)]
    [Validates("Arid Mesa", 1)]
    [Validates("Bloodstained Mire", 1)]
    [Validates("Scalding Tarn", 1)]
    [Validates("Wooded Foothills", 1)]
    [MemberData(nameof(Fetches))]
    public async Task AFetchLand_DoesNotFindALandOfAnotherType(string fetch, string _, string other)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [fetch], Library: [other]), new Seat());
        var land = t.In(t.Alice, ZoneType.Battlefield, fetch);
        (await Activate(t, land)).Should().BeTrue();

        land.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == other, $"a {other} is not a card the fetch can find");
        t.Alice.Zones.Library.GetCards().Should().Contain(c => c.Name == other);
    }

    // ------------------------------------------------------------------
    // Shock lands: Overgrown Tomb line 0, Sacred Foundry lines 0 and 1
    // ------------------------------------------------------------------

    [Theory]
    [Validates("Overgrown Tomb", 0)]
    [Validates("Sacred Foundry", 0)]
    [Validates("Sacred Foundry", 1)]
    [InlineData("Overgrown Tomb", "Llanowar Elves", CardSubtype.Swamp, CardSubtype.Forest)]
    [InlineData("Overgrown Tomb", "Duress", CardSubtype.Swamp, CardSubtype.Forest)]
    [InlineData("Sacred Foundry", "Lightning Bolt", CardSubtype.Mountain, CardSubtype.Plains)]
    [InlineData("Sacred Foundry", "Savannah Lions", CardSubtype.Mountain, CardSubtype.Plains)]
    public async Task AShockLand_PaidTwoLife_EntersUntapped_AndTapsForEitherType(string land, string spell, CardSubtype a, CardSubtype b)
    {
        var r = await PlayThenCast(land, spell);

        IsALandWithNoManaCost(r.Land, a, b);
        r.T.Alice.LifeTotal.Should().Be(18, "Alice paid 2 life as it entered");
        r.EnteredTapped.Should().BeFalse();
        r.CastOffered.Should().BeTrue($"its land types give it the mana for {spell} (CR 305.6)");
    }

    [Fact]
    [Validates("Sacred Foundry", 1)]
    public async Task SacredFoundry_NotPaid_EntersTapped_AndAliceKeepsHerLife()
    {
        var r = await PlayThenCast("Sacred Foundry", "Lightning Bolt", setup: t => t.YesNoAnswer = false);

        r.EnteredTapped.Should().BeTrue("if you don't pay, it enters tapped");
        r.T.Alice.LifeTotal.Should().Be(20);
        r.CastOffered.Should().BeFalse("a tapped land cannot pay for the Bolt");
    }

    // ------------------------------------------------------------------
    // Surveil lands: Underground Mortuary and Elegant Parlor lines 0-2
    // ------------------------------------------------------------------

    [Theory]
    [Validates("Underground Mortuary", 1)]
    [Validates("Underground Mortuary", 2)]
    [Validates("Elegant Parlor", 1)]
    [Validates("Elegant Parlor", 2)]
    [InlineData("Underground Mortuary", true)]
    [InlineData("Underground Mortuary", false)]
    [InlineData("Elegant Parlor", true)]
    [InlineData("Elegant Parlor", false)]
    public async Task ASurveilLand_EntersTapped_AndSurveilsOne(string land, bool toGraveyard)
    {
        var r = await PlayThenCast(land, library: ["Grizzly Bears"], wastes: 0, setup: t => t.SurveilToGraveyard = toGraveyard);

        r.EnteredTapped.Should().BeTrue("this land enters tapped");
        var bears = r.T.Alice.Zones.Graveyard.GetCards().Any(c => c.Name == "Grizzly Bears");
        bears.Should().Be(toGraveyard, "surveil 1 looks at the top card and puts it into the graveyard or back on top");
        if (!toGraveyard) r.T.Alice.Zones.Library.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
    }

    [Theory]
    [Validates("Underground Mortuary", 0)]
    [Validates("Elegant Parlor", 0)]
    [InlineData("Underground Mortuary", "Llanowar Elves", CardSubtype.Swamp, CardSubtype.Forest)]
    [InlineData("Underground Mortuary", "Duress", CardSubtype.Swamp, CardSubtype.Forest)]
    [InlineData("Elegant Parlor", "Lightning Bolt", CardSubtype.Mountain, CardSubtype.Plains)]
    [InlineData("Elegant Parlor", "Savannah Lions", CardSubtype.Mountain, CardSubtype.Plains)]
    public async Task ASurveilLand_TapsForEitherType_FromItsNextTurn(string land, string spell, CardSubtype a, CardSubtype b)
    {
        var r = await PlayThenCast(land, spell, turns: 3);

        IsALandWithNoManaCost(r.Land, a, b);
        r.CastOfferedTurnOne.Should().BeFalse("it entered tapped");
        r.CastOffered.Should().BeTrue($"untapped on Alice's next turn, it makes the mana for {spell}");
        r.Spell!.Zone.Should().NotBe(ZoneType.Hand);
    }

    // ------------------------------------------------------------------
    // Inspiring Vantage lines 0-2 (fast land)
    // ------------------------------------------------------------------

    [Theory]
    [Validates("Inspiring Vantage", 1)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task InspiringVantage_EntersTapped_OnlyWithThreeOrMoreOtherLands(int others, bool tapped)
    {
        var r = await PlayThenCast("Inspiring Vantage", battlefield: Enumerable.Repeat("Wastes", others).ToArray());
        r.EnteredTapped.Should().Be(tapped, $"with {others} other lands");
    }

    [Theory]
    [Validates("Inspiring Vantage", 0)]
    [Validates("Inspiring Vantage", 2)]
    [InlineData("Lightning Bolt")]
    [InlineData("Savannah Lions")]
    public async Task InspiringVantage_TapsForRedOrWhite(string spell)
    {
        var r = await PlayThenCast("Inspiring Vantage", spell);
        IsALandWithNoManaCost(r.Land);
        r.CastOffered.Should().BeTrue();
        r.Spell!.Zone.Should().NotBe(ZoneType.Hand);
    }

    [Fact]
    [Validates("Inspiring Vantage", 2)]
    public async Task InspiringVantage_DoesNotTapForGreen()
    {
        var r = await PlayThenCast("Inspiring Vantage", "Llanowar Elves");
        r.CastOffered.Should().BeFalse();
    }

    // ------------------------------------------------------------------
    // Boseiju, Who Endures lines 0-2
    // ------------------------------------------------------------------

    [Fact]
    [Validates("Boseiju, Who Endures", 0)]
    [Validates("Boseiju, Who Endures", 1)]
    public async Task Boseiju_IsALegendaryLand_ThatTapsForGreen()
    {
        var r = await PlayThenCast("Boseiju, Who Endures", "Llanowar Elves");
        IsALandWithNoManaCost(r.Land);
        r.Land.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        r.CastOffered.Should().BeTrue();
        r.Spell!.Zone.Should().NotBe(ZoneType.Hand);
    }

    [Fact]
    [Validates("Boseiju, Who Endures", 1)]
    public async Task Boseiju_DoesNotTapForBlack()
    {
        var r = await PlayThenCast("Boseiju, Who Endures", "Duress");
        r.CastOffered.Should().BeFalse();
    }

    /// <summary>Channel destroys Bob's nonbasic land, not his basic one, and
    /// Bob may search for a land with a basic land type.</summary>
    [Fact]
    [Validates("Boseiju, Who Endures", 2)]
    public async Task Boseiju_Channel_DestroysANonbasicLand_AndItsControllerSearchesForALandWithABasicType()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Boseiju, Who Endures"], Battlefield: ["Forest", "Wastes"]),
            new Seat(Battlefield: ["Forest", "Underground Mortuary"], Library: ["Swamp"]));
        var boseiju = t.In(t.Alice, ZoneType.Hand, "Boseiju, Who Endures");
        var bobsForest = t.In(t.Bob, ZoneType.Battlefield, "Forest");
        var mortuary = t.In(t.Bob, ZoneType.Battlefield, "Underground Mortuary");

        (await Activate(t, boseiju)).Should().BeTrue("channel is offered from the hand with {1}{G} available");

        List<PromptDto> targetPrompts;
        lock (t.Prompts) targetPrompts = t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).ToList();
        targetPrompts.Should().NotBeEmpty();
        targetPrompts.SelectMany(p => p.Candidates ?? []).Select(c => c.InstanceId).Should()
            .NotContain(bobsForest.InstanceId, "a basic land is not a legal target").And.Contain(mortuary.InstanceId);
        boseiju.Zone.Should().Be(ZoneType.Graveyard, "it was discarded to pay");
        mortuary.Zone.Should().Be(ZoneType.Graveyard);
        bobsForest.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Swamp", "Bob searched for a land with a basic land type");
    }

    // ------------------------------------------------------------------
    // Dryad Arbor line 0
    // ------------------------------------------------------------------

    [Fact]
    [Validates("Dryad Arbor", 0)]
    public async Task DryadArbor_IsAGreenOneOneLandCreature_PlayedAsALand_WithSummoningSickness()
    {
        var r = await PlayThenCast("Dryad Arbor", "Llanowar Elves", turns: 3);

        IsALandWithNoManaCost(r.Land, CardSubtype.Forest, CardSubtype.Dryad);
        r.Land.HasType(CardType.Creature).Should().BeTrue();
        var arbor = (Creature)r.Land;
        arbor.Power.Should().Be(1);
        arbor.Toughness.Should().Be(1);
        CardColors.GetColors(arbor).Select(c => c.ToString()).Should().Equal(new[] { "Green" }, "its color indicator is green");
        r.CastOfferedTurnOne.Should().BeFalse("a creature that came under Alice's control this turn cannot use {T} (CR 302.6)");
        r.CastOffered.Should().BeTrue("on her next turn it taps for {G}");
    }

    // ------------------------------------------------------------------
    // Spymaster's Vault lines 0-3
    // ------------------------------------------------------------------

    [Theory]
    [Validates("Spymaster's Vault", 0)]
    [Validates("Spymaster's Vault", 1)]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "Forest" }, true)]
    [InlineData(new[] { "Swamp" }, false)]
    public async Task SpymastersVault_EntersTapped_UnlessAliceControlsASwamp(string[] battlefield, bool tapped)
    {
        var r = await PlayThenCast("Spymaster's Vault", battlefield: battlefield);
        IsALandWithNoManaCost(r.Land);
        r.EnteredTapped.Should().Be(tapped);
    }

    [Fact]
    [Validates("Spymaster's Vault", 2)]
    public async Task SpymastersVault_TapsForBlack()
    {
        var r = await CastNamingTheSource("Spymaster's Vault", "Duress", []);
        r.Cast.Should().BeTrue("the Vault makes the {B}");
        r.SourceTapped.Should().BeTrue();
    }

    [Fact]
    [Validates("Spymaster's Vault", 2)]
    public async Task SpymastersVault_DoesNotTapForGreen()
    {
        var r = await CastNamingTheSource("Spymaster's Vault", "Llanowar Elves", []);
        r.Cast.Should().BeFalse();
    }

    /// <summary>
    /// Alice has <paramref name="source"/> and <paramref name="others"/> on the
    /// battlefield and casts <paramref name="spell"/>, naming
    /// <paramref name="source"/> as the only source in the mana prompt (CR
    /// 601.2g, 605.3a), so it is the source's mana ability that must pay.
    /// </summary>
    private static async Task<(bool Cast, bool SourceTapped, LiveTable T)> CastNamingTheSource(string source, string spell, string[] others)
    {
        var t = LiveTable.Create(new Seat(Hand: [spell], Battlefield: [source, .. others]), new Seat());
        var src = t.In(t.Alice, ZoneType.Battlefield, source);
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { src.InstanceId });
        var sent = false;
        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) != true) return null;
            sent = true;
            return LiveTable.Cast(card);
        });
        var cast = card.Zone != ZoneType.Hand;
        foreach (var o in others)
            if (cast) t.In(t.Alice, ZoneType.Battlefield, o).Should().Match<ICard>(c => !((Permanent)c).IsTapped, $"only {source} was named to pay");
        return (cast, Perm(src).IsTapped, t);
    }

    /// <summary>After a creature died this turn, the Vault's ability makes
    /// Alice's creature connive 1: draw a card, discard a card, and a +1/+1
    /// counter for a nonland card discarded.</summary>
    [Fact]
    [Validates("Spymaster's Vault", 3)]
    public async Task SpymastersVault_ConnivesForEachCreatureThatDiedThisTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Spymaster's Vault", "Swamp", "Mountain", "Grizzly Bears"],
                Library: ["Memnite", "Memnite"], Wastes: 0),
            new Seat(Battlefield: ["Savannah Lions"]));
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Spymaster's Vault");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lions = t.In(t.Bob, ZoneType.Battlefield, "Savannah Lions");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(lions.InstanceId);
        t.PreferTargets.Add(bears.InstanceId);
        var cast = false;
        var activated = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(bolt); }
            if (activated || lions.Zone != ZoneType.Graveyard) return null;
            var r = p.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == vault.InstanceId && a.Kind == "Activated");
            if (r is null) return null;
            activated = true;
            return new ActivateAbilityCommand(vault.InstanceId, r.AbilityId);
        });

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue("{B}, {T}: is offered with a Swamp untapped");
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Memnite").Should().Be(1, "it drew one and discarded one (X = 1)");
        bears.Power.Should().Be(3, "a nonland card was discarded: one +1/+1 counter");
        bears.Toughness.Should().Be(3);
    }

    [Fact]
    [Validates("Spymaster's Vault", 3)]
    public async Task SpymastersVault_WithNoCreatureDeadThisTurn_ConnivesZero()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Spymaster's Vault", "Swamp", "Grizzly Bears"], Library: ["Memnite", "Memnite"], Wastes: 0),
            new Seat());
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Spymaster's Vault");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var handBefore = t.Alice.Zones.Hand.Count;

        (await Activate(t, vault)).Should().BeTrue();

        t.Alice.Zones.Hand.Count.Should().Be(handBefore, "X = 0: no card drawn or discarded");
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty();
        bears.Power.Should().Be(2);
    }

    // ------------------------------------------------------------------
    // Wastewood Verge lines 0-2
    // ------------------------------------------------------------------

    [Fact]
    [Validates("Wastewood Verge", 0)]
    [Validates("Wastewood Verge", 1)]
    public async Task WastewoodVerge_TapsForGreen()
    {
        var r = await PlayThenCast("Wastewood Verge", "Llanowar Elves");
        IsALandWithNoManaCost(r.Land);
        r.EnteredTapped.Should().BeFalse();
        r.CastOffered.Should().BeTrue();
    }

    /// <summary>"{T}: Add {B}. Activate only if you control a Swamp or a
    /// Forest." The Verge is named as the source of Duress's {B}: it pays only
    /// when Alice controls a Swamp or a Forest (a Forest, which cannot make
    /// {B} itself; or a Swamp, left untapped).</summary>
    [Theory]
    [Validates("Wastewood Verge", 2)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "Plains" }, false)]
    [InlineData(new[] { "Forest" }, true)]
    [InlineData(new[] { "Swamp" }, true)]
    public async Task WastewoodVerge_TapsForBlack_OnlyWithASwampOrAForest(string[] others, bool pays)
    {
        var r = await CastNamingTheSource("Wastewood Verge", "Duress", others);
        r.Cast.Should().Be(pays);
        r.SourceTapped.Should().Be(pays);
    }

    // ------------------------------------------------------------------
    // Barbarian Ring lines 0-2
    // ------------------------------------------------------------------

    [Fact]
    [Validates("Barbarian Ring", 0)]
    [Validates("Barbarian Ring", 1)]
    public async Task BarbarianRing_TapsForRed_AndDealsOneDamageToAlice()
    {
        var r = await PlayThenCast("Barbarian Ring", "Lightning Bolt");
        IsALandWithNoManaCost(r.Land);
        r.CastOffered.Should().BeTrue();
        r.T.Alice.LifeTotal.Should().Be(19, "the land deals 1 damage to her");
        r.T.Bob.LifeTotal.Should().Be(17);
    }

    [Theory]
    [Validates("Barbarian Ring", 2)]
    [InlineData(7, true)]
    [InlineData(6, false)]
    public async Task BarbarianRing_Threshold_SacrificesForTwoDamage_OnlyWithSevenCardsInTheGraveyard(int graveyard, bool offered)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Barbarian Ring", "Mountain"], Graveyard: Enumerable.Repeat("Wastes", graveyard).ToArray()),
            new Seat());
        var ring = t.In(t.Alice, ZoneType.Battlefield, "Barbarian Ring");

        (await Activate(t, ring)).Should().Be(offered);

        if (offered)
        {
            ring.Zone.Should().Be(ZoneType.Graveyard, "it sacrifices itself");
            t.Bob.LifeTotal.Should().Be(18, "it deals 2 damage");
        }
        else
        {
            ring.Zone.Should().Be(ZoneType.Battlefield);
            t.Bob.LifeTotal.Should().Be(20);
        }
    }

    // ------------------------------------------------------------------
    // Sunbaked Canyon lines 0 and 2 (line 1, the life-cost mana ability, is #4023's)
    // ------------------------------------------------------------------

    [Fact]
    [Validates("Sunbaked Canyon", 0)]
    [Validates("Sunbaked Canyon", 2)]
    public async Task SunbakedCanyon_SacrificesToDrawACard()
    {
        var r = await PlayThenCast("Sunbaked Canyon");
        IsALandWithNoManaCost(r.Land);
        r.EnteredTapped.Should().BeFalse();

        var t = LiveTable.Create(new Seat(Battlefield: ["Sunbaked Canyon", "Wastes"]), new Seat());
        var canyon = t.In(t.Alice, ZoneType.Battlefield, "Sunbaked Canyon");
        var hand = t.Alice.Zones.Hand.Count;

        (await Activate(t, canyon)).Should().BeTrue("{1}, {T}, sacrifice is offered with a Wastes for {1}");

        canyon.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.Count.Should().Be(hand + 1, "Alice draws a card");
    }

    /// <summary>"{T}, Pay 1 life: Add {R} or {W}." — the life is paid once
    /// per activation (how a life cost is paid is #4023's; this proves the line
    /// works in a real game today).</summary>
    [Theory]
    [Validates("Sunbaked Canyon", 1)]
    [InlineData("Lightning Bolt")]
    [InlineData("Savannah Lions")]
    public async Task SunbakedCanyon_PaysOneLife_ForRedOrWhite(string spell)
    {
        var r = await CastNamingTheSource("Sunbaked Canyon", spell, []);
        r.Cast.Should().BeTrue();
        r.SourceTapped.Should().BeTrue();
        r.T.Alice.LifeTotal.Should().Be(19, "it costs 1 life");
    }

    [Fact]
    [Validates("Sunbaked Canyon", 1)]
    public async Task SunbakedCanyon_DoesNotMakeGreen()
    {
        var r = await CastNamingTheSource("Sunbaked Canyon", "Llanowar Elves", []);
        r.Cast.Should().BeFalse();
        r.T.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    [Validates("Sunbaked Canyon", 2)]
    public async Task SunbakedCanyon_WithNoOtherMana_CannotDraw()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Sunbaked Canyon"]), new Seat());
        var canyon = t.In(t.Alice, ZoneType.Battlefield, "Sunbaked Canyon");
        (await Activate(t, canyon)).Should().BeFalse("the {1} cannot come from the Canyon, which taps as part of the cost");
        canyon.Zone.Should().Be(ZoneType.Battlefield);
    }
}
