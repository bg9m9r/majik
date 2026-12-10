using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.IndependentReprove;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.Commander;

/// <summary>
/// #4769 — CR 903.8: a player may cast a commander they own from the command
/// zone, and it costs {2} more for each previous time they cast it from there
/// this game. Played through the wire at two and four seats.
/// </summary>
public class CommanderCastFromCommandZoneTests
{
    private const string Isamaru = "Isamaru, Hound of Konda";   // {W}, white 2/2
    private const string KariZev = "Kari Zev, Skyship Raider";  // {1}{R}
    private const string Griselbrand = "Griselbrand";           // a seat with nothing to do
    private const string Goose = "The Goose Mother";            // {X}{G}{U}, enters with X +1/+1 counters
    // {2}{R} creature // {4}{R} artifact.
    private const string Birgi = "Birgi, God of Storytelling // Harnfel, Horn of Bounty";

    private const int Owner = 0, Opponent = 1;

    private static WireTable Table(int seats, WireSeat owner, WireSeat opponent) => WireTable.Commander(
        [owner, opponent, .. Enumerable.Repeat(new WireSeat(Griselbrand), seats - 2)]);

    private static CastSpellCommand Cast(Guid card, string? option = null) =>
        new(card, Array.Empty<Guid>(), null, null, option);

    private static Guid CommanderOf(WireTable t, int seat, string name = "") =>
        t.State(seat).Players[seat].Commanders!.Single(c => name.Length == 0 || c.Name == name).CardId;

    private static Guid InHand(WireTable t, int seat, string name) =>
        t.State(seat).Players[seat].Hand.Cards.First(c => c.Name == name).InstanceId;

    private static CastOptionDto? Offer(PromptDto prompt, Guid card) =>
        prompt.LegalActions!.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card);

    private static bool OnBattlefield(WireTable t, int seat, Guid card) =>
        t.State(seat).Players[seat].Battlefield.Cards.Any(c => c.InstanceId == card);

    private static int Tapped(WireTable t, string land) =>
        t.State(Owner).Players[Owner].Battlefield.Cards.Count(c => c.Name == land && c.Tapped);

    private static void CountIs(WireTable t, Guid commander, int casts)
    {
        foreach (var viewer in Enumerable.Range(0, t.Ids.Count))
        {
            t.State(viewer).Players[Owner].Commanders!.Single(c => c.CardId == commander).Should().BeEquivalentTo(
                new { CastsFromCommandZone = casts, CommandZoneCastTax = "{" + (2 * casts) + "}" });
        }
    }

    private static void NoProblems(WireTable t) =>
        Assert.True(t.Problems.Count == 0, "problems: " + string.Join(" | ", t.Problems));

    // The opponent's answer to the commander: cast <card> once each time it is
    // on the battlefield with nothing on the stack.
    private static GameCommand? Destroy(WireTable t, int seat, PromptDto prompt, Guid commander, string card) =>
        seat == Opponent && t.State(seat).Stack.Count == 0 && OnBattlefield(t, Owner, commander)
        && t.State(seat).Players[seat].Hand.Cards.FirstOrDefault(c => c.Name == card) is { } removal
        && prompt.LegalActions!.CastableCardIds.Contains(removal.InstanceId)
            ? Cast(removal.InstanceId)
            : null;

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task EachCastFromTheCommandZone_CostsTwoMoreThanTheLast(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Isamaru, Battlefield: [.. Enumerable.Repeat("Plains", 9)]),
            new WireSeat(KariZev, Hand: ["Doom Blade", "Doom Blade"], Battlefield: [.. Enumerable.Repeat("Swamp", 4)]));
        var isamaru = CommanderOf(t, Owner);
        t.PreferTargets.Add(isamaru);
        var offers = new List<(string Zone, string Cost)>();
        t.Act = (seat, prompt) =>
        {
            if (seat == Owner && t.State(seat).Stack.Count == 0 && Offer(prompt, isamaru) is { } option)
            {
                offers.Add((option.Zone, option.ManaCost));
                return Cast(isamaru, option.Id);
            }
            return Destroy(t, seat, prompt, isamaru, "Doom Blade");
        };
        t.YesNo = (_, _) => true;

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Should().Equal(("Command", "{W}"), ("Command", "{2}{W}"), ("Command", "{4}{W}"));
        Tapped(t, "Plains").Should().Be(1 + 3 + 5);
        OnBattlefield(t, Owner, isamaru).Should().BeTrue();
        CountIs(t, isamaru, 3);
    }

    // CR 903.8: "cast", not "resolved".
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ACounteredCast_Counts(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Isamaru, Battlefield: [.. Enumerable.Repeat("Plains", 4)]),
            new WireSeat(KariZev, Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var isamaru = CommanderOf(t, Owner);
        var offers = new List<string>();
        t.Act = (seat, prompt) =>
        {
            if (seat == Owner && t.State(seat).Stack.Count == 0 && Offer(prompt, isamaru) is { } option)
            {
                offers.Add(option.ManaCost);
                return Cast(isamaru, option.Id);
            }
            if (seat == Opponent && t.State(seat).Stack.LastOrDefault() is { Card: { } spell } entry
                && spell.InstanceId == isamaru
                && t.State(seat).Players[seat].Hand.Cards.FirstOrDefault(c => c.Name == "Counterspell") is { } counter
                && prompt.LegalActions!.CastableCardIds.Contains(counter.InstanceId))
            {
                t.PreferTargets.Add(entry.Id);
                return Cast(counter.InstanceId);
            }
            return null;
        };
        t.YesNo = (_, _) => true;

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Should().Equal("{W}", "{2}{W}");
        t.State(Opponent).Players[Opponent].Graveyard.Cards.Should().Contain(c => c.Name == "Counterspell");
        CountIs(t, isamaru, 2);
    }

    // CR 732.1: a reversed proposal is no cast.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ACancelledCast_DoesNotCount(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Isamaru, Battlefield: ["Plains", "Plains", "Plains"]),
            new WireSeat(KariZev));
        var isamaru = CommanderOf(t, Owner);
        var offers = new List<(string Cost, int Casts)>();
        var cancelled = false;
        t.Act = (seat, prompt) =>
        {
            if (seat != Owner || t.State(seat).Stack.Count > 0 || Offer(prompt, isamaru) is not { } option) return null;
            offers.Add((option.ManaCost, t.State(seat).Players[Owner].Commanders!.Single().CastsFromCommandZone));
            return Cast(isamaru, option.Id);
        };
        t.Pay = (_, _) =>
        {
            if (cancelled) return null;
            cancelled = true;
            return new CancelCastCommand();
        };

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        cancelled.Should().BeTrue();
        offers.Should().Equal(("{W}", 0), ("{W}", 0));
        Tapped(t, "Plains").Should().Be(1);
        CountIs(t, isamaru, 1);
    }

    // CR 903.8: only a cast from the command zone pays and counts.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ACastFromTheHandAfterABounce_NeitherPaysNorCounts(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Isamaru, Battlefield: ["Plains", "Plains", "Plains"]),
            new WireSeat(KariZev, Hand: ["Unsummon"], Battlefield: ["Island"]));
        var isamaru = CommanderOf(t, Owner);
        t.PreferTargets.Add(isamaru);
        var offers = new List<(string Zone, string Cost)>();
        t.Act = (seat, prompt) =>
        {
            if (seat == Owner && t.State(seat).Stack.Count == 0 && Offer(prompt, isamaru) is { } option)
            {
                offers.Add((option.Zone, option.ManaCost));
                return Cast(isamaru, option.Id);
            }
            return Destroy(t, seat, prompt, isamaru, "Unsummon");
        };
        // CR 903.9b — the owner leaves it in the hand.
        t.YesNo = (_, _) => false;

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Should().Equal(("Command", "{W}"), ("Hand", "{W}"));
        Tapped(t, "Plains").Should().Be(2);
        CountIs(t, isamaru, 1);
    }

    // CR 601.2f: increases, then reductions. Ruby Medallion: "Red spells you
    // cast cost {1} less to cast."
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ACostReducer_TakesPartOfTheTax(int seats)
    {
        using var t = Table(seats,
            new WireSeat(KariZev, Battlefield: ["Ruby Medallion", .. Enumerable.Repeat("Mountain", 4)]),
            new WireSeat(Isamaru, Hand: ["Doom Blade"], Battlefield: ["Swamp", "Swamp"]));
        var kariZev = CommanderOf(t, Owner);
        t.PreferTargets.Add(kariZev);
        var offers = new List<string>();
        t.Act = (seat, prompt) =>
        {
            if (seat == Owner && t.State(seat).Stack.Count == 0 && Offer(prompt, kariZev) is { } option)
            {
                offers.Add(option.ManaCost);
                return Cast(kariZev, option.Id);
            }
            return Destroy(t, seat, prompt, kariZev, "Doom Blade");
        };
        t.YesNo = (_, _) => true;

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Should().Equal("{R}", "{2}{R}");
        Tapped(t, "Mountain").Should().Be(1 + 3);
        CountIs(t, kariZev, 2);
    }

    // CR 107.3 / 903.8: the tax is on top of X, and bounds the X on offer.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ACommanderWithX_PaysTheTaxOnTopOfX(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Goose, Battlefield: [.. Enumerable.Repeat("Forest", 5), .. Enumerable.Repeat("Island", 4)]),
            new WireSeat(KariZev, Hand: ["Doom Blade"], Battlefield: ["Swamp", "Swamp"]));
        var goose = CommanderOf(t, Owner);
        t.PreferTargets.Add(goose);
        var offers = new List<string>();
        var maxX = new List<int?>();
        t.Act = (seat, prompt) =>
        {
            if (seat == Owner && t.State(seat).Stack.Count == 0 && Offer(prompt, goose) is { } option)
            {
                offers.Add(option.ManaCost);
                return Cast(goose, option.Id);
            }
            return Destroy(t, seat, prompt, goose, "Doom Blade");
        };
        t.ChooseX = (_, prompt) =>
        {
            maxX.Add(prompt.MaxX);
            return maxX.Count == 1 ? 1 : 2;
        };
        t.YesNo = (_, _) => true;

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Should().Equal("{X}{U}{G}", "{X}{2}{U}{G}");
        // 9 lands less {G}{U}; then 6 untapped less {G}{U} and {2}.
        maxX.Should().Equal(7, 2);
        (Tapped(t, "Forest") + Tapped(t, "Island")).Should().Be(3 + 6);
        t.State(Owner).Players[Owner].Battlefield.Cards.Single(c => c.InstanceId == goose)
            .Counters!["+1/+1"].Should().Be(2);
        CountIs(t, goose, 2);
    }

    // CR 702.124d: two commanders, two counts.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task TwoCommanders_AreCountedSeparately(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Isamaru, SecondCommander: KariZev, Battlefield: ["Plains", "Mountain", "Mountain"]),
            new WireSeat(Griselbrand));
        var isamaru = CommanderOf(t, Owner, Isamaru);
        var kariZev = CommanderOf(t, Owner, KariZev);
        var offers = new List<(Guid Card, string Cost)>();
        t.Act = (seat, prompt) =>
        {
            if (seat != Owner || t.State(seat).Stack.Count > 0) return null;
            var next = Offer(prompt, isamaru) ?? Offer(prompt, kariZev);
            if (next is null) return null;
            offers.Add((next.CardInstanceId, next.ManaCost));
            return Cast(next.CardInstanceId, next.Id);
        };

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offers.Should().Equal((isamaru, "{W}"), (kariZev, "{1}{R}"));
        CountIs(t, isamaru, 1);
        CountIs(t, kariZev, 1);
    }

    // CR 903.8 / 712.8a: a modal double-faced commander's back face is cast
    // from the command zone too, and counts as that commander.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task TheBackFaceOfADoubleFacedCommander_IsCastFromTheCommandZone(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Birgi, Battlefield: [.. Enumerable.Repeat("Mountain", 5)]),
            new WireSeat(KariZev));
        var birgi = CommanderOf(t, Owner);
        var offered = new List<(string Zone, string Kind, string Cost)>();
        var cast = false;
        t.Act = (seat, prompt) =>
        {
            if (seat != Owner || cast || t.State(seat).Stack.Count > 0) return null;
            var options = prompt.LegalActions!.CastOptions!.Where(o => o.CardInstanceId == birgi).ToList();
            if (options.FirstOrDefault(o => o.Kind == "BackFace") is not { } back) return null;
            offered.AddRange(options.Select(o => (o.Zone, o.Kind, o.ManaCost)));
            cast = true;
            return Cast(birgi, back.Id);
        };

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        offered.Should().Equal(("Command", "Normal", "{2}{R}"), ("Command", "BackFace", "{4}{R}"));
        t.State(Owner).Players[Owner].Battlefield.Cards.Should().Contain(c => c.Name == "Harnfel, Horn of Bounty" && c.IsCommander);
        CountIs(t, birgi, 1);
    }

    // CR 903.8 / 715.3 / 118.9a: an adventurer commander's adventure is cast from
    // the command zone too, and counts as a cast of that commander (#5284).
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task TheAdventureOfACommander_IsCastFromTheCommandZone_AndCountsForTheTax(int seats)
    {
        using var t = Table(seats,
            new WireSeat("Bonecrusher Giant", Battlefield: [.. Enumerable.Repeat("Mountain", 5)]),
            new WireSeat(KariZev));
        var giant = CommanderOf(t, Owner);
        t.PreferTargets.Add(t.Ids[Opponent]);
        t.YesNo = (_, _) => false; // the Giant stays on its adventure in exile (CR 903.9a is the owner's choice)
        var offered = new List<(string Zone, string Kind, string Cost)>();
        var cast = false;
        t.Act = (seat, prompt) =>
        {
            if (seat != Owner || cast || t.State(seat).Stack.Count > 0) return null;
            var options = prompt.LegalActions!.CastOptions!.Where(o => o.CardInstanceId == giant).ToList();
            if (options.FirstOrDefault(o => o.Kind == "Adventure") is not { } adventure) return null;
            offered.AddRange(options.Select(o => (o.Zone, o.Kind, o.ManaCost)));
            cast = true;
            return Cast(giant, adventure.Id);
        };

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        // Stomp is an instant, so it is the first thing the player can cast.
        offered.Should().Contain(("Command", "Adventure", "{1}{R}"));
        OnBattlefield(t, Owner, giant).Should().BeFalse("only Stomp was cast");
        CountIs(t, giant, 1);
    }

    // CR 601.3: Drannith Magistrate: "Your opponents can't cast spells from
    // anywhere other than their hands."
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task AnEffectThatForbidsCastingFromOutsideTheHand_ForbidsIt(int seats)
    {
        using var t = Table(seats,
            new WireSeat(Isamaru, Battlefield: ["Plains"]),
            new WireSeat(KariZev, Battlefield: ["Drannith Magistrate"]));
        var isamaru = CommanderOf(t, Owner);
        var asked = 0;
        var offered = false;
        t.Act = (seat, prompt) =>
        {
            if (seat != Owner) return null;
            asked++;
            offered |= prompt.LegalActions!.CastableCardIds.Contains(isamaru);
            return null;
        };

        await t.RunAsync(maxTurns: 1);

        NoProblems(t);
        asked.Should().BeGreaterThan(0);
        offered.Should().BeFalse();
    }
}
