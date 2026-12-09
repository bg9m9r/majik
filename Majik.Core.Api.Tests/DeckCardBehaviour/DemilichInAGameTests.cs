using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>#5200 — Demilich's printed lines in real games, through wire
/// commands.</summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DemilichInAGameTests
{
    private const string Demilich = "Demilich";

    [Fact]
    [Validates(Demilich, 0)]
    public async Task IsAFourBlueSkeletonWizard_4_3_WithNoKeyword()
    {
        var t = LiveTable.Create(new Seat(Hand: [Demilich], Battlefield: Islands(4)), new Seat());
        var card = (Creature)t.In(t.Alice, ZoneType.Hand, Demilich);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)));

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Battlefield);
        card.ManaCost.Should().Be("{U}{U}{U}{U}");
        (card.Power, card.Toughness).Should().Be((4, 3));
        card.Abilities.OfType<Majik.Core.Abilities.KeywordAbility>().Should().BeEmpty("the card prints no keyword");
    }

    [Fact]
    [Validates(Demilich, 1)]
    public async Task CostsOneBlueLess_ForEachInstantOrSorceryCastThisTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Opt", "Shock", Demilich], Battlefield: ["Mountain", .. Islands(3)]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, Demilich);
        var opt = t.In(t.Alice, ZoneType.Hand, "Opt");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        string? offered = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(opt),
            () => LiveTable.Cast(shock),
            () =>
            {
                offered = OptionFor(t, card)?.ManaCost;
                return LiveTable.Cast(card);
            }));

        t.Problems.Should().BeEmpty();
        offered.Should().Be("{U}{U}");
        card.Zone.Should().Be(ZoneType.Battlefield, "the two untapped lands pay what is left");
    }

    [Fact]
    [Validates(Demilich, 1)]
    public async Task CardsInTheGraveyard_ThatWereNotCastThisTurn_ReduceNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Demilich], Battlefield: Islands(3), Graveyard: ["Opt", "Opt", "Opt", "Opt"]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, Demilich);
        var offered = false;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain && p.LegalActions?.CastOptions is { } options)
                offered |= options.Any(o => o.CardInstanceId == card.InstanceId);
            return null;
        });

        offered.Should().BeFalse("three Islands do not pay {U}{U}{U}{U}");
        card.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    [Validates(Demilich, 3)]
    public async Task IsCastFromTheGraveyard_ByExilingFourInstantsAndSorceries()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: Islands(4),
                Graveyard: [Demilich, "Opt", "Opt", "Shock", "Shock", "Grizzly Bears"]),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Graveyard, Demilich);
        t.ChoiceTake = 4;
        CastOptionDto? option = null;

        await t.RunAsync(t.InMain(() =>
        {
            option = OptionFor(t, card);
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option?.Id);
        }));

        t.Problems.Should().BeEmpty();
        option!.Zone.Should().Be("Graveyard");
        option.ManaCost.Should().Be("{U}{U}{U}{U}", "the exile is in addition to the other costs");
        card.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Exile.GetCards().Select(c => c.Name)
            .Should().BeEquivalentTo("Opt", "Opt", "Shock", "Shock");
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Equal("Grizzly Bears");
    }

    [Fact]
    [Validates(Demilich, 3)]
    public async Task IsNotCastFromTheGraveyard_WithThreeInstantsAndSorceries()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: Islands(4), Graveyard: [Demilich, "Opt", "Opt", "Shock", "Grizzly Bears"]),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Graveyard, Demilich);
        var offered = false;

        await t.RunAsync(p =>
        {
            offered |= p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) == true;
            return null;
        });

        offered.Should().BeFalse();
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    // Line 2 is not claimed (no [Validates]): the cast of the copy offers no
    // optional or alternative cost yet (#5211), so the card stays refused.

    [Theory]
    [InlineData("Lightning Bolt")]
    [InlineData("Lava Spike")] // a sorcery: cast in combat all the same (CR 608.2g)
    public async Task Attacking_ExilesTheTarget_AndCastsAPaidCopy(string spell)
    {
        var (t, demilich, target) = Attacking(spell, mountains: 1);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20 - 4 - 3);
        target.Zone.Should().Be(ZoneType.Exile);
        t.In(t.Alice, ZoneType.Battlefield, "Mountain").Should().BeAssignableTo<Land>()
            .Which.IsTapped.Should().BeTrue("the copy's cost is paid");
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty("the copy ceases to exist (CR 704.5e)");
        t.Alice.Zones.Exile.GetCards().Should().Equal(target);
    }

    [Fact]
    public async Task Attacking_TheCopyMayBeLeftUncast()
    {
        var (t, _, target) = Attacking("Lightning Bolt", mountains: 1);
        t.YesNoAnswer = false;

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(16);
        t.Alice.Zones.Exile.GetCards().Should().Equal(target);
    }

    [Fact]
    public async Task Attacking_ACopyThatCannotBePaidFor_IsNotOffered()
    {
        var (t, _, target) = Attacking("Lightning Bolt", mountains: 0);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().NotContain(p => p.ExpectedKinds.Contains(nameof(ChooseManaCommand)));
        t.Bob.LifeTotal.Should().Be(16);
        t.Alice.Zones.Exile.GetCards().Should().Equal(target);
    }

    [Fact]
    public async Task Attacking_WithNoTargetChosen_ExilesNothing()
    {
        var (t, _, target) = Attacking("Lightning Bolt", mountains: 1);
        t.DeclineTargets = true;

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(16);
        target.Zone.Should().Be(ZoneType.Graveyard);
    }

    private static (LiveTable, ICard Demilich, ICard Target) Attacking(string spell, int mountains)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Demilich, .. Enumerable.Repeat("Mountain", mountains)], Graveyard: [spell]),
            new Seat());
        var demilich = t.In(t.Alice, ZoneType.Battlefield, Demilich);
        var target = t.In(t.Alice, ZoneType.Graveyard, spell);
        t.Attack.Add(demilich.InstanceId);
        t.PreferTargets.Add(target.InstanceId);
        t.PreferTargets.Add(t.Bob.Id);
        return (t, demilich, target);
    }

    private static string[] Islands(int count) => [.. Enumerable.Repeat("Island", count)];

    private static CastOptionDto? OptionFor(LiveTable t, ICard card) =>
        t.Prompts.ToArray().Last(p => p.LegalActions?.CastOptions is not null)
            .LegalActions!.CastOptions!.FirstOrDefault(o => o.CardInstanceId == card.InstanceId);
}
