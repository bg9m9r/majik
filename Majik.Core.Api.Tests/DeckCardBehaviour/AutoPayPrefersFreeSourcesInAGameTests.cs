using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Mana;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4075 — auto-pay (an empty mana answer, and the bot, which answers the
/// same way) never pays a cost beyond tapping (life, damage, mana) when free
/// sources pay. It used to take the sources in battlefield order: Sunbaked
/// Canyon's life before a Mountain. When it must use such a source, the prompt
/// says so before anything is paid.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class AutoPayPrefersFreeSourcesInAGameTests(ITestOutputHelper output)
{
    private static async Task<(LiveTable T, ICard Spell, IReadOnlyList<string>? Notice)> Cast(string spell, string[] lands,
        ZoneType resolvesTo = ZoneType.Graveyard)
    {
        var t = LiveTable.Create(new Seat(Hand: [spell], Battlefield: lands), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        t.PreferTargets.Add(t.Bob.Id);
        IReadOnlyList<string>? notice = null;
        t.ManaAnswer = p => { notice = p.ManaPayment?.AutoPayCosts; return null; }; // auto-pay
        await t.RunAsync(t.InMain(() => LiveTable.Cast(card), () => null));
        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(resolvesTo, $"{spell} was cast and resolved");
        return (t, card, notice);
    }

    private static bool Tapped(LiveTable t, string name) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == name).All(p => p.IsTapped);

    [Theory]
    [InlineData("Sunbaked Canyon", true)]
    [InlineData("Sunbaked Canyon", false)]
    [InlineData("Mana Confluence", true)]
    [InlineData("Mana Confluence", false)]
    [InlineData("Talisman of Indulgence", true)]
    [InlineData("Talisman of Indulgence", false)]
    [InlineData("Fiery Islet", true)]
    [InlineData("Fiery Islet", false)]
    // #4131 review (6): a source that deals damage to its controller.
    [InlineData("Battlefield Forge", true)]
    [InlineData("Battlefield Forge", false)]
    [InlineData("Barbarian Ring", true)]
    [InlineData("Barbarian Ring", false)]
    public async Task Burn_LightningBolt_AutoPay_TapsTheMountain_NotTheSourceThatCostsLife(string costly, bool costlyFirst)
    {
        var (t, _, notice) = await Cast("Lightning Bolt", costlyFirst ? [costly, "Mountain"] : ["Mountain", costly]);

        t.Alice.LifeTotal.Should().Be(20, $"the Mountain pays {{R}}; {costly} is not used");
        Tapped(t, "Mountain").Should().BeTrue();
        Tapped(t, costly).Should().BeFalse($"{costly} costs life or deals damage and a free source paid");
        t.Bob.LifeTotal.Should().Be(17);
        notice.Should().BeEmpty("auto-pay uses only free sources, so the prompt announces no cost");
    }

    /// <summary>#4075 review D1 — when the free sources cannot pay everything,
    /// auto-pay uses as few sources with a cost as it can, the cheapest first
    /// (ManaPaymentResolver.CostRank): Ash Zealot's {R}{R} with Sunbaked
    /// Canyon, Mana Confluence and a Mountain taps the Mountain and one of the
    /// two, paying 1 life (it paid 2, tapping both).</summary>
    [Theory]
    [InlineData("Sunbaked Canyon|Mana Confluence|Mountain")]
    [InlineData("Mountain|Mana Confluence|Sunbaked Canyon")]
    [InlineData("Talisman of Indulgence|Sunbaked Canyon|Mana Confluence|Mountain")]
    public async Task AshZealot_RR_FreeSourcesShort_PaysOneLife_NotTwo(string lands)
    {
        var (t, _, notice) = await Cast("Ash Zealot", lands.Split('|'), ZoneType.Battlefield);

        t.Alice.LifeTotal.Should().Be(19, "the Mountain and one source with a cost pay {R}{R}");
        Tapped(t, "Mountain").Should().BeTrue();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.Name != "Mountain" && p.IsTapped)
            .Should().Be(1, "only one source with a cost is used");
        notice.Should().ContainSingle("the prompt announces the one cost it pays");
    }

    /// <summary>#4105 review D2 — a source with a free ability is ranked by its
    /// cheapest COSTED ability: Talisman of Indulgence (free {C}, and {B} or
    /// {R} for 1 damage) used to sort as free, ahead of every life source. For
    /// {R}{R} with one Mountain, Sunbaked Canyon's 1 life (CostRank 101) is
    /// used before the Talisman's 1 damage (201).</summary>
    [Theory]
    [InlineData("Talisman of Indulgence|Sunbaked Canyon|Mountain")]
    [InlineData("Sunbaked Canyon|Talisman of Indulgence|Mountain")]
    [InlineData("Mountain|Talisman of Indulgence|Sunbaked Canyon")]
    public async Task AshZealot_RR_OneMountain_PaysCanyonsLife_NotTheTalismansDamage(string lands)
    {
        var (t, _, notice) = await Cast("Ash Zealot", lands.Split('|'), ZoneType.Battlefield);

        t.Alice.LifeTotal.Should().Be(19);
        Tapped(t, "Mountain").Should().BeTrue();
        Tapped(t, "Sunbaked Canyon").Should().BeTrue("1 life ranks before 1 damage");
        Tapped(t, "Talisman of Indulgence").Should().BeFalse("its free {C} does not make it a free source of {R}");
        notice.Should().ContainSingle();
    }

    // Barbarian Ring and the painlands deal no damage in a game yet (#4073:
    // lands are built by the oracle binders, which drop the rider), so their
    // mana abilities are free today. Once #4073 declares the damage
    // (ManaAbilityCosts.DealsDamage), this rule and the guard below cover them.
    [Fact]
    public async Task Burn_LightningHelix_SacredFoundryAndMountain_NotSunbakedCanyon()
    {
        var (t, _, notice) = await Cast("Lightning Helix", ["Sunbaked Canyon", "Sacred Foundry", "Mountain"]);

        t.Bob.LifeTotal.Should().Be(17, "Helix hits Bob");
        // 20 while Helix's life gain is missing in a game (#4002), 23 after: never 19.
        t.Alice.LifeTotal.Should().BeOneOf([20, 23], "no life is paid for Sunbaked Canyon");
        Tapped(t, "Sunbaked Canyon").Should().BeFalse();
        Tapped(t, "Sacred Foundry").Should().BeTrue();
        Tapped(t, "Mountain").Should().BeTrue();
        notice.Should().BeEmpty();
    }

    [Fact]
    public async Task Burn_LightningHelix_PaidByMountainAndPlains_NotSunbakedCanyon()
    {
        var (t, _, _) = await Cast("Lightning Helix", ["Sunbaked Canyon", "Mountain", "Plains"]);

        t.Bob.LifeTotal.Should().Be(17, "Helix hits Bob");
        // 20 while Helix's life gain is missing in a game (#4002), 23 after: never 19.
        t.Alice.LifeTotal.Should().BeOneOf([20, 23], "no life is paid for Sunbaked Canyon");
        Tapped(t, "Sunbaked Canyon").Should().BeFalse();
        Tapped(t, "Mountain").Should().BeTrue();
        Tapped(t, "Plains").Should().BeTrue();
    }

    [Fact]
    public async Task Burn_LightningBolt_OnlySunbakedCanyon_PaysTheLife_AndThePromptSaysSoFirst()
    {
        var (t, _, notice) = await Cast("Lightning Bolt", ["Sunbaked Canyon", "Plains"]);

        t.Alice.LifeTotal.Should().Be(19, "only Sunbaked Canyon makes {R}: it pays 1 life");
        notice.Should().Equal(["Auto-pay will pay 1 life for Sunbaked Canyon"]);
    }

    [Fact]
    public async Task ASignetsManaCost_IsNotPaid_WhenALandPays()
    {
        var (t, _, _) = await Cast("Lightning Bolt", ["Rakdos Signet", "Mountain", "Swamp"]);

        Tapped(t, "Mountain").Should().BeTrue();
        Tapped(t, "Rakdos Signet").Should().BeFalse("the Signet's {1} is a cost; the Mountain pays for free");
        Tapped(t, "Swamp").Should().BeFalse();
    }

    private static readonly Regex MakesMana = new(@"\bAdd\s+(?:\{|one\s+mana|mana)", RegexOptions.IgnoreCase);

    private static readonly string[] Free = ["Plains", "Island", "Swamp", "Mountain", "Forest", "Wastes"];

    /// <summary>
    /// The class guard: every implemented permanent with a mana ability that
    /// costs something beyond tapping (life, damage, mana, other) is put on
    /// the battlefield first, before one free basic of each colour and a
    /// Wastes; auto-pay for each single mana ({W} ... {C}, {1}) never pays its
    /// cost (it may use a free ability of the same source).
    /// </summary>
    [Fact]
    public void EveryManaSourceWithACost_IsNotSelected_WhenAFreeSourcePays()
    {
        var repo = new EmbeddedCardRepository();
        var names = repo.Search(null, implementedOnly: true, limit: 100_000)
            .Where(e => !e.TypeLine.Contains("Instant", StringComparison.Ordinal) && !e.TypeLine.Contains("Sorcery", StringComparison.Ordinal)
                && !e.Name.Contains("//", StringComparison.Ordinal) && e.OracleText is { } text && MakesMana.IsMatch(text))
            .Select(e => e.Name).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var costs = new[] { "{W}", "{U}", "{B}", "{R}", "{G}", "{C}", "{1}" }.Select(ValueObjects.ManaCost.Parse).ToList();
        var wrong = new List<string>();
        var checkedSources = 0;
        foreach (var name in names)
        {
            var counted = false;
            foreach (var cost in costs)
            {
                // A fresh table per cost: the payment below taps and pays.
                LiveTable t;
                try { t = LiveTable.Create(new Seat(Battlefield: [name, .. Free]), new Seat()); }
                catch (Exception) { break; } // a card the table cannot place is not this guard's concern
                if (t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == name) is not Permanent source) break;
                var abilities = EffectiveManaAbilities.For(source, t.Facade.ContinuousEffects);
                if (abilities.All(ManaPaymentResolver.IsFree)) break;
                if (!counted) { checkedSources++; counted = true; }
                var resolver = new ManaPaymentResolver(t.Facade.ContinuousEffects);
                if (!resolver.TryAutoSelectSources(t.Alice, cost, out var auto)) { wrong.Add($"{name} {cost.ToBraceString()}: auto-pay failed"); continue; }
                // A free ability of the same source (a Talisman's {C}) may pay; one with a cost may not.
                if (resolver.AutoPayCosts(t.Alice, cost, ManaSpendContext.None, exclude: null) is { Count: > 0 } paid)
                    wrong.Add($"{name} {cost.ToBraceString()}: announced {string.Join("; ", paid)}");
                // What paying does: no life is lost, no mana is left owed, and the
                // source is tapped only when it has a free ability that pays.
                var life = t.Alice.LifeTotal;
                if (!Majik.TestSupport.ResolverPayments.Pay(resolver, t.Alice, cost, auto.Sources)) { wrong.Add($"{name} {cost.ToBraceString()}: the payment failed"); continue; }
                if (t.Alice.LifeTotal != life) wrong.Add($"{name} {cost.ToBraceString()}: paid {life - t.Alice.LifeTotal} life");
                if (source.IsTapped && !abilities.Any(ManaPaymentResolver.IsFree)) wrong.Add($"{name} {cost.ToBraceString()}: tapped for its cost");
            }
        }
        output.WriteLine($"{checkedSources} mana sources with a cost checked");
        checkedSources.Should().BeGreaterThan(20, "the pool has painlands, horizon lands, Talismans, Signets, filter lands");
        wrong.Should().BeEmpty();
    }
}
