using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4946 — CR 601.3 / 305.1: an effect that lets a player play or cast a card
/// from the top of their library or from a graveyard puts that play on the
/// priority prompt, exactly while it holds, and the listed action is accepted
/// with its cost and its limits.
/// </summary>
public partial class CastOptionsInAGameTests
{
    /// <summary>Alice's table: <paramref name="cards"/> where they say, with
    /// those islands; Bob has nothing.</summary>
    private static Table Alone(int islands, params (string, ZoneType)[] cards) =>
        Build(cards, Enumerable.Repeat(CardSubtype.Island, islands).ToArray(), Nothing, NoLands);

    /// <summary>At the mulligan (after the shuffle, before any priority) puts
    /// <paramref name="card"/>, waiting in exile, on top of its owner's
    /// library. The first player draws nothing on turn 1 (CR 103.8a).</summary>
    private static Func<PromptDto, Player, GameCommand?> OnTop(Table t, ICard card) => (p, me) =>
    {
        if (p.ExpectedKinds.Contains(nameof(MulliganCommand)) && card.Zone == ZoneType.Exile)
        {
            var owner = card.Owner!;
            owner.Zones.Exile.RemoveCard(card);
            owner.Zones.Library.InsertCardAt(0, card);
        }
        return null;
    };

    private static bool OfferedLand(IEnumerable<PromptDto> prompts, ICard land) =>
        prompts.Any(p => p.LegalActions?.PlayableLandIds.Contains(land.InstanceId) == true);

    private static IReadOnlyList<CastOptionDto> OptionsFor(IEnumerable<PromptDto> prompts, ICard card) =>
        prompts.SelectMany(p => p.LegalActions?.CastOptions ?? [])
            .Where(o => o.CardInstanceId == card.InstanceId)
            .DistinctBy(o => o.Id).ToList();

    /// <summary>Plays <paramref name="land"/> once, as soon as it is listed.</summary>
    private static Func<PromptDto, Player, GameCommand?> PlayOnce(Table t, ICard land)
    {
        var done = false;
        return (p, me) =>
        {
            if (done || !ReferenceEquals(me, t.Alice)
                || p.LegalActions?.PlayableLandIds.Contains(land.InstanceId) != true) return null;
            done = true;
            return new PlayLandCommand(land.InstanceId);
        };
    }

    /// <summary>Takes <paramref name="source"/> off the battlefield at the
    /// mulligan, so the permission it gave is over before any priority.</summary>
    private static void Remove(Table t, string source) =>
        t.Facade.Place(t.Alice, t.Find(t.Alice, source), ZoneType.Hand);

    // ── Lands from the graveyard ─────────────────────────────────────────

    [Theory]
    [InlineData("Crucible of Worlds")]
    [InlineData("Ramunap Excavator")]
    public async Task ALandInTheGraveyard_IsOfferedAndPlayed_AndUsesTheLandPlay(string source)
    {
        var t = Alone(0, (source, ZoneType.Battlefield), ("Swamp", ZoneType.Graveyard), ("Mountain", ZoneType.Graveyard));
        var swamp = t.Find(t.Alice, "Swamp");
        var mountain = t.Find(t.Alice, "Mountain");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, PlayOnce(t, swamp));

        swamp.Zone.Should().Be(ZoneType.Battlefield);
        mountain.Zone.Should().Be(ZoneType.Graveyard);
        prompts.SkipWhile(p => p.LegalActions?.PlayableLandIds.Contains(mountain.InstanceId) != true).Skip(1)
            .Should().NotContain(p => p.LegalActions != null && p.LegalActions.PlayableLandIds.Contains(mountain.InstanceId),
                "the turn's land play is used (CR 305.2)");
    }

    [Theory]
    [InlineData("Crucible of Worlds")]
    [InlineData("Ramunap Excavator")]
    public async Task ALandInTheGraveyard_OnceItsSourceHasLeft_IsNotOffered_AndIsRefused(string source)
    {
        var t = Alone(0, (source, ZoneType.Battlefield), ("Forest", ZoneType.Hand), ("Swamp", ZoneType.Graveyard));
        var swamp = t.Find(t.Alice, "Swamp");
        Remove(t, source);

        var (refusal, prompt) = await SubmitOnce(t, () => new PlayLandCommand(swamp.InstanceId), MainPhase);

        prompt.LegalActions!.PlayableLandIds.Should().NotContain(swamp.InstanceId);
        refusal.Should().NotBeNull();
        swamp.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task CrucibleOfWorlds_OffersNoLandOfTheOpponentsGraveyard()
    {
        var t = Build(new[] { ("Crucible of Worlds", ZoneType.Battlefield) }, NoLands,
            new[] { ("Swamp", ZoneType.Graveyard) }, NoLands);
        var swamp = t.Find(t.Bob, "Swamp");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 2, (_, _) => null);

        OfferedLand(prompts, swamp).Should().BeFalse("the lands are from your graveyard");
    }

    // A bot seat chooses among OfferedPriorityActions: a land the person's
    // prompt lists from the graveyard or the top of the library is in it too.
    [Theory]
    [InlineData("Crucible of Worlds", ZoneType.Graveyard)]
    [InlineData("Courser of Kruphix", ZoneType.Exile)]
    public async Task ALandPermittedOutsideTheHand_IsInTheBotsOffer(string source, ZoneType landZone)
    {
        var t = Alone(0, (source, ZoneType.Battlefield), ("Swamp", landZone));
        var swamp = t.Find(t.Alice, "Swamp");
        var botLands = new HashSet<Guid>();
        var agent = t.Facade.AliceAgent();

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (ReferenceEquals(me, t.Alice) && agent.PendingPriorityContext is { } ctx)
            {
                foreach (var land in OfferedPriorityActions.For(ctx).OfType<Majik.Core.Players.Agents.PriorityAction.PlayLand>())
                    botLands.Add(land.Land.InstanceId);
            }
            return null;
        }, landZone == ZoneType.Exile ? OnTop(t, swamp) : null);

        OfferedLand(prompts, swamp).Should().BeTrue();
        botLands.Should().Contain(swamp.InstanceId, "every land the prompt lists is one the bot can choose");
    }

    // ── The top of the library ───────────────────────────────────────────

    [Theory]
    [InlineData("Courser of Kruphix")]
    [InlineData("Oracle of Mul Daya")]
    [InlineData("Augur of Autumn")]
    [InlineData("Bolas's Citadel")]
    public async Task ALandOnTopOfTheLibrary_IsOfferedAndPlayed(string source)
    {
        var t = Alone(0, (source, ZoneType.Battlefield), ("Swamp", ZoneType.Exile));
        var swamp = t.Find(t.Alice, "Swamp");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, PlayOnce(t, swamp), OnTop(t, swamp));

        OfferedLand(prompts, swamp).Should().BeTrue();
        swamp.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task MysticForge_AnArtifactOnTopIsOfferedAndCastForItsManaCost()
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, stone, "normal"), OnTop(t, stone));

        var option = OptionsFor(prompts, stone).Should().ContainSingle().Subject;
        option.Zone.Should().Be("Library");
        option.ManaCost.Should().Be("{2}");
        stone.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped, "{2} was paid");
    }

    [Theory]
    [InlineData("Lightning Bolt")] // neither artifact nor colorless
    [InlineData("Swamp")]          // Mystic Forge plays no lands
    public async Task MysticForge_OffersNothingItDoesNotCover(string name)
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), (name, ZoneType.Exile));
        var card = t.Find(t.Alice, name);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null, OnTop(t, card));

        OptionsFor(prompts, card).Should().BeEmpty();
        OfferedLand(prompts, card).Should().BeFalse();
    }

    [Fact]
    public async Task MysticForge_ACardBelowTheTop_IsNotOffered()
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), ("Mind Stone", ZoneType.Exile), ("Ornithopter", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");
        var thopter = t.Find(t.Alice, "Ornithopter");
        var underneath = OnTop(t, stone);
        var above = OnTop(t, thopter);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null, (p, me) => underneath(p, me) ?? above(p, me));

        OptionsFor(prompts, thopter).Should().NotBeEmpty();
        OptionsFor(prompts, stone).Should().BeEmpty("only the top card is covered (CR 401.5)");
    }

    [Fact]
    public async Task MysticForge_OnceItHasLeft_TheTopCardIsRefused()
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), ("Forest", ZoneType.Hand), ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");
        var onTop = OnTop(t, stone);
        Remove(t, "Mystic Forge");
        Exception? refusal = null;
        var sent = false;

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (sent || !ReferenceEquals(me, t.Alice) || !MainPhase(p)) return null;
            sent = true;
            var submit = t.Facade.SubmitAsync(
                new CastSpellCommand(stone.InstanceId, Array.Empty<Guid>(), null, null) { PlayerId = t.Alice.Id });
            if (submit.IsFaulted) refusal = submit.Exception!.InnerException;
            return null;
        }, onTop);

        OptionsFor(prompts, stone).Should().BeEmpty();
        refusal.Should().NotBeNull();
        stone.Zone.Should().Be(ZoneType.Library);
    }

    /// <summary>CR 307.1 — the permission changes where, not when.</summary>
    [Fact]
    public async Task MysticForge_AnArtifactIsOfferedOnlyWithSorceryTiming()
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null, OnTop(t, stone));

        var offering = prompts.Where(p => p.LegalActions?.CastableCardIds.Contains(stone.InstanceId) == true).ToList();
        offering.Should().NotBeEmpty();
        offering.Should().OnlyContain(p => p.PlayerId == t.Alice.Id);
        offering.Count.Should().BeLessThan(prompts.Count(p => p.PlayerId == t.Alice.Id && p.LegalActions != null),
            "Alice also has priority in upkeep and combat");
    }

    /// <summary>CR 601.3 — a restriction on the zone beats the permission.</summary>
    [Fact]
    public async Task GrafdiggersCage_StopsTheCastFromTheTop()
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), ("Grafdigger's Cage", ZoneType.Battlefield),
            ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null, OnTop(t, stone));

        OptionsFor(prompts, stone).Should().BeEmpty();
    }

    /// <summary>CR 118.9 — Citadel's life replaces the mana cost.</summary>
    [Fact]
    public async Task BolassCitadel_ASpellOnTopIsCastByPayingLifeEqualToItsManaValue()
    {
        var t = Alone(0, ("Bolas's Citadel", ZoneType.Battlefield), ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, stone, "library-life"), OnTop(t, stone));

        var option = OptionsFor(prompts, stone).Should().ContainSingle().Subject;
        option.ManaCost.Should().Be("{0}");
        stone.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(18);
    }

    /// <summary>Citadel's permission is not one to cast for the mana cost, so
    /// a command that names no option is refused.</summary>
    [Fact]
    public async Task BolassCitadel_ACastThatNamesNoWay_IsRefused()
    {
        var t = Alone(2, ("Bolas's Citadel", ZoneType.Battlefield), ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");
        Exception? refusal = null;
        var sent = false;

        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (sent || !ReferenceEquals(me, t.Alice) || !MainPhase(p)) return null;
            sent = true;
            var submit = t.Facade.SubmitAsync(
                new CastSpellCommand(stone.InstanceId, Array.Empty<Guid>(), null, null) { PlayerId = t.Alice.Id });
            if (submit.IsFaulted) refusal = submit.Exception!.InnerException;
            return null;
        }, OnTop(t, stone));

        refusal.Should().NotBeNull();
        stone.Zone.Should().Be(ZoneType.Library);
    }

    /// <summary>Two permissions cover one card: the player chooses which to
    /// use (CR 601.2b).</summary>
    [Fact]
    public async Task MysticForgeAndBolassCitadel_OfferBothWays()
    {
        var t = Alone(2, ("Mystic Forge", ZoneType.Battlefield), ("Bolas's Citadel", ZoneType.Battlefield),
            ("Mind Stone", ZoneType.Exile));
        var stone = t.Find(t.Alice, "Mind Stone");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, stone, "normal"), OnTop(t, stone));

        OptionsFor(prompts, stone).Select(o => o.Id).Should().BeEquivalentTo("normal", "library-life");
        stone.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(20, "the mana way was chosen");
    }

    /// <summary>Augur of Autumn's coven: the permission holds only while the
    /// condition does.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AugurOfAutumn_CreaturesAreCastFromTheTop_OnlyWithCoven(bool coven)
    {
        // Augur is 2/3; Memnite 1/1 and Hill Giant 3/3 make three powers.
        var t = Alone(0, ("Augur of Autumn", ZoneType.Battlefield), ("Memnite", ZoneType.Battlefield),
            (coven ? "Hill Giant" : "Ornithopter", ZoneType.Battlefield), ("Phyrexian Walker", ZoneType.Exile));
        var walker = t.Find(t.Alice, "Phyrexian Walker");
        if (!coven) t.Facade.Place(t.Alice, t.Find(t.Alice, "Memnite"), ZoneType.Hand);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null, OnTop(t, walker));

        OptionsFor(prompts, walker).Count.Should().Be(coven ? 1 : 0);
    }

    // ── Casting from the graveyard ───────────────────────────────────────

    [Fact]
    public async Task Emry_TheChosenArtifactIsCastFromTheGraveyard_OnlyThisTurn()
    {
        var t = Alone(4, ("Emry, Lurker of the Loch", ZoneType.Battlefield), ("Mind Stone", ZoneType.Graveyard));
        var emry = t.Find(t.Alice, "Emry, Lurker of the Loch");
        var stone = t.Find(t.Alice, "Mind Stone");
        var ability = emry.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        var activated = false;
        var turns = new List<int>();

        await Play(t, firstSlot: 0, maxTurns: 3, (p, me) =>
        {
            if (!ReferenceEquals(me, t.Alice)) return null;
            if (p.LegalActions?.CastableCardIds.Contains(stone.InstanceId) == true) turns.Add(t.Facade.GetStateFor(t.Alice.Id)!.TurnNumber);
            if (activated || p.LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == ability.Id) != true) return null;
            activated = true;
            return new ActivateAbilityCommand(emry.InstanceId, ability.Id);
        });

        activated.Should().BeTrue();
        turns.Should().NotBeEmpty("the card is offered once Emry's ability resolves");
        turns.Distinct().Should().ContainSingle("\"You may cast that card this turn\"");
    }

    [Fact]
    public async Task Emry_TheChosenArtifactIsCast()
    {
        var t = Alone(2, ("Emry, Lurker of the Loch", ZoneType.Battlefield), ("Mind Stone", ZoneType.Graveyard));
        var emry = t.Find(t.Alice, "Emry, Lurker of the Loch");
        var stone = t.Find(t.Alice, "Mind Stone");
        var ability = emry.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        var activated = false;
        var cast = CastOnce(t, stone, "graveyard");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (!ReferenceEquals(me, t.Alice)) return null;
            if (!activated && p.LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == ability.Id) == true)
            {
                activated = true;
                return new ActivateAbilityCommand(emry.InstanceId, ability.Id);
            }
            return cast(p, me);
        });

        var option = OptionsFor(prompts, stone).Should().ContainSingle().Subject;
        option.Zone.Should().Be("Graveyard");
        option.Kind.Should().Be("FromGraveyard");
        stone.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task FestivalOfEmbers_AnInstantIsCastFromTheGraveyard_ForItsCostAndOneLife()
    {
        var t = Build(new[] { ("Festival of Embers", ZoneType.Battlefield), ("Lightning Bolt", ZoneType.Graveyard) },
            new[] { CardSubtype.Mountain }, Nothing, NoLands);
        var bolt = t.Find(t.Alice, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 2, CastOnce(t, bolt, "graveyard-life1"));

        OptionsFor(prompts, bolt).Should().ContainSingle().Which.ManaCost.Should().Be("{R}");
        t.Bob.LifeTotal.Should().Be(17);
        t.Alice.LifeTotal.Should().Be(19);
        bolt.Zone.Should().Be(ZoneType.Exile, "the Festival exiles it instead of the graveyard");
    }

    /// <summary>CR 601.2b / 118.9d — an optional additional cost is still
    /// announced for a cast a permission grants.</summary>
    [Fact]
    public async Task FestivalOfEmbers_ASpellFromTheGraveyardMayBeKicked()
    {
        var t = Build(new[] { ("Festival of Embers", ZoneType.Battlefield), ("Orim's Chant", ZoneType.Graveyard) },
            new[] { CardSubtype.Plains, CardSubtype.Plains }, Nothing, NoLands);
        var chant = t.Find(t.Alice, "Orim's Chant");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, chant, "graveyard-life1-kicked"));

        OptionsFor(prompts, chant).Select(o => o.Id).Should().Contain(["graveyard-life1", "graveyard-life1-kicked"]);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped, "{W} plus the kicker {W}");
        t.Alice.LifeTotal.Should().Be(19);
        chant.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task FestivalOfEmbers_OffersNothingOnTheOpponentsTurn()
    {
        var t = Build(new[] { ("Festival of Embers", ZoneType.Battlefield), ("Lightning Bolt", ZoneType.Graveyard) },
            new[] { CardSubtype.Mountain }, Nothing, NoLands);
        var bolt = t.Find(t.Alice, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1, (_, _) => null);

        prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.LegalActions != null);
        OptionsFor(prompts, bolt).Should().BeEmpty("\"During your turn\"");
    }

    /// <summary>Lurrus is refused as a card (#4796); its permission is the
    /// engine's all the same, with the once-a-turn limit.</summary>
    [Fact]
    public async Task Lurrus_OnePermanentSpellEachTurnIsCastFromTheGraveyard()
    {
        var t = Alone(0, ("Lurrus of the Dream-Den", ZoneType.Battlefield),
            ("Memnite", ZoneType.Graveyard), ("Ornithopter", ZoneType.Graveyard));
        var memnite = t.Find(t.Alice, "Memnite");
        var thopter = t.Find(t.Alice, "Ornithopter");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, memnite, "graveyard-once"));

        memnite.Zone.Should().Be(ZoneType.Battlefield);
        thopter.Zone.Should().Be(ZoneType.Graveyard);
        var last = prompts.Last(p => p.PlayerId == t.Alice.Id && p.LegalActions != null);
        last.LegalActions!.CastableCardIds.Should().NotContain(thopter.InstanceId, "one each turn");
        prompts.Should().Contain(p => p.LegalActions != null && p.LegalActions.CastableCardIds.Contains(thopter.InstanceId));
    }

    [Fact]
    public async Task Lurrus_TheUseComesBackOnYourNextTurn()
    {
        var t = Alone(0, ("Lurrus of the Dream-Den", ZoneType.Battlefield),
            ("Memnite", ZoneType.Graveyard), ("Ornithopter", ZoneType.Graveyard));
        var memnite = t.Find(t.Alice, "Memnite");
        var thopter = t.Find(t.Alice, "Ornithopter");
        var first = CastOnce(t, memnite, "graveyard-once");
        var second = CastOnce(t, thopter, "graveyard-once");

        await Play(t, firstSlot: 0, maxTurns: 3, (p, me) => first(p, me) ?? second(p, me));

        memnite.Zone.Should().Be(ZoneType.Battlefield);
        thopter.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>CR 601.2e / 202.3e — the permission's mana value limit judges
    /// the spell with the X announced for it: Walking Ballista is {X}{X}.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task Lurrus_AnXSpellIsCastOnlyWithAnXWithinTheLimit(int x, bool allowed)
    {
        var t = Alone(4, ("Lurrus of the Dream-Den", ZoneType.Battlefield), ("Walking Ballista", ZoneType.Graveyard));
        var ballista = t.Find(t.Alice, "Walking Ballista");

        await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, ballista, "graveyard-once"),
            (p, me) => p.ExpectedKinds.Contains(nameof(ChooseXCommand)) ? new ChooseXCommand(x) : null);

        ballista.Zone.Should().Be(allowed ? ZoneType.Battlefield : ZoneType.Graveyard);
        if (!allowed) t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "nothing was paid");
    }

    /// <summary>CR 118.6 — a card with no mana cost has nothing to pay.</summary>
    [Fact]
    public async Task AGraveyardPermission_OffersNoCardWithoutAManaCost()
    {
        var t = Alone(1, ("Ancestral Vision", ZoneType.Graveyard));
        var vision = (Card)t.Find(t.Alice, "Ancestral Vision");
        vision.GrantRuntimeGraveyardCast(vision.ManaCostValue);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        OptionsFor(prompts, vision).Should().BeEmpty();
    }

    // ── "This turn, you may play that card" ──────────────────────────────

    /// <summary>The permission about one card (Emry; Yawgmoth's Will, which
    /// has no spell definition yet): a land is played, a spell cast, until end
    /// of turn (CR 305.1, 514.2).</summary>
    [Fact]
    public async Task ThisTurnCardsFromTheGraveyard_ALandIsPlayedAndASpellCast_ThenItEnds()
    {
        var t = Build(
            new[] { ("Swamp", ZoneType.Graveyard), ("Lightning Bolt", ZoneType.Graveyard), ("Ornithopter", ZoneType.Graveyard) },
            new[] { CardSubtype.Mountain }, Nothing, NoLands);
        var swamp = (Card)t.Find(t.Alice, "Swamp");
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt");
        var thopter = (Card)t.Find(t.Alice, "Ornithopter");
        var granted = false;
        var cast = CastOnce(t, bolt, "graveyard");
        var land = PlayOnce(t, swamp);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 3, (p, me) =>
        {
            if (!ReferenceEquals(me, t.Alice)) return null;
            if (!granted && MainPhase(p))
            {
                granted = true;
                foreach (var card in new[] { swamp, bolt, thopter })
                {
                    Majik.Core.Rules.ZonePlayPermissions.CardFromGraveyardUntilEndOfTurn(card, t.Alice, t.Facade.EventBus);
                }
                return null;
            }
            return land(p, me) ?? cast(p, me);
        });

        swamp.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(17);
        prompts.Last(p => p.PlayerId == t.Alice.Id && p.LegalActions != null)
            .LegalActions!.CastableCardIds.Should().NotContain(thopter.InstanceId, "the permission was for that turn");
        thopter.MayPlayFromGraveyard.Should().BeFalse();
        thopter.RuntimeGraveyardCastCost.Should().BeNull();
    }

    // ── A graveyard the player does not own ──────────────────────────────

    /// <summary>"You may cast that card" names a player: a card in the
    /// opponent's graveyard (Tinybones) is offered to that player only.</summary>
    [Fact]
    public async Task ACardInTheOpponentsGraveyard_WithPermissionToCastIt_IsOfferedAndCast()
    {
        var t = Build(Nothing, new[] { CardSubtype.Island, CardSubtype.Island },
            new[] { ("Mind Stone", ZoneType.Graveyard) }, NoLands);
        var stone = (Card)t.Find(t.Bob, "Mind Stone");
        stone.GrantRuntimeGraveyardNonOwnerCast(t.Alice, Majik.Core.ValueObjects.ManaCost.Parse("2"), anyTypeMana: true);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, stone, "graveyard-granted"));

        prompts.Where(p => p.PlayerId == t.Bob.Id).SelectMany(p => p.LegalActions?.CastOptions ?? [])
            .Should().BeEmpty("the permission is Alice's");
        stone.Zone.Should().Be(ZoneType.Battlefield);
        stone.Controller.Should().BeSameAs(t.Alice);
    }
}
