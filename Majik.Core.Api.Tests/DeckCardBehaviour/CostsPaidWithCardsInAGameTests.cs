using Majik.Core.Game.Offering;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4860 — delve (CR 702.66), improvise (CR 702.126), convoke (CR 702.51) and
/// escape (CR 702.138) offered to a player: real games through the facade,
/// every action a wire command. The player chooses which cards to exile or
/// permanents to tap before the mana prompt, which then asks for the rest
/// (#3858); nothing is exiled or tapped until the costs are paid (CR 601.2h),
/// so a cancel takes it all back (CR 732.1).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CostsPaidWithCardsInAGameTests
{
    private static bool IsPartPayment(PromptDto p, string keyword) =>
        p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label?.StartsWith(keyword + ":", StringComparison.Ordinal) == true;

    private static bool IsEscapeExile(PromptDto p) =>
        p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label?.Contains("Escape", StringComparison.Ordinal) == true;

    private static List<(Guid Id, string Name)> Options(PromptDto p) =>
        p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
        ?? (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => (c.InstanceId, c.Name)).ToList();

    /// <summary>Answers the prompt <paramref name="when"/> matches with the
    /// given cards, in that order.</summary>
    private static Func<PromptDto, GameCommand?> Choose(Func<PromptDto, bool> when, params ICard[] cards) =>
        p => when(p) ? new ChoiceCommand(p.ChoiceView!.Kind, cards.Select(c => c.InstanceId).ToList()) : null;

    private static PromptDto Single(LiveTable t, Func<PromptDto, bool> when) =>
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Where(when).Should().ContainSingle().Subject;

    private static ManaPaymentViewDto ManaPrompt(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Select(p => p.ManaPayment).OfType<ManaPaymentViewDto>().Should().ContainSingle().Subject;
    }

    private static bool Offered(LiveTable t, ICard card)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.LegalActions is not null)
                .Any(p => p.LegalActions!.CastableCardIds.Contains(card.InstanceId)
                    || p.LegalActions!.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) == true);
    }

    // ── Delve ───────────────────────────────────────────────────────────

    /// <summary>Tasigur, the Golden Fang: "Delve (Each card you exile from your
    /// graveyard while casting this spell pays for {1}.)" With two Swamps the
    /// player exiles the four cards they name; the fifth stays.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Tasigur, the Golden Fang", 1)]
    public async Task Tasigur_Delve_ExilesTheCardsThePlayerChoseAndManaPaysTheRest()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Tasigur, the Golden Fang" },
                Battlefield: new[] { "Swamp", "Swamp" },
                Graveyard: new[] { "Opt", "Grizzly Bears", "Shock", "Craw Wurm", "Llanowar Elves" }),
            new Seat());
        var tasigur = t.In(t.Alice, ZoneType.Hand, "Tasigur, the Golden Fang");
        ICard Gy(string name) => t.In(t.Alice, ZoneType.Graveyard, name);
        var kept = Gy("Grizzly Bears");
        var exiled = new[] { Gy("Opt"), Gy("Shock"), Gy("Craw Wurm"), Gy("Llanowar Elves") };
        t.ChoiceAnswer = Choose(p => IsPartPayment(p, "Delve"), exiled);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tasigur)));

        t.Problems.Should().BeEmpty();
        Offered(t, tasigur).Should().BeTrue("two Swamps and five graveyard cards pay {5}{B}");
        var prompt = Single(t, p => IsPartPayment(p, "Delve"));
        Options(prompt).Select(o => o.Id).Should().BeEquivalentTo(
            exiled.Append(kept).Select(c => c.InstanceId), "every graveyard card can pay for {1} of {5}{B}");
        prompt.ChoiceView!.Min.Should().Be(0, "delving is optional");
        prompt.ChoiceView.Max.Should().Be(5);
        prompt.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "nothing is paid yet (CR 732.1)");
        ManaPrompt(t).RemainingCost.Should().Be("{1}{B}", "four exiled cards pay for {4}");

        tasigur.Zone.Should().Be(ZoneType.Battlefield);
        exiled.Should().OnlyContain(c => c.Zone == ZoneType.Exile);
        kept.Zone.Should().Be(ZoneType.Graveyard, "the player did not choose it");
        var creature = (Creature)tasigur;
        creature.HasEffectiveSupertype(CardSupertype.Legendary).Should().BeTrue();
        (creature.Power, creature.Toughness).Should().Be((4, 5));
        ((Card)tasigur).ManaCostValue.TotalValue.Should().Be(6, "delve does not change the mana value (CR 702.66b)");
    }

    /// <summary>Delve with an empty graveyard: nothing is asked, and the spell
    /// is not offered until the mana alone pays for it.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(6, true)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Tasigur, the Golden Fang", 1)]
    public async Task Tasigur_EmptyGraveyard_NoDelvePromptAndFullManaOnly(int swamps, bool castable)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Tasigur, the Golden Fang" }, Battlefield: Enumerable.Repeat("Swamp", swamps).ToArray()),
            new Seat());
        var tasigur = t.In(t.Alice, ZoneType.Hand, "Tasigur, the Golden Fang");

        await t.RunAsync(t.InMain(() => castable ? LiveTable.Cast(tasigur) : (GameCommand?)null));

        t.Problems.Should().BeEmpty();
        Offered(t, tasigur).Should().Be(castable);
        t.Prompts.Should().NotContain(p => IsPartPayment(p, "Delve"), "there is nothing to exile");
        tasigur.Zone.Should().Be(castable ? ZoneType.Battlefield : ZoneType.Hand);
    }

    /// <summary>The player may delve nothing and pay the whole cost with mana.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Tasigur, the Golden Fang", 1)]
    public async Task Tasigur_ChoosingNoCards_PaysTheWholeCostWithMana()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Tasigur, the Golden Fang" },
                Battlefield: Enumerable.Repeat("Swamp", 6).ToArray(),
                Graveyard: new[] { "Opt", "Shock" }),
            new Seat());
        var tasigur = t.In(t.Alice, ZoneType.Hand, "Tasigur, the Golden Fang");
        t.ChoiceAnswer = Choose(p => IsPartPayment(p, "Delve"));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tasigur)));

        t.Problems.Should().BeEmpty();
        Single(t, p => IsPartPayment(p, "Delve"));
        ManaPrompt(t).RemainingCost.Should().Be("{5}{B}");
        tasigur.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo("Opt", "Shock");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Swamp").Should().OnlyContain(p => p.IsTapped);
    }

    /// <summary>CR 732.1 — cancelling at the delve prompt, or at the mana
    /// prompt after choosing, exiles nothing and taps nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tasigur_CancelledCast_ExilesNothing(bool atTheDelvePrompt)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Tasigur, the Golden Fang" },
                Battlefield: new[] { "Swamp", "Swamp" },
                Graveyard: new[] { "Opt", "Grizzly Bears", "Shock", "Craw Wurm" }),
            new Seat());
        var tasigur = t.In(t.Alice, ZoneType.Hand, "Tasigur, the Golden Fang");
        t.ChoiceTake = 4;
        t.CancelAt = p => atTheDelvePrompt ? IsPartPayment(p, "Delve") : p.ManaPayment is not null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tasigur)));

        t.Problems.Should().BeEmpty();
        Single(t, p => IsPartPayment(p, "Delve"));
        tasigur.Zone.Should().Be(ZoneType.Hand);
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(4);
        t.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(p => !p.IsTapped);
    }

    /// <summary>Tasigur: "{2}{G/U}{G/U}: Mill two cards, then return a nonland
    /// card of an opponent's choice from your graveyard to your hand."</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Tasigur, the Golden Fang", 2)]
    public async Task Tasigur_Ability_MillsTwoThenAnOpponentChoosesTheCardReturned()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Tasigur, the Golden Fang", "Island", "Island", "Island", "Island" },
                Graveyard: new[] { "Opt", "Shock", "Forest" }),
            new Seat());
        var tasigur = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Tasigur, the Golden Fang");
        var shock = t.In(t.Alice, ZoneType.Graveyard, "Shock");
        var forest = t.In(t.Alice, ZoneType.Graveyard, "Forest");
        var library = t.Alice.Zones.Library.GetCards().Count();
        t.ChoiceAnswer = Choose(p => p.PlayerId == t.Bob.Id, shock);

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(tasigur.InstanceId,
            tasigur.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single().Id)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Library.GetCards().Should().HaveCount(library - 2, "mill two cards");
        var choice = t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChoiceCommand)))
            .Should().ContainSingle().Subject;
        choice.PlayerId.Should().Be(t.Bob.Id, "an opponent chooses the card");
        Options(choice).Select(o => o.Id).Should().Contain(shock.InstanceId)
            .And.NotContain(forest.InstanceId, "a nonland card");
        shock.Zone.Should().Be(ZoneType.Hand);
        t.In(t.Alice, ZoneType.Graveyard, "Opt").Zone.Should().Be(ZoneType.Graveyard, "Bob chose Shock, not the first card");
    }

    // ── Improvise ───────────────────────────────────────────────────────

    /// <summary>Kappa Cannoneer: "Improvise (Your artifacts can help cast this
    /// spell. Each artifact you tap after you're done activating mana abilities
    /// pays for {1}.)" and "Whenever this creature or another artifact you
    /// control enters, put a +1/+1 counter on this creature. It can't be
    /// blocked this turn."</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Kappa Cannoneer", 1)]
    public async Task KappaCannoneer_Improvise_TapsTheArtifactsThePlayerChose()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Kappa Cannoneer", "Memnite" },
                Battlefield: new[] { "Island", "Island", "Island", "Island", "Ornithopter", "Memnite", "Darksteel Citadel" }),
            new Seat());
        var kappa = t.In(t.Alice, ZoneType.Hand, "Kappa Cannoneer");
        var second = t.In(t.Alice, ZoneType.Hand, "Memnite");
        Permanent Bf(string name) => (Permanent)t.In(t.Alice, ZoneType.Battlefield, name);
        var thopter = Bf("Ornithopter");
        var memnite = Bf("Memnite");
        var citadel = Bf("Darksteel Citadel");
        t.ChoiceAnswer = Choose(p => IsPartPayment(p, "Improvise"), thopter, memnite);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(kappa), () => LiveTable.Cast(second)));

        t.Problems.Should().BeEmpty();
        var prompt = Single(t, p => IsPartPayment(p, "Improvise"));
        Options(prompt).Select(o => o.Id).Should().BeEquivalentTo(
            new[] { thopter.InstanceId, memnite.InstanceId, citadel.InstanceId }, "the untapped artifacts, not the Islands");
        prompt.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        ManaPaymentViewDto mana;
        lock (t.Prompts) mana = t.Prompts.Select(p => p.ManaPayment).OfType<ManaPaymentViewDto>().First();
        mana.RemainingCost.Should().Be("{3}{U}", "two tapped artifacts pay for {2} of {5}{U}");

        var cannoneer = (Creature)kappa;
        cannoneer.Zone.Should().Be(ZoneType.Battlefield);
        thopter.IsTapped.Should().BeTrue();
        memnite.IsTapped.Should().BeTrue();
        cannoneer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2,
            "one counter for entering itself, one for the second Memnite");
        (cannoneer.Power, cannoneer.Toughness).Should().Be((6, 6));
    }

    /// <summary>CR 601.2g-h — an artifact tapped for improvise is not also
    /// tapped for mana: with Darksteel Citadel chosen, the mana prompt does not
    /// list it and four Islands pay the rest.</summary>
    [Fact]
    public async Task Improvise_AnArtifactWithAManaAbility_PaysOnceNotTwice()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Kappa Cannoneer" },
                Battlefield: new[] { "Island", "Island", "Island", "Island", "Ornithopter", "Darksteel Citadel" }),
            new Seat());
        var kappa = t.In(t.Alice, ZoneType.Hand, "Kappa Cannoneer");
        var thopter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var citadel = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Darksteel Citadel");
        t.ChoiceAnswer = Choose(p => IsPartPayment(p, "Improvise"), citadel, thopter);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(kappa)));

        t.Problems.Should().BeEmpty();
        var mana = ManaPrompt(t);
        mana.RemainingCost.Should().Be("{3}{U}");
        (mana.PayableSources ?? []).Select(s => s.PermanentId).Should().NotContain(citadel.InstanceId,
            "it is tapped for improvise");
        kappa.Zone.Should().Be(ZoneType.Battlefield);
        citadel.IsTapped.Should().BeTrue();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Island").Should().OnlyContain(p => p.IsTapped);
    }

    /// <summary>With one Island fewer the same choice cannot be paid: the
    /// Citadel does not count twice, the cast is refused and nothing is tapped.</summary>
    [Fact]
    public async Task Improvise_TheSameArtifactCannotAlsoPayMana_TheCastIsTakenBack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Kappa Cannoneer" },
                Battlefield: new[] { "Island", "Island", "Island", "Ornithopter", "Darksteel Citadel" }),
            new Seat());
        var kappa = t.In(t.Alice, ZoneType.Hand, "Kappa Cannoneer");
        var thopter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var citadel = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Darksteel Citadel");
        t.ChoiceAnswer = Choose(p => IsPartPayment(p, "Improvise"), citadel, thopter);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(kappa)));

        Offered(t, kappa).Should().BeFalse("three Islands, the Citadel and one improvise tap pay five of the six");
        kappa.Zone.Should().Be(ZoneType.Hand);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(p => !p.IsTapped);
    }

    /// <summary>Kappa Cannoneer: "Ward {4}". Bob's Shock at it is countered
    /// when he cannot pay.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Kappa Cannoneer", 2)]
    public async Task KappaCannoneer_Ward4_CountersTheSpellThatIsNotPaidFor()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Kappa Cannoneer" }),
            new Seat(Hand: new[] { "Shock" }, Battlefield: new[] { "Mountain" }));
        var kappa = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Kappa Cannoneer");
        var shock = t.In(t.Bob, ZoneType.Hand, "Shock");
        t.PreferTargets.Add(kappa.InstanceId);
        var cast = false;

        await t.RunAsync(_ => null, bob: p =>
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(shock);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        shock.Zone.Should().Be(ZoneType.Graveyard);
        kappa.Zone.Should().Be(ZoneType.Battlefield);
        kappa.Damage.Should().Be(0, "ward countered the Shock");
    }

    /// <summary>Metallic Rebuke: "Improvise" and "Counter target spell unless
    /// its controller pays {3}."</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Metallic Rebuke", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Metallic Rebuke", 2)]
    public async Task MetallicRebuke_Improvise_CountersUnlessTheControllerPays3(bool bobCanPay)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Metallic Rebuke" }, Battlefield: new[] { "Island", "Ornithopter", "Memnite" }),
            new Seat(Hand: new[] { "Grizzly Bears" },
                Battlefield: Enumerable.Repeat("Forest", bobCanPay ? 5 : 2).ToArray()));
        var rebuke = t.In(t.Alice, ZoneType.Hand, "Metallic Rebuke");
        var bears = t.In(t.Bob, ZoneType.Hand, "Grizzly Bears");
        t.ChoiceTake = 2;
        bool bobCast = false, aliceCast = false;

        await t.RunAsync(
            p =>
            {
                if (aliceCast || t.StackCount != 1 || t.AliceTurn) return null;
                aliceCast = true;
                return LiveTable.Cast(rebuke);
            },
            bob: p =>
            {
                if (bobCast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                bobCast = true;
                return LiveTable.Cast(bears);
            }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        aliceCast.Should().BeTrue();
        Single(t, p => IsPartPayment(p, "Improvise"));
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Select(p => p.ManaPayment).OfType<ManaPaymentViewDto>()
            .Should().ContainSingle().Which.RemainingCost.Should().Be("{U}", "two artifacts pay for {2}");
        rebuke.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(bobCanPay ? ZoneType.Battlefield : ZoneType.Graveyard);
    }

    /// <summary>Whir of Invention: "Improvise" and "Search your library for an
    /// artifact card with mana value X or less, put it onto the battlefield,
    /// then shuffle." X is announced first, then the artifacts pay for it.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Whir of Invention", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Whir of Invention", 2)]
    public async Task WhirOfInvention_Improvise_PaysForXAndFindsAnArtifactOfThatValueOrLess()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Whir of Invention" },
                Battlefield: new[] { "Island", "Island", "Island", "Ornithopter", "Memnite" },
                Library: new[] { "Springleaf Drum", "Ensnaring Bridge", "Grizzly Bears" }),
            new Seat());
        var whir = t.In(t.Alice, ZoneType.Hand, "Whir of Invention");
        var drum = t.In(t.Alice, ZoneType.Library, "Springleaf Drum");
        var bridge = t.In(t.Alice, ZoneType.Library, "Ensnaring Bridge");
        t.ChoiceTake = 2;
        t.PreferTargets.Add(drum.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(whir, x: 2)));

        t.Problems.Should().BeEmpty();
        var prompt = Single(t, p => IsPartPayment(p, "Improvise"));
        prompt.Label.Should().Contain("{2}{U}{U}{U}", "X is announced before the total is locked in (CR 601.2b, 601.2f)");
        ManaPrompt(t).RemainingCost.Should().Be("{U}{U}{U}");
        var search = t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand))).Should().ContainSingle().Subject;
        var findable = (search.Candidates ?? search.LibraryView ?? []).Select(c => c.Name).ToList();
        findable.Should().Contain("Springleaf Drum").And.NotContain("Ensnaring Bridge", "its mana value is 3, X is 2")
            .And.NotContain("Grizzly Bears", "not an artifact");
        drum.Zone.Should().Be(ZoneType.Battlefield);
        bridge.Zone.Should().Be(ZoneType.Library);
        whir.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ── Convoke (#3858) ─────────────────────────────────────────────────

    /// <summary>Conclave Tribunal ({3}{W}, convoke) with two creatures and two
    /// Plains: the mana prompt asks for two mana, not four.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Conclave Tribunal", 1)]
    public async Task ConclaveTribunal_Convoke_TheManaPromptAsksOnlyForTheRest()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Conclave Tribunal" },
                Battlefield: new[] { "Plains", "Plains", "Grizzly Bears", "Savannah Lions" }),
            new Seat(Battlefield: new[] { "Ornithopter" }));
        var tribunal = t.In(t.Alice, ZoneType.Hand, "Conclave Tribunal");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lions = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Savannah Lions");
        var thopter = t.In(t.Bob, ZoneType.Battlefield, "Ornithopter");
        t.ChoiceAnswer = Choose(p => IsPartPayment(p, "Convoke"), bears, lions);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tribunal)));

        t.Problems.Should().BeEmpty();
        Offered(t, tribunal).Should().BeTrue("two Plains and two creatures pay {3}{W}");
        var prompt = Single(t, p => IsPartPayment(p, "Convoke"));
        Options(prompt).Select(o => o.Id).Should().BeEquivalentTo(new[] { bears.InstanceId, lions.InstanceId });
        var promptIndex = t.Prompts.IndexOf(prompt);
        t.Prompts.FindIndex(p => p.ManaPayment is not null).Should().BeGreaterThan(promptIndex,
            "the creatures are chosen before the mana is asked for");
        Majik.Core.ValueObjects.ManaCost.Parse(ManaPrompt(t).RemainingCost).TotalValue.Should().Be(2);
        bears.IsTapped.Should().BeTrue();
        lions.IsTapped.Should().BeTrue();
        tribunal.Zone.Should().Be(ZoneType.Battlefield);
        thopter.Zone.Should().Be(ZoneType.Exile, "its enters ability exiled Bob's permanent");
    }

    // ── Escape ──────────────────────────────────────────────────────────

    private static CastSpellCommand Escape(ICard card) =>
        new(card.InstanceId, Array.Empty<Guid>(), null, null, CastOptions.EscapeId);

    private static CastOptionDto? EscapeOption(LiveTable t, ICard card)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.PlayerId == t.Alice.Id)
                .SelectMany(p => p.LegalActions?.CastOptions ?? [])
                .FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == CastOptions.EscapeKind);
    }

    /// <summary>Cling to Dust: "Escape—{3}{B}, Exile five other cards from your
    /// graveyard. (You may cast this card from your graveyard for its escape
    /// cost.)" The player chooses the five; the sixth stays; the spell goes
    /// back to the graveyard when it resolves (CR 702.138 has no exile rider).</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.ProvesKeywordMechanism("cast option", "Cling to Dust", "Escape")]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Cling to Dust", 2)]
    public async Task ClingToDust_Escape_IsCastFromTheGraveyardExilingTheFiveCardsChosen()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp" },
                Graveyard: new[] { "Cling to Dust", "Opt", "Grizzly Bears", "Shock", "Craw Wurm", "Llanowar Elves", "Forest" }),
            new Seat(Graveyard: new[] { "Memnite" }));
        var cling = t.In(t.Alice, ZoneType.Graveyard, "Cling to Dust");
        ICard Gy(string name) => t.In(t.Alice, ZoneType.Graveyard, name);
        var kept = Gy("Grizzly Bears");
        var exiled = new[] { Gy("Opt"), Gy("Shock"), Gy("Craw Wurm"), Gy("Llanowar Elves"), Gy("Forest") };
        var target = t.In(t.Bob, ZoneType.Graveyard, "Memnite");
        t.PreferTargets.Add(target.InstanceId);
        t.ChoiceAnswer = Choose(IsEscapeExile, exiled);
        var life = t.Alice.LifeTotal;

        await t.RunAsync(t.InMain(() => Escape(cling)));

        t.Problems.Should().BeEmpty();
        var option = EscapeOption(t, cling);
        option.Should().NotBeNull("six other cards and four Swamps pay the escape cost");
        option!.ManaCost.Should().Be("{3}{B}");
        option.Zone.Should().Be("Graveyard");
        var prompt = Single(t, IsEscapeExile);
        Options(prompt).Select(o => o.Id).Should().BeEquivalentTo(exiled.Append(kept).Select(c => c.InstanceId),
            "the other cards of her graveyard, not Cling to Dust itself");
        (prompt.ChoiceView!.Min, prompt.ChoiceView.Max).Should().Be((5, 5));
        prompt.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        ManaPrompt(t).RemainingCost.Should().Be("{3}{B}");

        exiled.Should().OnlyContain(c => c.Zone == ZoneType.Exile);
        kept.Zone.Should().Be(ZoneType.Graveyard);
        target.Zone.Should().Be(ZoneType.Exile, "exile target card from a graveyard");
        t.Alice.LifeTotal.Should().Be(life + 3, "it was a creature card");
        cling.Zone.Should().Be(ZoneType.Graveyard, "an escaped instant goes to the graveyard as usual");
    }

    /// <summary>Cling to Dust: "Exile target card from a graveyard. If it was a
    /// creature card, you gain 3 life. Otherwise, you draw a card."</summary>
    [Theory]
    [InlineData("Memnite", 3, 0)]
    [InlineData("Shock", 0, 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Cling to Dust", 1)]
    public async Task ClingToDust_FromHand_GainsLifeForACreatureCardElseDraws(string targetName, int lifeGained, int drawn)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Cling to Dust" }, Battlefield: new[] { "Swamp" }),
            new Seat(Graveyard: new[] { targetName }));
        var cling = t.In(t.Alice, ZoneType.Hand, "Cling to Dust");
        var target = t.In(t.Bob, ZoneType.Graveyard, targetName);
        t.PreferTargets.Add(target.InstanceId);
        var life = t.Alice.LifeTotal;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cling)));

        t.Problems.Should().BeEmpty();
        EscapeOption(t, cling).Should().BeNull("it is in her hand");
        target.Zone.Should().Be(ZoneType.Exile);
        t.Alice.LifeTotal.Should().Be(life + lifeGained);
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(drawn);
        cling.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 702.138a — escape needs five OTHER cards: with four it is
    /// not offered, and a command naming it is refused with nothing exiled.</summary>
    [Fact]
    public async Task ClingToDust_Escape_TooFewOtherCards_IsNotOfferedAndIsRefused()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp" },
                Graveyard: new[] { "Cling to Dust", "Opt", "Grizzly Bears", "Shock", "Craw Wurm" }),
            new Seat(Graveyard: new[] { "Memnite" }));
        var cling = t.In(t.Alice, ZoneType.Graveyard, "Cling to Dust");

        await t.RunAsync(t.InMain(() => Escape(cling)));

        EscapeOption(t, cling).Should().BeNull("four other cards cannot pay \"exile five other cards\"");
        t.Problems.Should().ContainSingle().Which.Should().StartWith("CastSpellCommand rejected");
        cling.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(5);
        t.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(p => !p.IsTapped);
    }

    /// <summary>CR 732.1 — cancelling an escape at the exile prompt takes it
    /// back: the card is in the graveyard and nothing is exiled.</summary>
    [Fact]
    public async Task ClingToDust_Escape_Cancelled_ExilesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp" },
                Graveyard: new[] { "Cling to Dust", "Opt", "Grizzly Bears", "Shock", "Craw Wurm", "Llanowar Elves", "Forest" }),
            new Seat(Graveyard: new[] { "Memnite" }));
        var cling = t.In(t.Alice, ZoneType.Graveyard, "Cling to Dust");
        t.CancelAt = IsEscapeExile;

        await t.RunAsync(t.InMain(() => Escape(cling)));

        t.Problems.Should().BeEmpty();
        Single(t, IsEscapeExile);
        cling.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(7);
        t.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        t.Bob.Zones.Graveyard.GetCards().Should().HaveCount(1);
    }

    /// <summary>CR 702.138c — Phoenix of Ash: "This creature escapes with a
    /// +1/+1 counter on it." Cast from hand it has none.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Phoenix of Ash", 3)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Phoenix of Ash", 4)]
    public async Task PhoenixOfAsh_EscapesWithACounter_OnlyWhenItEscaped(bool escaped, int counters)
    {
        var others = new[] { "Opt", "Grizzly Bears", "Shock" };
        var t = LiveTable.Create(
            new Seat(Hand: escaped ? [] : new[] { "Phoenix of Ash" },
                Battlefield: new[] { "Mountain", "Mountain", "Mountain", "Mountain" },
                Graveyard: escaped ? others.Prepend("Phoenix of Ash").ToArray() : others),
            new Seat());
        var phoenix = t.In(t.Alice, escaped ? ZoneType.Graveyard : ZoneType.Hand, "Phoenix of Ash");
        t.ChoiceTake = 3;

        await t.RunAsync(t.InMain(() => escaped ? Escape(phoenix) : LiveTable.Cast(phoenix)));

        t.Problems.Should().BeEmpty();
        if (escaped) EscapeOption(t, phoenix)!.ManaCost.Should().Be("{2}{R}{R}");
        var creature = (Permanent)phoenix;
        creature.Zone.Should().Be(ZoneType.Battlefield);
        creature.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(counters);
        t.Alice.Zones.Exile.GetCards().Should().HaveCount(escaped ? 3 : 0);
    }

    // ── Goryo's Vengeance ───────────────────────────────────────────────

    /// <summary>Goryo's Vengeance: "Return target legendary creature card from
    /// your graveyard to the battlefield. That creature gains haste. Exile it
    /// at the beginning of the next end step." Its splice line is not offered,
    /// so the card is refused until splice is built (#4868, owner decision
    /// 2026-12-07); the test runs as written once it is.</summary>
    [Fact]
    public Task GoryosVengeance_ReturnsALegendaryCreatureWithHasteAndExilesItAtTheEndStep() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Goryo's Vengeance", GoryosVengeance_WhenCast);

    private static async Task GoryosVengeance_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Goryo's Vengeance" }, Battlefield: new[] { "Swamp", "Swamp" },
                Graveyard: new[] { "Grizzly Bears", "Tasigur, the Golden Fang" }),
            new Seat());
        var goryo = t.In(t.Alice, ZoneType.Hand, "Goryo's Vengeance");
        var tasigur = t.In(t.Alice, ZoneType.Graveyard, "Tasigur, the Golden Fang");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        t.Attack.Add(tasigur.InstanceId);
        var bobLife = t.Bob.LifeTotal;
        var onBattlefieldInCombat = false;
        t.Observe = p =>
        {
            if (t.Facade.CurrentPhase == StateMachine.StepStateType.DeclareAttackers && tasigur.Zone == ZoneType.Battlefield)
                onBattlefieldInCombat = true;
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(goryo)));

        t.Problems.Should().BeEmpty();
        var targets = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            .Should().ContainSingle().Subject;
        (targets.Candidates ?? []).Select(c => c.InstanceId).Should().BeEquivalentTo(new[] { tasigur.InstanceId },
            "Grizzly Bears is not legendary");
        t.Prompts.SelectMany(p => p.LegalActions?.CastOptions ?? []).Where(o => o.CardInstanceId == goryo.InstanceId)
            .Should().OnlyContain(o => o.Kind != "Splice", "splice is not offered");
        onBattlefieldInCombat.Should().BeTrue("it returned to the battlefield");
        t.Bob.LifeTotal.Should().Be(bobLife - 4, "it has haste and attacked");
        tasigur.Zone.Should().Be(ZoneType.Exile, "exiled at the beginning of the next end step");
        bears.Zone.Should().Be(ZoneType.Graveyard);
        goryo.Zone.Should().Be(ZoneType.Graveyard);
    }
}
