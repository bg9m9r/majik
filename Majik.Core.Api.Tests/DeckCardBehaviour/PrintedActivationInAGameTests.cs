using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.CardText;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class PrintedActivationBindingGuardTests(ITestOutputHelper output)
{
    [Fact]
    public void AStationThresholdDoesNotGiveTheUnstationedSourceAnActivation()
    {
        using var game = new TestGame();
        var ship = game.Place(game.Alice, "Debris Field Crusher");
        ship.Abilities.OfType<ActivatedAbility>().Should().NotContain(a => a.Definition is ActivatedAbilityDef);
    }

    [Fact]
    public void AnUnregisteredNameBindsRepeatedCostsInPrintedOrder()
    {
        using var game = new TestGame();
        var bearer = game.Place(game.Alice, "Grizzly Bears");
        var row = new CardEntity { Name = "Unregistered printed bearer", TypeLine = "Creature — Bear" };
        var lines = new[]
        {
            "{U}: Unregistered printed bearer gains shroud until end of turn.",
            "{U}: Unregistered printed bearer gets +0/+1 until end of turn.",
            "{U}: Unregistered printed bearer gains flying until end of turn.",
        };
        row.OracleText = string.Join('\n', lines);
        OracleActivatedAbilityBinder.BindPrinted(bearer, row, game.Alice);
        bearer.Abilities.OfType<ActivatedAbility>().Select(a => a.Label).Should().Equal(lines);
    }

    [Fact]
    public void APrintedLandGrantWithReminderTextBindsOnceAcrossBothReaders()
    {
        using var game = new TestGame();
        var land = game.Place(game.Alice, "Forest");
        const string grant = "{1}, {T}: Creatures you control gain lifelink until end of turn.";
        var row = new CardEntity
        {
            Name = "Unregistered land", TypeLine = "Land",
            OracleText = "{T}: Add {G}.\n" + grant + " (Damage dealt by a source with lifelink also causes its controller to gain that much life.)",
        };
        OracleActivatedAbilityBinder.BindPrinted(land, row, game.Alice);
        LandActivatedAbilityBinder.Bind(land, row, game.Alice, game.Services.Effects);
        land.Abilities.OfType<ActivatedAbility>().Where(a => a is not IManaAbility)
            .Should().ContainSingle().Which.Label.Should().Be(grant);
    }

    [Theory]
    [InlineData("Ezuri, Renegade Leader", 2)]
    [InlineData("Pia Nalaar", 2)]
    [InlineData("Vault of the Archangel", 1)]
    public void ExistingNonmanaActivationsAreNotDuplicated(string name, int printedCount)
    {
        using var game = new TestGame();
        var card = game.Place(game.Alice, name);
        card.Abilities.OfType<ActivatedAbility>().Where(a => a is not IManaAbility)
            .Should().HaveCount(printedCount);
    }

    // CR 113.2c, 602.1: compare the whole frame, including cost and target, once per
    // printed occurrence. A different activation at the same price cannot satisfy it.
    [Fact]
    public void EveryMigratedCardHasExactlyOneAbilityPerPrintedFrame()
    {
        using var game = new TestGame();
        var checkedCards = 0;
        var checkedLines = 0;
        foreach (var row in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            if (row.OracleText is not { } text || !text.Contains(" until end of turn.", StringComparison.Ordinal)
                || ImplementedCardNames.HasRealFactory(row.Name) || !OracleActivatedAbilityBinder.HasMultiplePrintedActivations(text)) continue;
            var expected = PrintedLines.Of(row)
                .TakeWhile(p => !p.Text.StartsWith("STATION ", StringComparison.Ordinal) && !p.Text.Contains("+ |", StringComparison.Ordinal))
                .Where(p => p.Section.Kind == SectionKind.None && !p.IsModal && p.Text.Contains(':')
                    && p.Text.EndsWith(" until end of turn.", StringComparison.Ordinal))
                .Select(p => (p.Text, Frame: Grammar.Engine.ReadLine<ActivatedAbilityDef>(p.Text, row, out _)))
                .Where(p => p.Frame is not null).ToList();
            if (expected.Count == 0 || game.Game.CreateCard(game.Alice, row.Name) is not Permanent source) continue;
            var actual = source.AbilitiesOnUpFace.Select(a => a switch
            {
                Majik.Core.Effects.ConditionalSelfGrant { Ability: ActivatedAbility child } grant => (grant.Text, child.Definition),
                ActivatedAbility activation => (activation.Label, activation.Definition),
                _ => default,
            }).Where(pair => pair.Definition is ActivatedAbilityDef)
                .Select(pair => (pair.Item1!, Frame: (ActivatedAbilityDef?)pair.Definition));
            actual.Should().Equal(expected, row.Name);
            checkedCards++;
            checkedLines += expected.Count;
        }
        output.WriteLine($"{checkedLines} printed frames on {checkedCards} text-built cards");
        checkedLines.Should().BeGreaterThan(100);
    }
}

public sealed class PrintedActivationInAGameTests
{
    [Theory]
    [InlineData("Cromat", "UR", "flying", "Cromat")]
    [InlineData("Dragon Whisperer", "R", "flying")]
    [InlineData("Hackrobat", "B", "deathtouch")]
    [InlineData("Kavu Glider", "U", "flying")]
    [InlineData("Knight of Stromgald", "B", "first strike")]
    [InlineData("Morphling", "U", "flying")]
    [InlineData("Morphling", "U", "shroud")]
    [InlineData("Order of Leitbur", "W", "first strike")]
    [InlineData("Order of the Ebon Hand", "B", "first strike")]
    [InlineData("Order of the White Shield", "W", "first strike")]
    [InlineData("Rakdos Pit Dragon", "RR", "flying")]
    [InlineData("Savage Knuckleblade", "R", "haste")]
    [InlineData("Skyship Stalker", "R", "first strike")]
    [InlineData("Skyship Stalker", "R", "haste")]
    [InlineData("Stromgald Crusader", "B", "flying")]
    [InlineData("Thornling", "G", "haste")]
    [InlineData("Thornling", "G", "trample")]
    [InlineData("Thornling", "G", "indestructible")]
    [InlineData("Truefire Paladin", "RW", "first strike")]
    [InlineData("White Shield Crusader", "W", "flying")]
    [InlineData("Windreaver", "W", "vigilance")]
    public async Task SelectedSelfGrantSpendsItsPrintedManaAndExpires(
        string name, string mana, string keyword, string subject = "This creature")
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, name);
        var cost = string.Concat(mana.Select(symbol => $"{{{symbol}}}"));
        var ability = Printed(source, $"{cost}: {subject} gains {keyword} until end of turn.");
        source.HasEffectiveKeyword(keyword).Should().BeFalse();
        game.AddMana(game.Alice, mana);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        await game.ResolveAsync();
        source.HasEffectiveKeyword(keyword).Should().BeTrue();
        game.Services.Effects.ExpireEndOfTurn();
        source.HasEffectiveKeyword(keyword).Should().BeFalse();
    }

    // CR 107.4e, 602.2b, 611.2a. Either half of a hybrid symbol buys exactly the selected keyword.
    [Theory]
    [InlineData("W", "flying", "first strike")]
    [InlineData("B", "first strike", "flying")]
    public async Task EqualHybridCostsBuyDifferentKeywords(string mana, string chosen, string other)
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Stillmoon Cavalier");
        var ability = Printed(source, "{W/B}: This creature gains " + chosen + " until end of turn.");
        game.AddMana(game.Alice, "R");
        (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(1);
        game.AddMana(game.Alice, mana);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        game.Alice.ManaPool.Total.Should().Be(1);
        await game.ResolveAsync();
        source.HasEffectiveKeyword(chosen).Should().BeTrue();
        source.HasEffectiveKeyword(other).Should().BeFalse();
        game.Services.Effects.ExpireEndOfTurn();
        source.HasEffectiveKeyword(chosen).Should().BeFalse();
    }

    [Fact]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task TargetedPumpPaysManaAndTapsTheSourceWithoutDiscardingItToChannel()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Ghost-Lit Nourisher");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        source.ClearSummoningSickness();
        var ability = Printed(source, "{2}{G}, {T}: Target creature gets +2/+2 until end of turn.");
        ability.TargetRequests.Should().ContainSingle().Which.Spec.Description.Should().Be("target creature");
        game.AddMana(game.Alice, "2G");
        var land = game.Place(game.Bob, "Forest");
        (await game.ActivateAsync(game.Alice, ability, land)).Should().BeFalse();
        source.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(3);
        (await game.ActivateAsync(game.Alice, ability, target)).Should().BeTrue();
        source.IsTapped.Should().BeTrue();
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        await game.ResolveAsync();
        target.GetEffectivePower().Should().Be(4);
        target.GetEffectiveToughness().Should().Be(4);
        source.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.ExpireEndOfTurn();
        target.GetEffectivePower().Should().Be(2);
        target.GetEffectiveToughness().Should().Be(2);
    }

    [Fact]
    public async Task SacrificedMountGrantsBothKeywordsOnlyToItsControllersCreaturesWithCounters()
    {
        using var game = new TestGame();
        var ox = (Permanent)game.Place(game.Alice, "Bulwark Ox");
        var mine = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var empty = (Permanent)game.Place(game.Alice, "Hill Giant");
        var theirs = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var land = (Permanent)game.Place(game.Alice, "Forest");
        foreach (var p in new[] { mine, theirs, land }) CountersService.Add(p, CounterType.Charge, 1);
        var ability = Printed(ox, "Sacrifice this creature: Creatures you control with counters on them gain hexproof and indestructible until end of turn.");
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        ox.Zone.Should().Be(ZoneType.Graveyard);
        await game.ResolveAsync();
        foreach (var keyword in new[] { "Hexproof", "Indestructible" })
        {
            mine.HasEffectiveKeyword(keyword).Should().BeTrue();
            new[] { empty, theirs, land }.Should().OnlyContain(p => !p.HasEffectiveKeyword(keyword));
        }
        game.Services.Effects.ExpireEndOfTurn();
        mine.HasEffectiveKeyword("Hexproof").Should().BeFalse();
        mine.HasEffectiveKeyword("Indestructible").Should().BeFalse();
    }

    [Fact]
    public async Task AGroupRestrictedByAKeywordChecksTheLiveCreatures()
    {
        using var game = new TestGame();
        const string name = "Labyrinth Raptor";
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var source = (Permanent)game.Place(game.Alice, name);
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var enemy = (Permanent)game.Place(game.Bob, name);
        var line = PrintedLines.Of(row).Single(p => p.Text.StartsWith("{B}{R}:")).Text;
        var frame = Grammar.Engine.ReadLine<ActivatedAbilityDef>(line, row, out _)!;
        var ability = frame.Bind(source, game.Alice, line);
        source.AddAbility(ability);
        game.AddMana(game.Alice, "BR");
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        await game.ResolveAsync();
        source.GetEffectivePower().Should().Be(3);
        bears.GetEffectivePower().Should().Be(2);
        enemy.GetEffectivePower().Should().Be(2);
        game.Services.Effects.ExpireEndOfTurn();
        source.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task AProtectionQualityCanBeACardType()
    {
        using var game = new TestGame();
        var tower = (Permanent)game.Place(game.Alice, "Tower of the Magistrate");
        var protectedCreature = game.Place(game.Alice, "Grizzly Bears");
        var artifact = game.Place(game.Bob, "Ornithopter");
        var ordinary = game.Place(game.Bob, "Hill Giant");
        game.AddMana(game.Alice, "1");
        var ability = Printed(tower, "{1}, {T}: Target creature gains protection from artifacts until end of turn.");
        (await game.ActivateAsync(game.Alice, ability, protectedCreature)).Should().BeTrue();
        await game.ResolveAsync();
        Majik.Core.Rules.Protection.IsProtectedFrom(protectedCreature, artifact).Should().BeTrue();
        Majik.Core.Rules.Protection.IsProtectedFrom(protectedCreature, ordinary).Should().BeFalse();
        game.Services.Effects.ExpireEndOfTurn();
        Majik.Core.Rules.Protection.IsProtectedFrom(protectedCreature, artifact).Should().BeFalse();
    }

    [Fact]
    public async Task ArtifactPumpChecksTypeAndControlAtResolution()
    {
        using var game = new TestGame();
        var dragon = (Permanent)game.Place(game.Alice, "Artificer's Dragon");
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var enemy = (Permanent)game.Place(game.Bob, "Artificer's Dragon");
        var power = dragon.GetEffectivePower();
        game.AddMana(game.Alice, "R");
        (await game.ActivateAsync(game.Alice, Printed(dragon, "{R}: Artifact creatures you control get +1/+0 until end of turn."))).Should().BeTrue();
        await game.ResolveAsync();
        dragon.GetEffectivePower().Should().Be(power + 1);
        bear.GetEffectivePower().Should().Be(2);
        enemy.GetEffectivePower().Should().Be(power);
        game.Services.Effects.ExpireEndOfTurn();
        dragon.GetEffectivePower().Should().Be(power);
    }

    [Fact]
    public async Task BattlefieldActivationGrantsIndestructibleToNoncreaturesWithoutExilingTheSource()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Soul of New Phyrexia");
        var mine = (Permanent)game.Place(game.Alice, "Forest");
        var theirs = (Permanent)game.Place(game.Bob, "Forest");
        game.AddMana(game.Alice, "5");
        (await game.ActivateAsync(game.Alice, Printed(source, "{5}: Permanents you control gain indestructible until end of turn."))).Should().BeTrue();
        await game.ResolveAsync();
        mine.HasEffectiveKeyword("Indestructible").Should().BeTrue();
        theirs.HasEffectiveKeyword("Indestructible").Should().BeFalse();
        source.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.ExpireEndOfTurn();
        mine.HasEffectiveKeyword("Indestructible").Should().BeFalse();
    }

    [Fact]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task ProtectionCanTargetANoncreaturePermanentOnlyUnderYourControl()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Eight-and-a-Half-Tails");
        var mine = game.Place(game.Alice, "Forest");
        var theirs = game.Place(game.Bob, "Forest");
        var white = game.Place(game.Bob, "Savannah Lions");
        var green = game.Place(game.Bob, "Grizzly Bears");
        var ability = Printed(source, "{1}{W}: Target permanent you control gains protection from white until end of turn.");
        game.AddMana(game.Alice, "1W");
        (await game.ActivateAsync(game.Alice, ability, theirs)).Should().BeFalse();
        (await game.ActivateAsync(game.Alice, ability, mine)).Should().BeTrue();
        await game.ResolveAsync();
        Majik.Core.Rules.Protection.IsProtectedFrom(mine, white).Should().BeTrue();
        Majik.Core.Rules.Protection.IsProtectedFrom(mine, green).Should().BeFalse();
        game.Services.Effects.ExpireEndOfTurn();
        Majik.Core.Rules.Protection.IsProtectedFrom(mine, white).Should().BeFalse();
    }

    [Fact]
    public async Task RehomingAPrintedFrameAlsoRebuildsItsOtherActivatedLine()
    {
        using var game = new TestGame();
        var donor = game.Place(game.Alice, "Thornscape Apprentice", ZoneType.Exile);
        var bearer = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var cauldron = game.Place(game.Alice, "Agatha's Soul Cauldron");
        var target = (Permanent)game.Place(game.Bob, "Hill Giant");
        bearer.ClearSummoningSickness();
        var abilities = GrantedActivatedAbilities.For([donor], bearer, game.Alice, cauldron,
            EmbeddedCardRepository.Shared.GetByName).OfType<ActivatedAbility>().ToList();
        abilities.Should().HaveCount(2);
        foreach (var ability in abilities) bearer.AddAbility(ability);
        var tap = abilities.Single(a => a.GrantedFrom!.Text.Contains("Tap target creature", StringComparison.Ordinal));
        game.AddMana(game.Alice, "W");
        (await game.ActivateAsync(game.Alice, tap, target)).Should().BeTrue();
        await game.ResolveAsync();
        bearer.IsTapped.Should().BeTrue();
        target.IsTapped.Should().BeTrue();
    }

    [Fact]
    public async Task VehicleCanPumpBeforeItBecomesACreature()
    {
        using var game = new TestGame();
        var mech = (Permanent)game.Place(game.Alice, "Vibranium Mining Mech");
        game.AddMana(game.Alice, "2");
        (await game.ActivateAsync(game.Alice, Printed(mech, "{2}: This Vehicle gets +1/+0 until end of turn."))).Should().BeTrue();
        await game.ResolveAsync();
        TypeEffects.RegisterLandAnimation(game.Services.Effects, mech, null, 4, 4, false);
        mech.GetEffectivePower().Should().Be(5);
        game.Services.Effects.ExpireEndOfTurn();
        mech.GetEffectivePower().Should().Be(4, "the animation persists after the pump expires");
    }

    private static ActivatedAbility Printed(Permanent source, string line) =>
        source.Abilities.OfType<ActivatedAbility>().Single(a => a.Label == line);
}
