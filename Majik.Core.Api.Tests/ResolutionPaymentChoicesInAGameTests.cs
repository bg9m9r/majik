using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.Core.Api.Tests.DeckValidation;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4247 — a non-mana cost paid while a spell or ability resolves asks the
/// payer, on their own seat, whether to pay and then which card or permanent
/// it uses (CR 118.3, 702.21a). Declining, or Cancel at the card prompt, is
/// "not paid" and the consequence applies. Played through
/// <see cref="GameFacade"/>.
/// </summary>
public sealed class ResolutionPaymentChoicesInAGameTests
{
    private sealed record Outcome(LiveTable T, List<PromptDto> Asked, int DamageOnTarget);

    /// <summary>Alice casts Shock at Bob's <paramref name="target"/> on her
    /// turn 1 with <paramref name="hand"/> also in hand; afterwards the damage
    /// marked on the target is read (before cleanup).</summary>
    private static async Task<Outcome> ShockAt(string target, string[] hand, bool pay, string? discard = null,
        bool cancelAtTheCardPrompt = false, string[]? aliceBattlefield = null, string[]? sacrifice = null)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Shock", .. hand], Battlefield: ["Mountain", .. aliceBattlefield ?? []]),
            new Seat(Battlefield: [target]));
        if (sacrifice is not null) { t.PreferNames.AddRange(sacrifice); t.ChoiceTake = sacrifice.Length; }
        t.YesNoAnswer = pay;
        if (discard is not null) t.PreferNames.Add(discard);
        var asked = new List<PromptDto>();
        t.ChoiceAnswer = p =>
        {
            if (p.PlayerId != t.Alice.Id || p.Candidates is not { Count: > 0 } || p.YesNoView is not null) return null;
            lock (asked) asked.Add(p);
            return cancelAtTheCardPrompt && p.ExpectedKinds.Contains(nameof(CancelCastCommand))
                ? new CancelCastCommand { PlayerId = t.Alice.Id }
                : null;
        };
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, target).InstanceId);
        var damage = -1;
        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock")),
            () =>
            {
                damage = t.Bob.Zones.Battlefield.GetCards().OfType<Creature>().FirstOrDefault(c => c.Name == target)?.Damage ?? -1;
                return null;
            }));
        t.Problems.Should().BeEmpty();
        return new Outcome(t, asked, damage);
    }

    private static IEnumerable<string> HandOf(LiveTable t) => t.Alice.Zones.Hand.GetCards().Select(c => c.Name);

    // Reality Smasher: "Whenever this creature becomes the target of a spell
    // an opponent controls, counter that spell unless its controller discards
    // a card."
    [Validates("Reality Smasher", 2)]
    [Fact]
    public async Task RealitySmasher_Paid_AsksWhichCard_AndDiscardsTheChosenOne()
    {
        var o = await ShockAt("Reality Smasher", ["Duress", "Memnite"], pay: true, discard: "Memnite");

        o.Asked.Should().ContainSingle("Alice chooses the card she discards (CR 118.3)")
            .Which.Candidates!.Select(c => c.Name).Should().BeEquivalentTo(new[] { "Duress", "Memnite" });
        o.T.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Memnite", "the chosen card was discarded");
        HandOf(o.T).Should().Contain("Duress", "the other card stays");
        o.DamageOnTarget.Should().Be(2, "the cost was paid, so Shock resolved");
    }

    [Validates("Reality Smasher", 2)]
    [Fact]
    public async Task RealitySmasher_Declined_CountersTheSpell_AndNothingIsDiscarded()
    {
        var o = await ShockAt("Reality Smasher", ["Duress", "Memnite"], pay: false);

        o.Asked.Should().BeEmpty("she declined to pay: no card is asked for");
        HandOf(o.T).Should().BeEquivalentTo(new[] { "Duress", "Memnite" });
        o.DamageOnTarget.Should().Be(0, "Shock was countered");
    }

    [Validates("Reality Smasher", 2)]
    [Fact]
    public async Task RealitySmasher_CancelAtTheCardPrompt_IsNotPaid_AndTheSpellIsCountered()
    {
        var o = await ShockAt("Reality Smasher", ["Duress", "Memnite"], pay: true, cancelAtTheCardPrompt: true);

        o.Asked.Should().ContainSingle();
        HandOf(o.T).Should().BeEquivalentTo(new[] { "Duress", "Memnite" }, "Cancel pays nothing");
        o.DamageOnTarget.Should().Be(0, "not paid: Shock was countered");
    }

    // Valgavoth, Terror Eater: "Ward—Sacrifice three nonland permanents."
    [Fact]
    public async Task Valgavoth_WardPaid_AsksWhichThreePermanents_AndSacrificesThem()
    {
        var o = await ShockAt("Valgavoth, Terror Eater", [], pay: true,
            aliceBattlefield: ["Memnite", "Ornithopter", "Signal Pest", "Bottle Gnomes"],
            sacrifice: ["Memnite", "Ornithopter", "Bottle Gnomes"]);

        o.Asked.Should().ContainSingle("Alice chooses the three permanents (CR 118.3)")
            .Which.Candidates!.Select(c => c.Name).Should().BeEquivalentTo(
                new[] { "Memnite", "Ornithopter", "Signal Pest", "Bottle Gnomes" }, "only nonland permanents are offered");
        o.T.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().BeEquivalentTo(new[] { "Mountain", "Signal Pest" },
            "the chosen three were sacrificed");
        o.DamageOnTarget.Should().Be(2, "the ward was paid, so Shock resolved");
    }

    [Fact]
    public async Task Valgavoth_WardDeclined_CountersTheSpell_AndNothingIsSacrificed()
    {
        var o = await ShockAt("Valgavoth, Terror Eater", [], pay: false,
            aliceBattlefield: ["Memnite", "Ornithopter", "Signal Pest", "Bottle Gnomes"]);

        o.Asked.Should().BeEmpty();
        o.T.Alice.Zones.Battlefield.GetCards().Should().HaveCount(5, "nothing was sacrificed");
        o.DamageOnTarget.Should().Be(0, "Shock was countered");
    }

    // Amalia Benavides Aguirre: "Ward—Pay 3 life." Its ward trigger was never
    // attached, so the ward did nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AmaliaBenavidesAguirre_Ward_IsAsked_AndCountersWhenNotPaid(bool pay)
    {
        var o = await ShockAt("Amalia Benavides Aguirre", [], pay);

        o.T.Prompts.Should().Contain(p => p.PlayerId == o.T.Alice.Id && p.YesNoView != null
            && p.YesNoView.Question.Contains("3 life"), "ward asks Alice to pay 3 life (CR 702.21a)");
        if (pay)
        {
            o.T.Alice.LifeTotal.Should().Be(17);
            o.T.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Amalia Benavides Aguirre", "Shock resolved: 2 damage to a 2/2");
        }
        else
        {
            o.T.Alice.LifeTotal.Should().Be(20);
            o.T.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Amalia Benavides Aguirre", "Shock was countered");
        }
    }

    // Solitary Confinement: "At the beginning of your upkeep, sacrifice this
    // enchantment unless you discard a card."
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SolitaryConfinement_AsksWhichCardToDiscard_OrIsSacrificed(bool pay)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Duress", "Memnite"], Battlefield: ["Solitary Confinement"]), new Seat());
        t.YesNoAnswer = pay;
        t.PreferNames.Add("Memnite");
        var asked = new List<PromptDto>();
        t.ChoiceAnswer = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.Candidates is { Count: > 0 } && p.YesNoView is null)
                lock (asked) asked.Add(p);
            return null;
        };
        await t.RunAsync(_ => null, maxTurns: 3);
        t.Problems.Should().BeEmpty();

        if (pay)
        {
            asked.Should().NotBeEmpty("she chooses which card to discard");
            asked[0].Candidates!.Select(c => c.Name).Should().BeEquivalentTo(new[] { "Duress", "Memnite" });
            t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Memnite", "the chosen card was discarded");
            t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Solitary Confinement");
        }
        else
        {
            asked.Should().BeEmpty();
            t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Solitary Confinement", "not paid: it is sacrificed");
            HandOf(t).Should().Contain(new[] { "Duress", "Memnite" });
        }
    }
}
