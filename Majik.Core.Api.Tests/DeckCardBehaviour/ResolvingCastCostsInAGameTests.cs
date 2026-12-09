using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Game.Casting;
using Majik.Core.Game.Offering;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5211 — a cast an effect makes while it resolves takes the same steps as any
/// cast (CR 601.2b-h): the player announces a kicker, an alternative cost or a
/// split card's half, through wire commands. A cast without paying the mana cost
/// takes no other alternative cost (CR 118.9a).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ResolvingCastCostsInAGameTests
{
    private const string Demilich = "Demilich";

    [Theory]
    [Validates(Demilich, 2)]
    [InlineData(1, 8, 2)] // kicked: {G} and the kicker's {G}; +4/+4
    [InlineData(0, 4, 1)]
    public async Task Demilich_TheCopyIsKickedOrNot(int way, int damage, int landsTapped)
    {
        var t = Attacking("Vines of Vastwood", Lands("Forest", 2));
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, Demilich).InstanceId);
        t.ModeAnswer = way;

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        Ways(t).Should().HaveCount(2).And.Contain(w => w.Contains("kicked"));
        t.Bob.LifeTotal.Should().Be(20 - damage);
        Tapped(t, "Forest").Should().Be(landsTapped);
    }

    [Fact]
    [Validates(Demilich, 2)]
    public async Task Demilich_AKickerThatCannotBePaid_IsNotAsked()
    {
        var t = Attacking("Vines of Vastwood", Lands("Forest", 1));
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, Demilich).InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        Ways(t).Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(16);
        Tapped(t, "Forest").Should().Be(1);
    }

    [Fact]
    [Validates(Demilich, 2)]
    public async Task Demilich_TheCopyIsPaidWithDelve()
    {
        var t = Attacking("Treasure Cruise", Lands("Island", 1), graveyard: Lands("Grizzly Bears", 7));
        t.ChoiceTake = 7;

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(3);
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty("delve exiled the seven cards (CR 702.66a)");
        Tapped(t, "Island").Should().Be(1);
    }

    [Fact]
    [Validates(Demilich, 2)]
    public async Task Demilich_ASplitCardCopyIsCastAsEitherHalf()
    {
        var t = Attacking("Wear // Tear", Lands("Plains", 1), bob: ["Glorious Anthem"]);
        var anthem = t.In(t.Bob, ZoneType.Battlefield, "Glorious Anthem");
        t.PreferTargets.Add(anthem.InstanceId);
        t.ModeAnswer = 0;
        t.Observe = p =>
        {
            if (p.ModeOptions?.FirstOrDefault(m => m.Text.Contains("Tear")) is { } tear) t.ModeAnswer = tear.Index;
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        anthem.Zone.Should().Be(ZoneType.Graveyard, "Tear destroys an enchantment (CR 709.3)");
        Tapped(t, "Plains").Should().Be(1);
    }

    [Theory]
    [InlineData(1, 6, 5)] // kicked: the elf's four lands and the kicker's {G}
    [InlineData(0, 2, 4)]
    public async Task Cascade_TheHitIsKickedOrNot(int way, int power, int landsTapped)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bloodbraid Elf"],
                Battlefield: ["Grizzly Bears", .. Lands("Mountain", 2), .. Lands("Forest", 3)],
                Library: ["Vines of Vastwood"]),
            new Seat());
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        t.ModeAnswer = way;
        var cast = CastTheElf(t);
        var seen = 0;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) seen = Math.Max(seen, bears.Power);
            return cast(p);
        });

        t.Problems.Should().BeEmpty();
        seen.Should().Be(power);
        (Tapped(t, "Mountain") + Tapped(t, "Forest")).Should().Be(landsTapped);
    }

    [Fact]
    public async Task Cascade_TakesNoOtherAlternativeCost()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock", "Bloodbraid Elf"], Battlefield: [.. Lands("Mountain", 4), .. Lands("Forest", 2)],
                Library: ["Skewer the Critics"]),
            new Seat());
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var elf = t.In(t.Alice, ZoneType.Hand, "Bloodbraid Elf");

        // Bob has lost life, so spectacle would be open to a cast with priority.
        await t.RunAsync(t.InMain(() => LiveTable.Cast(shock), () => LiveTable.Cast(elf)));

        t.Problems.Should().BeEmpty();
        Ways(t).Should().BeEmpty("a free cast takes no spectacle cost (CR 118.9a)");
        t.Bob.LifeTotal.Should().Be(20 - 2 - 3);
        (Tapped(t, "Mountain") + Tapped(t, "Forest")).Should().Be(5, "Shock and the elf, nothing for Skewer");
    }

    [Fact]
    public async Task Cascade_TheHitMayBeCastAsItsAdventure()
    {
        var t = Cascading("Bonecrusher Giant", [.. Lands("Mountain", 2), .. Lands("Forest", 2)]);
        var giant = t.In(t.Alice, ZoneType.Library, "Bonecrusher Giant");
        t.PreferTargets.Add(t.Bob.Id);
        t.ModeAnswer = 1;

        await t.RunAsync(CastTheElf(t));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18, "Stomp deals 2");
        giant.Zone.Should().Be(ZoneType.Exile, "the adventure's card is exiled (CR 715.3d)");
    }

    [Fact]
    public async Task Cascade_TheHitMayBeCastAsItsRightHalf()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bloodbraid Elf"], Battlefield: [.. Lands("Mountain", 2), .. Lands("Forest", 2)],
                Library: ["Wear // Tear"]),
            new Seat(Battlefield: ["Glorious Anthem"]));
        var anthem = t.In(t.Bob, ZoneType.Battlefield, "Glorious Anthem");
        t.PreferTargets.Add(anthem.InstanceId);
        t.Observe = p =>
        {
            if (p.ModeOptions?.FirstOrDefault(m => m.Text.Contains("Tear")) is { } tear) t.ModeAnswer = tear.Index;
        };

        await t.RunAsync(CastTheElf(t));

        t.Problems.Should().BeEmpty();
        anthem.Zone.Should().Be(ZoneType.Graveyard, "Tear is cast for nothing (CR 118.9, 709.3)");
        (Tapped(t, "Mountain") + Tapped(t, "Forest")).Should().Be(4);
    }

    [Fact]
    public void AFreeCast_IsRefusedAnotherAlternativeCost()
    {
        var t = LiveTable.Create(new Seat(Graveyard: ["Skewer the Critics"]), new Seat());
        var spectacle = new CastProposal
        {
            Caster = t.Alice,
            Card = t.In(t.Alice, ZoneType.Graveyard, "Skewer the Critics"),
            Definition = SpellDefinition.Vanilla(_ => []),
            Alternative = new SpectacleAlternativeCost(ManaCost.Parse("{R}"), [t.Bob]),
            WhileResolving = true,
        };

        CastCosts.WhyNot(spectacle, Context(t), out _).Should().BeNull("a cast that pays may pay spectacle");
        CastCosts.WhyNot(spectacle with { WithoutPayingManaCost = true }, Context(t), out _)
            .Should().Contain("CR 118.9a");
    }

    /// <summary>CR 702.85a — the face cast must be below the limit too.</summary>
    [Theory]
    [InlineData(3, 1)]
    [InlineData(2, 0)]
    public void AManaValueLimit_BindsTheFaceCast(int below, int ways)
    {
        var t = LiveTable.Create(new Seat(Graveyard: ["Bonecrusher Giant"]), new Seat());

        ResolvingCasts.Ways(t.In(t.Alice, ZoneType.Graveyard, "Bonecrusher Giant"), t.Alice,
                EffectCast.WithoutPaying(below), Context(t), layers: null, out _)
            .Count(w => w.Kind == CastOptions.AdventureKind).Should().Be(ways, "Stomp's mana value is 2");
    }

    private static GameContext Context(LiveTable t) =>
        new(t.Alice, [t.Alice, t.Bob], t.Alice, 1, StepStateType.PreCombatMain, t.Facade.LiveStack);

    private static LiveTable Attacking(string spell, string[] lands, string[]? graveyard = null, string[]? bob = null)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Demilich, .. lands], Graveyard: [spell, .. graveyard ?? []]),
            new Seat(Battlefield: bob));
        var target = t.In(t.Alice, ZoneType.Graveyard, spell);
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, Demilich).InstanceId);
        t.PreferTargets.Add(target.InstanceId);
        t.PreferTargets.Add(t.Bob.Id);
        return t;
    }

    private static LiveTable Cascading(string hit, string[] lands)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Bloodbraid Elf"], Battlefield: lands, Library: [hit]), new Seat());
        t.PreferTargets.Add(t.Bob.Id);
        return t;
    }

    private static Func<PromptDto, GameCommand?> CastTheElf(LiveTable t)
    {
        var elf = t.In(t.Alice, ZoneType.Hand, "Bloodbraid Elf");
        return t.InMain(() => LiveTable.Cast(elf));
    }

    /// <summary>The ways the cast was asked among; none when none was asked.</summary>
    private static IReadOnlyList<string> Ways(LiveTable t) =>
        t.Prompts.ToArray().FirstOrDefault(p => p.ModeOptions is not null)?.ModeOptions!.Select(m => m.Text).ToList()
        ?? [];

    private static int Tapped(LiveTable t, string name) =>
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == name && ((Permanent)c).IsTapped);

    private static string[] Lands(string name, int count) => [.. Enumerable.Repeat(name, count)];
}
