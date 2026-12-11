using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Payments;

/// <summary>
/// CR 107.4h, 106.6 — {S}, {C}, coloured and generic symbols compete for the
/// same mana. The payment is compared with trying every assignment of mana to
/// symbols: a payable cost is never refused and an unpayable one never offered.
/// </summary>
public class SnowPaymentSearchTests
{
    private readonly record struct Unit(ManaColor Color, bool Snow);

    private static readonly ManaColor[] Types = [ManaColor.White, ManaColor.Blue, ManaColor.Colorless];
    private static readonly string[] Symbols = ["{W}", "{U}", "{C}", "{S}", "{1}", "{W/U}", "{2/W}"];

    private static bool Pays(Unit unit, string symbol) => symbol switch
    {
        "{W}" => unit.Color == ManaColor.White,
        "{U}" => unit.Color == ManaColor.Blue,
        "{C}" => unit.Color == ManaColor.Colorless,
        "{S}" => unit.Snow,
        _ => true,
    };

    // Every way to write the cost with no hybrid symbol.
    private static IEnumerable<List<string>> Plain(IReadOnlyList<string> cost)
    {
        IEnumerable<List<string>> ways = [[]];
        foreach (var symbol in cost)
        {
            string[][] halves = symbol switch { "{W/U}" => [["{W}"], ["{U}"]], "{2/W}" => [["{1}", "{1}"], ["{W}"]], _ => [[symbol]] };
            ways = ways.SelectMany(w => halves.Select(h => w.Concat(h).ToList())).ToList();
        }
        return ways;
    }

    private static bool CanAssign(List<Unit> units, List<string> symbols) => symbols.Count == 0
        || units.Where((u, i) => Pays(u, symbols[0]) && units.IndexOf(u) == i)
            .Any(u => { var rest = units.ToList(); rest.Remove(u); return CanAssign(rest, symbols.Skip(1).ToList()); });

    private static ManaCounts Count(IEnumerable<Unit> units) =>
        ManaPool.CountOf(units.Select(u => new ManaUnit(u.Color, default, null, null, ManaDuration.Step) { Snow = u.Snow }));

    private static List<Unit> SomeUnits(System.Random random, int atMost) => Enumerable.Range(0, random.Next(atMost + 1))
        .Select(_ => new Unit(Types[random.Next(Types.Length)], random.Next(2) == 0)).ToList();

    private static List<string> SomeCost(System.Random random) =>
        Enumerable.Range(0, 1 + random.Next(4)).Select(_ => Symbols[random.Next(Symbols.Length)]).ToList();

    // A cost writes its generic mana as one number.
    private static ManaCost CostOf(List<string> symbols) => ManaCost.Parse(
        $"{{{symbols.Count(s => s == "{1}")}}}" + string.Concat(symbols.Where(s => s != "{1}")));

    [Fact]
    public void FloatingMana_PaysExactlyWhatSomeAssignmentPays()
    {
        var random = new System.Random(5451);
        for (var i = 0; i < 4000; i++)
        {
            var units = SomeUnits(random, 6);
            var symbols = SomeCost(random);
            var cost = CostOf(symbols);
            var pool = Count(units);
            var expected = Plain(symbols).Any(plain => CanAssign(units, plain));

            pool.CanPay(cost).Should().Be(expected, $"{cost.ToBraceString()} from {string.Join(' ', units)}");
            if (!expected) continue;
            var left = pool.Pay(cost).NewPool;
            var spent = units.ToList();
            foreach (var type in Types)
                foreach (var snow in new[] { true, false })
                    for (var n = 0; n < (snow ? left.Snow(type) : left[type] - left.Snow(type)); n++)
                        spent.Remove(new Unit(type, snow)).Should().BeTrue("the mana left was there");
            Plain(symbols).Any(plain => plain.Count == spent.Count && CanAssign(spent, plain))
                .Should().BeTrue($"{string.Join(' ', spent)} is what paid {cost.ToBraceString()}");
        }
    }

    [Fact]
    public void TheSearch_FindsAPayment_WheneverSomeChoiceOfSourcesPays_WithTheFewest()
    {
        var random = new System.Random(5452);
        for (var i = 0; i < 4000; i++)
        {
            var pool = SomeUnits(random, 2);
            var sources = Enumerable.Range(0, random.Next(5)).Select(_ => Enumerable.Range(0, 1 + random.Next(2))
                .Select(_ => SomeUnits(random, 2)).Where(o => o.Count > 0).ToList()).Where(s => s.Count > 0).ToList();
            var symbols = SomeCost(random);
            var cost = CostOf(symbols);
            var ways = Plain(symbols).ToList();

            int? fewest = null;
            void Try(int source, int used, List<Unit> mana)
            {
                if (used >= (fewest ?? int.MaxValue)) return;
                if (ways.Any(w => CanAssign(mana, w))) { fewest = used; return; }
                if (source == sources.Count) return;
                Try(source + 1, used, mana);
                foreach (var output in sources[source]) Try(source + 1, used + 1, mana.Concat(output).ToList());
            }
            Try(0, 0, pool);

            var outputs = sources.Select(s => s.Select(Count).ToArray()).ToArray();
            var found = cost.HybridResolutions()
                .Select(plain => ManaPaymentResolver.SearchPayment(outputs, Count(pool), plain))
                .Where(f => f is not null).Select(f => (int?)f!.Count(choice => choice >= 0)).Min();

            found.Should().Be(fewest, $"{cost.ToBraceString()} from [{string.Join(' ', pool)}] and "
                + string.Join(" | ", sources.Select(s => string.Join(" or ", s.Select(o => string.Join('+', o))))));
        }
    }

    [Theory]
    [InlineData("{S}", true, "Forest", "Arcum's Astrolabe")]                     // the Astrolabe is snow: it turns the Forest's mana into snow mana
    [InlineData("{S}{S}", false, "Forest", "Arcum's Astrolabe")]
    [InlineData("{W}{S}", true, "Forest", "Snow-Covered Forest", "Arcum's Astrolabe")]
    [InlineData("{W}{G}{S}", false, "Forest", "Snow-Covered Forest", "Arcum's Astrolabe")]
    [InlineData("{S}", false, "Snow-Covered Forest", "Arcum's Astrolabe", "Azorius Signet", "Tapped")]
    [InlineData("{W}{U}", true, "Snow-Covered Forest", "Azorius Signet")]
    [InlineData("{W}{S}", false, "Snow-Covered Forest", "Azorius Signet")]       // the Signet isn't snow: what it makes isn't either
    [InlineData("{W}{U}{S}", true, "Snow-Covered Forest", "Forest", "Azorius Signet")]
    public async Task AFilter_MakesSnowManaOnlyIfItIsSnow(string cost, bool payable, params string[] sources)
    {
        using var game = new TestGame();
        foreach (var name in sources.Where(n => n != "Tapped"))
        {
            var source = (Permanent)game.Place(game.Alice, name);
            if (sources.Contains("Tapped") && name != "Azorius Signet") source.Tap();
        }
        var probe = game.Place(game.Alice, "Faceless Haven");
        ((Permanent)probe).Tap();
        var context = PaymentContext.For(game.Alice);
        var total = TotalCost.OfMana(ManaCost.Parse(cost), ManaSpendContext.ForAbilityCost(probe));

        Payment.IsPayable(total, context).Should().Be(payable);
        var plan = Payment.Propose(total, context);
        (plan is not null).Should().Be(payable);
        if (plan is null) return;
        (await Payment.ExecuteAsync(total, plan, context)).Paid.Should().BeTrue();
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public void RestrictedMana_SnowAndColour_AreChosenTogether()
    {
        using var game = new TestGame();
        var creature = game.Place(game.Alice, "Arcum's Astrolabe", ZoneType.Hand);
        var spend = ManaSpendContext.ForProspectiveCast(creature, game.Alice);
        var here = new SpendRestriction("artifact spells", _ => true);
        var elsewhere = new SpendRestriction("other spells", _ => false);
        var random = new System.Random(5553);
        for (var i = 0; i < 3000; i++)
        {
            var units = SomeUnits(random, 6);
            var pool = ManaPool.Empty.Add(units.Select(u => new ManaUnit(u.Color, default, random.Next(2) == 0 ? here : null, null,
                    random.Next(3) == 0 ? ManaDuration.Combat : ManaDuration.Step) { Snow = u.Snow })
                .Concat(SomeUnits(random, 3).Select(u => new ManaUnit(u.Color, default, elsewhere, null, ManaDuration.Step) { Snow = u.Snow })).ToList());
            var symbols = SomeCost(random);
            var cost = CostOf(symbols);
            var expected = Plain(symbols).Any(plain => CanAssign(units, plain));

            var chosen = ManaUnitSelection.Select(pool, cost, spend);

            (chosen is not null).Should().Be(expected, $"{cost.ToBraceString()} from {string.Join(' ', units)}");
            if (chosen is null) continue;
            chosen.Should().NotContain(u => u.Restriction == elsewhere);
            var spent = chosen.Select(u => new Unit(u.Color, u.Snow)).ToList();
            Plain(symbols).Any(plain => plain.Count == spent.Count && CanAssign(spent, plain)).Should().BeTrue();
        }
    }
}
