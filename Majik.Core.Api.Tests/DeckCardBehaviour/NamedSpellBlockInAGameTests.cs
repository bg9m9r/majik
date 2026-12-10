using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4390 — "spells with the chosen name" compares the name of the spell as it
/// is cast, not the card's: a split card's half has only that half's name
/// (CR 709.3a), a fused split spell has both (CR 709.4d, 702.102), an
/// Adventure has the Adventure's name (CR 715.3b) and a modal double-faced
/// card's back face its own (CR 712). A split card has two names and never
/// the combined one (CR 201.3, 709.4a). The same holds for every restriction
/// on casting: it reads the spell being cast (CR 601.3e, 709.3a, 715.3a).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class NamedSpellBlockInAGameTests
{
    /// <summary>Alice casts <paramref name="hatePiece"/> from her hand (naming
    /// <paramref name="name"/> if it asks) and the options Bob is offered for
    /// <paramref name="cardName"/> in his main phase are returned.</summary>
    private static async Task<(LiveTable Table, ICard Card, IReadOnlyList<CastOptionDto> Options)> BobsOptions(
        string hatePiece, string name, string cardName, string[] bobLands, string[]? aliceBoard = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [hatePiece], Battlefield: [.. AliceLands, .. aliceBoard ?? []]),
            new Seat(Hand: [cardName], Battlefield: bobLands));
        var piece = t.In(t.Alice, ZoneType.Hand, hatePiece);
        var card = t.In(t.Bob, ZoneType.Hand, cardName);
        t.PreferNames.Add(name);
        IReadOnlyList<CastOptionDto>? options = null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(piece)), p =>
        {
            if (options is null && !t.AliceTurn && t.IsMain && t.StackCount == 0 && p.LegalActions is { } legal)
                options = (legal.CastOptions ?? []).Where(o => o.CardInstanceId == card.InstanceId).ToList();
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        piece.Zone.Should().Be(ZoneType.Battlefield);
        options.Should().NotBeNull("Bob got a main phase");
        return (t, card, options!);
    }

    private static readonly string[] AliceLands = ["Plains", "Island", "Plains", "Island"];
    private static readonly string[] FireIceLands = ["Mountain", "Island", "Mountain", "Island"];

    [Theory]
    [InlineData("Fire", "split-right")]
    [InlineData("Ice", "split-left")]
    public async Task MeddlingMage_NamingOneHalfOfASplitCard_StopsOnlyThatHalf(string named, string stillOffered)
    {
        var (_, _, options) = await BobsOptions("Meddling Mage", named, "Fire // Ice", FireIceLands);

        options.Select(o => o.Id).Should().Equal(stillOffered);
    }

    [Fact]
    public async Task MeddlingMage_NamingTear_StopsTearAndTheFusedSpell_NotWear()
    {
        var (_, _, options) = await BobsOptions("Meddling Mage", "Tear", "Wear // Tear",
            ["Mountain", "Plains", "Mountain", "Plains"], aliceBoard: ["Memnite", "Glorious Anthem"]);

        options.Select(o => o.Id).Should().Equal("split-left");
    }

    [Theory]
    [InlineData("Stomp", "normal")]
    [InlineData("Bonecrusher Giant", "adventure")]
    public async Task MeddlingMage_AnAdventurerCard_EachNameStopsOnlyItsOwnSpell(string named, string stillOffered)
    {
        var (_, _, options) = await BobsOptions("Meddling Mage", named, "Bonecrusher Giant",
            ["Mountain", "Mountain", "Mountain"]);

        options.Select(o => o.Id).Should().Equal(stillOffered);
    }

    [Theory]
    [InlineData("Harnfel, Horn of Bounty", "normal")]
    [InlineData("Birgi, God of Storytelling", "back-face")]
    public async Task MeddlingMage_AModalDoubleFacedCard_EachNameStopsOnlyItsFace(string named, string stillOffered)
    {
        var (_, _, options) = await BobsOptions("Meddling Mage", named, "Birgi, God of Storytelling",
            ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain"]);

        options.Select(o => o.Id).Should().Equal(stillOffered);
    }

    [Theory]
    [InlineData("Fire", false)]
    [InlineData("Ice", true)]
    public async Task ACastSentWithoutAnOption_IsRefusedWhenItsHalfIsNamed(string named, bool castsFire)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Meddling Mage"], Battlefield: AliceLands),
            new Seat(Hand: ["Fire // Ice"], Battlefield: FireIceLands));
        var mage = t.In(t.Alice, ZoneType.Hand, "Meddling Mage");
        var fireIce = t.In(t.Bob, ZoneType.Hand, "Fire // Ice");
        t.PreferNames.Add(named);
        var sent = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), _ =>
        {
            if (sent || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return LiveTable.Cast(fireIce); // CR 709.3: no half named is the left half, Fire
        }, maxTurns: 2);

        sent.Should().BeTrue();
        fireIce.Zone.Should().Be(castsFire ? ZoneType.Graveyard : ZoneType.Hand);
    }

    [Fact]
    public async Task ANamedBackFaceChosenAtTheFacePrompt_IsRefused_AndTheCardStaysAsItWas()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Meddling Mage"], Battlefield: AliceLands),
            new Seat(Hand: ["Birgi, God of Storytelling"],
                Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain"]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Meddling Mage");
        var birgi = t.In(t.Bob, ZoneType.Hand, "Birgi, God of Storytelling");
        t.PreferNames.Add("Harnfel, Horn of Bounty");
        string? choseBack = null;
        t.ChoiceAnswer = p =>
        {
            var back = p.ChoiceOptions?.FirstOrDefault(o => o.Label.Contains("Harnfel"));
            if (back is null) return null;
            choseBack = back.Label;
            return new ChoiceCommand(p.ChoiceView!.Kind, new[] { back.Id });
        };
        var sent = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), _ =>
        {
            if (sent || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return LiveTable.Cast(birgi); // no option named: the face is asked (CR 712.3)
        }, maxTurns: 2);

        choseBack.Should().NotBeNull();
        birgi.Zone.Should().Be(ZoneType.Hand);
        t.Bob.Zones.Hand.GetCards().Should().Contain(birgi).And.NotContain(c => c.Name == "Harnfel, Horn of Bounty");
        t.Bob.Zones.Battlefield.GetCards().Should().OnlyContain(c => c.Name == "Mountain");
    }

    [Theory]
    [InlineData("Lightning Bolt", false)]
    [InlineData("Shock", true)]
    public async Task ACascadedSpellWithTheChosenName_IsNotCast(string named, bool boltIsCast)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Meddling Mage"], Battlefield: AliceLands),
            new Seat(Hand: ["Bloodbraid Elf"], Library: ["Lightning Bolt"],
                Battlefield: ["Mountain", "Forest", "Mountain", "Forest"]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Meddling Mage");
        var elf = t.In(t.Bob, ZoneType.Hand, "Bloodbraid Elf");
        var bolt = t.In(t.Bob, ZoneType.Library, "Lightning Bolt");
        t.PreferNames.Add(named);
        var sent = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), _ =>
        {
            if (sent || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return LiveTable.Cast(elf);
        }, maxTurns: 2);

        elf.Zone.Should().Be(ZoneType.Battlefield);
        bolt.Zone.Should().Be(boltIsCast ? ZoneType.Graveyard : ZoneType.Library,
            "CR 601.3: a spell with the chosen name can't be cast, by any way of casting it");
    }

    [Fact]
    public async Task TheCombinedNameOfASplitCard_IsNotOfferedOrAccepted()
    {
        CardNameChoice.IsNameable("Fire // Ice", nonlandOnly: true).Should().BeFalse("CR 201.3, 709.4a");
        CardNameChoice.IsNameable("Fire", nonlandOnly: true).Should().BeTrue();
        CardNameChoice.IsNameable("Ice", nonlandOnly: true).Should().BeTrue();
        CardNameChoice.IsNameable("Stomp", nonlandOnly: true).Should().BeTrue("CR 715.4");
        GameFacade.SearchCardNames("Fire // Ice").Should().BeEmpty();

        var t = LiveTable.Create(
            new Seat(Hand: ["Meddling Mage"], Battlefield: AliceLands),
            new Seat(Graveyard: ["Fire // Ice"]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Meddling Mage");
        (bool Refused, IReadOnlyList<string> Suggested)? seen = null;
        using var prompts = t.Facade.SubscribePrompts(p =>
        {
            if (seen is not null || p.CardNameView is not { } view) return;
            var task = t.Facade.SubmitAsync(new ChooseCardNameCommand("Fire // Ice") { PlayerId = p.PlayerId });
            seen = (task.IsFaulted, view.Suggested);
        });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)));

        seen.Should().NotBeNull();
        seen!.Value.Refused.Should().BeTrue("the combined name is not a card name");
        seen.Value.Suggested.Should().Contain(["Fire", "Ice"]).And.NotContain("Fire // Ice");
    }

    [Fact]
    public async Task CabalTherapist_NamingOneHalf_DiscardsTheSplitCard()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Cabal Therapist", "Memnite"]),
            new Seat(Hand: ["Fire // Ice", "Shock"]));
        var fireIce = t.In(t.Bob, ZoneType.Hand, "Fire // Ice");
        var shock = t.In(t.Bob, ZoneType.Hand, "Shock");
        t.PreferNames.Add("Ice");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(_ => null);

        fireIce.Zone.Should().Be(ZoneType.Graveyard, "CR 709.4a: it has the chosen name if one of its names is it");
        shock.Zone.Should().Be(ZoneType.Hand);
    }

    [Theory]
    [InlineData("Wedding Announcement", ZoneType.Graveyard)]
    [InlineData("Wedding Festivity", ZoneType.Hand)]
    public async Task CabalTherapist_ADoubleFacedCardInHand_HasOnlyItsFrontName(string named, ZoneType expected)
    {
        const string wedding = "Wedding Announcement // Wedding Festivity"; // built under the data's joined name
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Cabal Therapist", "Memnite"]),
            new Seat(Hand: [wedding]));
        var card = t.In(t.Bob, ZoneType.Hand, wedding);
        t.PreferNames.Add(named);
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(_ => null);

        card.Zone.Should().Be(expected, "CR 712.8a: outside the battlefield and stack it has its front face only");
    }

    [Fact]
    public async Task AnointedPeacekeeper_NamingTear_TaxesTearAndTheFusedSpell_NotWear()
    {
        var (_, _, options) = await BobsOptions("Anointed Peacekeeper", "Tear", "Wear // Tear",
            ["Mountain", "Plains", "Mountain", "Plains", "Mountain", "Plains"],
            aliceBoard: ["Memnite", "Glorious Anthem"]);

        options.Select(o => (o.Id, o.ManaCost)).Should().Equal(
            ("split-left", "{1}{R}"), ("split-right", "{2}{W}"), ("fuse", "{3}{W}{R}"));
    }

    [Fact]
    public async Task ReflectorMage_BouncingTheCreature_LeavesItsAdventureCastable()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reflector Mage"], Battlefield: ["Plains", "Island", "Island"]),
            new Seat(Battlefield: ["Bonecrusher Giant", "Mountain", "Mountain", "Mountain"]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Reflector Mage");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Bonecrusher Giant");
        t.PreferTargets.Add(giant.InstanceId);
        IReadOnlyList<CastOptionDto>? options = null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), p =>
        {
            if (options is null && !t.AliceTurn && t.IsMain && t.StackCount == 0 && p.LegalActions is { } legal)
                options = (legal.CastOptions ?? []).Where(o => o.CardInstanceId == giant.InstanceId).ToList();
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        giant.Zone.Should().Be(ZoneType.Hand);
        options!.Select(o => o.Id).Should().Equal(["adventure"],
            "CR 715.3b: the Adventure spell is named Stomp, not Bonecrusher Giant");
    }

    [Fact]
    public async Task HopeOfGhirapur_NoNoncreatureSpells_StopsTheAdventure_NotTheCreature()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Hope of Ghirapur"]),
            new Seat(Hand: ["Bonecrusher Giant"], Battlefield: ["Mountain", "Mountain", "Mountain"]));
        var hope = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hope of Ghirapur");
        var giant = t.In(t.Bob, ZoneType.Hand, "Bonecrusher Giant");
        var sacrifice = hope.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        t.Attack.Add(hope.InstanceId);
        t.PreferTargets.Add(t.Bob.Id);
        var sent = false;
        IReadOnlyList<CastOptionDto>? options = null;

        await t.RunAsync(_ =>
        {
            if (sent || !t.AliceTurn || t.Facade.CurrentPhase != StepStateType.PostCombatMain || t.StackCount != 0) return null;
            sent = true;
            return new ActivateAbilityCommand(hope.InstanceId, sacrifice.Id);
        }, p =>
        {
            if (options is null && !t.AliceTurn && t.IsMain && t.StackCount == 0 && p.LegalActions is { } legal)
                options = (legal.CastOptions ?? []).Where(o => o.CardInstanceId == giant.InstanceId).ToList();
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        options!.Select(o => o.Id).Should().Equal(["normal"],
            "CR 715.3a: only the Adventure's characteristics are judged, and it is not a creature spell");
    }

    [Theory]
    [InlineData("Teferi, Time Raveler", false)]
    [InlineData("Teferi, Hero of Dominaria", true)]
    public async Task OnlyAtSorcerySpeed_BindsAnInstantAdventureOfACreatureCard(string walker, bool offered)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [walker], Battlefield: ["Plains", "Island", "Island", "Plains", "Island"]),
            new Seat(Hand: ["Bonecrusher Giant"], Battlefield: ["Mountain", "Mountain", "Mountain"]));
        var teferi = t.In(t.Alice, ZoneType.Hand, walker);
        IReadOnlyList<CastOptionDto>? options = null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(teferi)), p =>
        {
            if (options is null && t.AliceTurn && teferi.Zone == ZoneType.Battlefield && p.LegalActions is { } legal)
                options = (legal.CastOptions ?? []).ToList();
            return null;
        });

        t.Problems.Should().BeEmpty();
        options.Should().NotBeNull("Bob got priority on Alice's turn");
        options!.Any(o => o.Id == "adventure").Should().Be(offered,
            "Stomp is an instant spell: only a sorcery-speed restriction stops it now (CR 601.3e, 715.3a)");
    }

    /// <summary>Guard: every implemented card with more than one face in the
    /// card data is built with names a player can choose, so a chosen name can
    /// match it. Only a split card has two names at once (CR 709.4a).</summary>
    [Fact]
    public void EveryImplementedMultiFaceCard_HasOnlyNameableNames()
    {
        var names = new EmbeddedCardRepository().Search(null, implementedOnly: true, limit: int.MaxValue)
            .Select(e => e.Name).Where(n => n.Contains(" // ")).ToArray();
        var t = LiveTable.Create(new Seat(Library: names, Wastes: 10), new Seat());

        var unnameable = t.Alice.Zones.Library.GetCards().Concat(t.Alice.Zones.Hand.GetCards())
            .SelectMany(c => Majik.Core.Cards.CardNames.Of(c))
            .Where(n => !CardNameChoice.IsNameable(n, nonlandOnly: false))
            .Distinct().ToList();

        names.Should().NotBeEmpty();
        unnameable.Should().BeEmpty();
        t.Alice.Zones.Library.GetCards().Concat(t.Alice.Zones.Hand.GetCards())
            .Where(c => Majik.Core.Cards.CardNames.Of(c).Count > 1 && Majik.Core.Game.SplitCards.For(c) is null
                && c is not Card { PrintedDefinition.Layout: Majik.Core.Definitions.Layout.Split })
            .Should().BeEmpty("only a split card has two names");
    }
}
