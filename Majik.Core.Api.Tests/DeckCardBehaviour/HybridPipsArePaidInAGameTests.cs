using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3718 — a hybrid pip is paid by one mana of one of its halves (CR 107.4e,
/// 601.2g-h). Before, the pool, auto-pay and named sources ignored hybrid
/// pips: one Forest cast Kitchen Finks and Wastes cast Fulminator Mage.
/// Real games through <see cref="GameFacade"/> with deck-built cards, plus a
/// guard over every implemented card with a hybrid pip.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class HybridPipsArePaidInAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Fact]
    public async Task KitchenFinks_WithOneGreenOrWhiteSource_IsNotCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Kitchen Finks" }, Battlefield: new[] { "Forest", "Mountain", "Island" }),
            new Seat());
        var finks = t.In(t.Alice, ZoneType.Hand, "Kitchen Finks");
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { forest.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(finks)), maxTurns: 1);

        finks.Zone.Should().Be(ZoneType.Hand, "{1}{G/W}{G/W} needs two mana that are green or white");
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KitchenFinks_WithAForestAndAPlains_TapsThreeLands(bool nameSources)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Kitchen Finks" }, Battlefield: new[] { "Forest", "Plains", "Mountain", "Island" }),
            new Seat());
        var finks = t.In(t.Alice, ZoneType.Hand, "Kitchen Finks");
        var lands = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();
        if (nameSources)
        {
            var named = new[] { "Forest", "Plains", "Mountain" }
                .Select(n => t.In(t.Alice, ZoneType.Battlefield, n).InstanceId).ToList();
            t.ManaAnswer = _ => new ChooseManaCommand(named);
        }

        await t.RunAsync(t.InMain(() => LiveTable.Cast(finks)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        finks.Zone.Should().Be(ZoneType.Battlefield);
        lands.Count(l => l.IsTapped).Should().Be(3, "lands tapped equals Kitchen Finks's mana value");
        lands.Single(l => l.Name == "Forest").IsTapped.Should().BeTrue();
        lands.Single(l => l.Name == "Plains").IsTapped.Should().BeTrue();
    }

    [Fact]
    public async Task FulminatorMage_WithOnlyWastes_IsNotCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Fulminator Mage" }, Battlefield: new[] { "Wastes", "Wastes", "Wastes" }),
            new Seat(Wastes: 21));
        var mage = t.In(t.Alice, ZoneType.Hand, "Fulminator Mage");
        var wastes = t.Alice.Zones.Battlefield.GetCards().Select(c => c.InstanceId).ToList();
        t.ManaAnswer = _ => new ChooseManaCommand(wastes);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), maxTurns: 1);

        mage.Zone.Should().Be(ZoneType.Hand, "{1}{B/R}{B/R} needs two mana that are black or red");
    }

    [Fact]
    public async Task Manamorphose_AutoPaid_TapsTwoLands_OneOfThemRedOrGreen()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Manamorphose" }, Battlefield: new[] { "Island", "Mountain", "Island" }),
            new Seat());
        var morph = t.In(t.Alice, ZoneType.Hand, "Manamorphose");
        var lands = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();

        await t.RunAsync(t.InMain(() => LiveTable.Cast(morph)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        morph.Zone.Should().Be(ZoneType.Graveyard);
        lands.Count(l => l.IsTapped).Should().Be(2, "lands tapped equals {1}{R/G}'s mana value");
        lands.Single(l => l.Name == "Mountain").IsTapped.Should().BeTrue("only the Mountain pays {R/G}");
    }

    [Fact]
    public async Task Vibrance_EvokedWithTwoMountains_DealsThreeDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Vibrance" }, Battlefield: new[] { "Mountain", "Mountain" }),
            new Seat());
        var vibrance = t.In(t.Alice, ZoneType.Hand, "Vibrance");

        await t.RunAsync(t.InMain(() => Evoke(vibrance)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped).Should().Be(2);
        t.Bob.LifeTotal.Should().Be(17, "{R}{R} was spent on the evoke cost {R/G}{R/G}");
    }

    [Fact]
    public async Task Vibrance_EvokedWithAMountainAndAForest_DealsNoDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Vibrance" }, Battlefield: new[] { "Mountain", "Forest" }),
            new Seat());
        var vibrance = t.In(t.Alice, ZoneType.Hand, "Vibrance");

        await t.RunAsync(t.InMain(() => Evoke(vibrance)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped).Should().Be(2);
        t.Bob.LifeTotal.Should().Be(20, "only one {R} was spent");
    }

    // ── Activated abilities: the same pip rule (Figure of Destiny) ─────────

    [Theory]
    [InlineData("Mountain")]
    [InlineData("Plains")]
    public async Task FigureOfDestiny_ActivatedForRW_WithEitherHalf_BecomesTwoTwo(string land)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Figure of Destiny", land, "Island" }),
            new Seat());
        var figure = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Figure of Destiny");
        var activated = false;

        await t.RunAsync(t.InMain(() => activated ? null : Activate(figure, "{R/W}", () => activated = true)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Facade.ContinuousEffects.Compute(figure).Power.Should().Be(2, "{R/W} was paid and the ability resolved");
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, land)).IsTapped.Should().BeTrue($"the {land} pays {{R/W}}");
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Island")).IsTapped.Should().BeFalse("an Island pays neither half");
    }

    [Fact]
    public async Task FigureOfDestiny_ActivatedWithOnlyIslands_IsRefusedWithAReason()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Figure of Destiny", "Island", "Island" }),
            new Seat());
        var figure = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Figure of Destiny");
        var tried = false;

        await t.RunAsync(t.InMain(() => tried ? null : Activate(figure, "{R/W}", () => tried = true)), maxTurns: 1);

        tried.Should().BeTrue();
        t.Facade.ContinuousEffects.Compute(figure).Power.Should().Be(1, "nothing was paid, so nothing resolved");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(p => !p.IsTapped);
        var reasons = t.Problems.Concat(t.Prompts.Select(p => p.Notice).OfType<string>()).ToList();
        reasons.Should().Contain(r => r.Contains("Figure of Destiny") || r.Contains("activate", StringComparison.OrdinalIgnoreCase),
            "a refused activation says why");
    }

    [Theory]
    [InlineData(new[] { "Mountain", "Plains", "Mountain", "Island" }, true)]
    [InlineData(new[] { "Mountain", "Plains", "Island", "Island" }, false)]
    public async Task FigureOfDestiny_ThreePipAbility_NeedsThreeRedOrWhiteSources(string[] lands, bool paid)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Figure of Destiny" }.Concat(lands).ToArray()),
            new Seat());
        var figure = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Figure of Destiny");
        var tried = false;

        await t.RunAsync(t.InMain(() => tried ? null : Activate(figure, "{R/W}{R/W}{R/W}", () => tried = true)), maxTurns: 1);

        tried.Should().BeTrue();
        var tapped = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsTapped).ToList();
        if (paid)
        {
            tapped.Should().HaveCount(3, "lands tapped equals the cost's mana value");
            tapped.Should().NotContain(p => p.Name == "Island");
        }
        else
        {
            tapped.Should().BeEmpty("two red or white sources cannot pay three {R/W} pips");
        }
    }

    private static ActivateAbilityCommand Activate(Creature card, string cost, Action onSend)
    {
        var ability = card.EffectiveAbilities.OfType<Majik.Core.Abilities.IActivatedAbility>()
            .First(a => a is not Majik.Core.Abilities.IManaAbility
                && a.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Any(c => c.Cost.ToBraceString() == cost));
        onSend();
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static CastSpellCommand Evoke(ICard card) =>
        new(card.InstanceId, Array.Empty<Guid>(), null, null, CastOptions.EvokeId);

    /// <summary>
    /// CR 107.4e — a {2/W} pip is paid by one {W}: three Plains, or a Plains
    /// and four Wastes, can cast Spectral Procession, so the cast is offered
    /// (the client builds its buttons from the offer). Five Wastes cannot.
    /// Reaper King ({2/W}{2/U}{2/B}{2/R}{2/G}) is offered with one land of each
    /// colour, and not with nine Wastes.
    /// </summary>
    [Theory]
    [InlineData("Spectral Procession", new[] { "Plains", "Plains", "Plains" }, true)]
    [InlineData("Spectral Procession", new[] { "Plains", "Wastes", "Wastes", "Wastes", "Wastes" }, true)]
    [InlineData("Spectral Procession", new[] { "Wastes", "Wastes", "Wastes", "Wastes", "Wastes" }, false)]
    [InlineData("Reaper King", new[] { "Plains", "Island", "Swamp", "Mountain", "Forest" }, true)]
    [InlineData("Reaper King", new[] { "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes" }, false)]
    public async Task TwoOrColourPips_AreOffered_WhenTheCheaperHalfsCanPay(string name, string[] lands, bool castable)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { name }, Battlefield: lands), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, name);
        bool? offered = null;

        await t.RunAsync(p =>
        {
            if (offered != null || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            offered = p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) == true;
            return offered == true ? LiveTable.Cast(card) : null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        offered.Should().Be(castable, $"{string.Join(", ", lands)} {(castable ? "can" : "cannot")} pay {name}");
        card.Zone.Should().Be(castable ? (name == "Reaper King" ? ZoneType.Battlefield : ZoneType.Graveyard) : ZoneType.Hand,
            "what is offered is cast and resolves");
        if (castable && name == "Spectral Procession")
            t.Alice.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsToken: true }).Should().Be(3);
    }

    // ── Class guard: every implemented card with a hybrid pip ──────────────

    /// <summary>A hybrid symbol ({R/G}, {2/W}); not a Phyrexian one ({B/P}).</summary>
    private static readonly System.Text.RegularExpressions.Regex Hybrid = new(@"\{[^}/]+/[^}P]+\}");

    /// <summary>Each face of an implemented card whose cost has a hybrid pip
    /// (a split card's halves are separate costs).</summary>
    public static TheoryData<string, string> HybridCards()
    {
        var data = new TheoryData<string, string>();
        foreach (var card in Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
                     .Where(c => c.IsImplemented && c.ManaCost != null).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            foreach (var face in card.ManaCost!.Split(" // ").Distinct().Where(f => Hybrid.IsMatch(f) && !f.Contains("/P")))
                data.Add(card.Name, face);
        }
        return data;
    }

    /// <summary>CR 107.4e — paid with one mana of a half per hybrid pip, the
    /// cost takes exactly its mana value from the pool when the halves'
    /// colours are there, and nothing that is neither half pays a hybrid pip.</summary>
    [Theory]
    [MemberData(nameof(HybridCards))]
    public void EveryHybridCost_IsPaidByItsHalves_AndOnlyByThem(string name, string printed)
    {
        var cost = ManaCost.Parse(printed);
        cost.HybridPips.Should().NotBeEmpty(name);

        // One mana of each hybrid pip's first half, plus the plain pips.
        var exact = Plain(cost).Add(Halves(cost, first: true));
        var (left, paid) = exact.Pay(cost);
        paid.Should().BeTrue($"{cost} is paid by its first halves");
        left.Total.Should().Be(0, "the payment takes exactly the mana value");

        var second = Plain(cost).Add(Halves(cost, first: false));
        second.CanPay(cost).Should().BeTrue($"{cost} is paid by its second halves");

        // Plenty of mana, none of it a half of any hybrid pip (generic halves aside).
        var off = Plain(cost).Add(Off(cost));
        off.CanPay(cost).Should().Be(cost.HybridPips.All(h => h.GenericAlternative > 0),
            "a hybrid pip is never paid by mana of neither half");
    }

    private static ManaPool Plain(ManaCost cost) =>
        ManaPool.Empty.AddColored(cost.White, cost.Blue, cost.Black, cost.Red, cost.Green,
            generic: cost.Generic - cost.Colorless, colorless: cost.Colorless);

    private static ManaCost Halves(ManaCost cost, bool first)
    {
        int w = 0, u = 0, b = 0, r = 0, g = 0, generic = 0;
        foreach (var h in cost.HybridPips)
        {
            var half = first ? h.Color1 : h.Color2;
            switch (half)
            {
                case ManaColor.White: w++; break;
                case ManaColor.Blue: u++; break;
                case ManaColor.Black: b++; break;
                case ManaColor.Red: r++; break;
                case ManaColor.Green: g++; break;
                default: generic += Math.Max(1, h.GenericAlternative); break;
            }
        }
        return ManaCost.Parse($"{generic}{new string('W', w)}{new string('U', u)}{new string('B', b)}{new string('R', r)}{new string('G', g)}");
    }

    private static ManaCost Off(ManaCost cost)
    {
        var used = cost.HybridPips.SelectMany(h => new[] { h.Color1, h.Color2 }).ToHashSet();
        var off = new[] { ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green }
            .Where(c => !used.Contains(c)).ToList();
        var n = cost.HybridPips.Sum(h => Math.Max(1, h.GenericAlternative)) * 2;
        var letters = string.Concat(Enumerable.Range(0, n).Select(i => off.Count == 0 ? "" : off[i % off.Count] switch
        {
            ManaColor.White => "W", ManaColor.Blue => "U", ManaColor.Black => "B", ManaColor.Red => "R", _ => "G",
        }));
        return ManaCost.Parse(letters);
    }
}
