using System.Collections.Concurrent;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4437 — CR 601.3a: a "can't cast" effect that reads the mana value does not
/// stop a player beginning to cast an {X} spell while some X would make it
/// legal (601.2b: X is announced during the proposal; 202.3e: it counts toward
/// the mana value on the stack). The announced X is then judged (601.2e). A
/// cast that can't announce X has X = 0 (107.3b).
/// Alice casts the restriction; Bob casts into it.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class XSpellsUnderManaValueRestrictionsInAGameTests
{
    private static readonly string[] AliceLands =
    [
        "Plains", "Plains", "Plains", "Forest", "Forest", "Mountain", "Mountain", "Island", "Island",
        "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes",
    ];

    private static readonly string[] Mana =
    [
        "Forest", "Island", "Swamp", "Plains", "Swamp", "Forest", "Plains",
    ];

    private sealed record Result(LiveTable Table, ICard Spell, bool Offered, PromptDto? XPrompt, bool RefusedUnlisted)
    {
        public int Tapped => Table.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped);
        public int PlusOneCounters => ((Permanent)Spell).Counters.Count(CounterType.PlusOnePlusOne);
    }

    /// <summary>Alice casts <paramref name="piece"/>; in Bob's main phase he is
    /// asked what he is offered and, with <paramref name="x"/>, casts
    /// <paramref name="name"/> announcing it. A cast the prompt does not list is
    /// sent all the same, to see it refused (#4940).</summary>
    private static async Task<Result> BobCasts(
        string[] pieces, string name, int? x = null, string? choice = null, int lands = 7)
    {
        var t = LiveTable.Create(
            new Seat(Hand: pieces, Battlefield: [.. AliceLands, .. AliceLands]),
            new Seat(Hand: [name], Battlefield: Mana.Take(lands).ToArray()));
        var cards = pieces.Select(p => t.In(t.Alice, ZoneType.Hand, p)).ToArray();
        var spell = t.In(t.Bob, ZoneType.Hand, name);
        if (choice is not null) t.PreferNames.Add(choice);
        bool? offered = null;
        PromptDto? xPrompt = null;
        var sent = false;
        var refused = false;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseXCommand))) xPrompt = p;
        };

        await t.RunAsync(
            t.InMain(cards.Select(c => (Func<GameCommand?>)(() => LiveTable.Cast(c))).ToArray()),
            p =>
            {
                if (sent || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                sent = true;
                offered = p.LegalActions!.CastableCardIds.Contains(spell.InstanceId)
                    || (p.LegalActions.CastOptions ?? []).Any(o => o.CardInstanceId == spell.InstanceId);
                if (x is not { } value) return null;
                var cast = LiveTable.Cast(spell, value);
                if (offered == true) return cast;
                refused = t.Facade.SubmitAsync(cast with { PlayerId = t.Bob.Id }).IsFaulted;
                return null;
            }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        cards.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield, "Alice cast the restriction");
        offered.Should().NotBeNull("Bob got a main phase");
        return new Result(t, spell, offered!.Value, xPrompt, refused);
    }

    // ── Void Winnower: the parity an X can change ───────────────────────

    [Theory]
    [InlineData("Endless One", 3)]    // {X}: only X, fixed part 0
    [InlineData("Endless One", 1)]
    [InlineData("Hydroid Krasis", 1)] // {X}{G}{U}: fixed part 2
    [InlineData("Hydroid Krasis", 3)]
    public async Task VoidWinnower_AnXThatMakesTheManaValueOdd_IsOfferedAndCast(string name, int x)
    {
        var r = await BobCasts(["Void Winnower"], name, x);

        r.Offered.Should().BeTrue("an odd X makes it legal (CR 601.3a)");
        r.Spell.Zone.Should().Be(ZoneType.Battlefield);
        r.PlusOneCounters.Should().Be(x);
        r.Tapped.Should().Be(x + (name == "Hydroid Krasis" ? 2 : 0));
    }

    [Theory]
    [InlineData("Endless One", 2)]
    [InlineData("Endless One", 0)]
    [InlineData("Hydroid Krasis", 2)]
    [InlineData("The Meathook Massacre", 0)] // {X}{B}{B}: fixed part 2
    [InlineData("The Meathook Massacre", 2)]
    public async Task VoidWinnower_AnXThatLeavesTheManaValueEven_IsRefusedAtAnnouncement(string name, int x)
    {
        var r = await BobCasts(["Void Winnower"], name, x);

        r.Offered.Should().BeTrue("another X is legal");
        r.XPrompt.Should().NotBeNull("the X was announced");
        r.Spell.Zone.Should().Be(ZoneType.Hand, "the cast is reversed (CR 601.2e)");
        r.Tapped.Should().Be(0, "nothing is paid");
        r.Table.Prompts.Should().Contain(p => p.PlayerId == r.Table.Bob.Id && p.Notice != null,
            "the player is told why the cast was reversed");
    }

    [Theory]
    [InlineData("The Meathook Massacre")] // {X}{B}{B}
    [InlineData("Secure the Wastes")]     // {X}{W}: X = 0 is already odd
    public async Task VoidWinnower_ANoncreatureXSpell_IsOfferedAndCastWithALegalX(string name)
    {
        var x = name == "Secure the Wastes" ? 2 : 1;
        var r = await BobCasts(["Void Winnower"], name, x);

        r.Offered.Should().BeTrue();
        r.Spell.Zone.Should().NotBe(ZoneType.Hand);
        r.Tapped.Should().Be(x + (name == "Secure the Wastes" ? 1 : 2));
    }

    [Theory]
    [InlineData("Chalice of the Void")]
    [InlineData("Walking Ballista")]
    [InlineData("Hangarback Walker")]
    public async Task VoidWinnower_TwoXSymbolsOnAnEvenCost_NoXChangesTheParity(string name)
    {
        var r = await BobCasts(["Void Winnower"], name);

        r.Offered.Should().BeFalse("{X}{X} is even for every X");
    }

    [Theory]
    [InlineData("Endless One", 1, true)]
    [InlineData("Endless One", 0, false)]
    [InlineData("Hydroid Krasis", 3, true)]
    [InlineData("Hydroid Krasis", 2, false)] // only X = 0 payable: even
    public async Task VoidWinnower_OfferedOnlyWhenALegalXCanBePaid(string name, int lands, bool offered)
    {
        var r = await BobCasts(["Void Winnower"], name, lands: lands);

        r.Offered.Should().Be(offered);
    }

    // ── Sanctum Prelate ─────────────────────────────────────────────────

    [Theory]
    [InlineData("The Meathook Massacre", "2", 0, false)] // {X}{B}{B}: X = 0 is the number
    [InlineData("The Meathook Massacre", "2", 1, true)]
    [InlineData("Chalice of the Void", "2", 1, false)]   // {X}{X}: X = 1 is the number
    [InlineData("Chalice of the Void", "2", 2, true)]
    [InlineData("Chalice of the Void", "0", 0, false)]
    [InlineData("Chalice of the Void", "0", 1, true)]
    public async Task SanctumPrelate_JudgesTheAnnouncedX(string name, string number, int x, bool legal)
    {
        var r = await BobCasts(["Sanctum Prelate"], name, x, choice: number);

        r.Offered.Should().BeTrue("some X avoids the chosen number");
        (r.Spell.Zone != ZoneType.Hand).Should().Be(legal);
        if (!legal) r.Tapped.Should().Be(0);
    }

    // ── Gaddock Teeg ────────────────────────────────────────────────────

    [Theory]
    [InlineData("Secure the Wastes")]
    [InlineData("Chalice of the Void")]
    public async Task GaddockTeeg_ANoncreatureSpellWithXStaysRefusedForEveryX(string name)
    {
        var r = await BobCasts(["Gaddock Teeg"], name);

        r.Offered.Should().BeFalse("it has {X} in its mana cost, whatever X is");
    }

    [Fact]
    public async Task GaddockTeeg_ACreatureSpellWithXTakesAnyX()
    {
        var r = await BobCasts(["Gaddock Teeg"], "Hydroid Krasis", x: 5);

        r.Offered.Should().BeTrue();
        r.Spell.Zone.Should().Be(ZoneType.Battlefield);
        r.PlusOneCounters.Should().Be(5);
    }

    [Fact]
    public async Task TwoRestrictions_AreJudgedWithTheSameX()
    {
        // Winnower wants an odd mana value; Prelate (1) forbids noncreature 1.
        // Secure the Wastes {X}{W}: X = 0 is the number, X = 1 is even, X = 2 is legal.
        var r = await BobCasts(["Void Winnower", "Sanctum Prelate"], "Secure the Wastes", x: 2, choice: "1");

        r.Offered.Should().BeTrue();
        r.Spell.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ── a named spell: no X changes the name ────────────────────────────

    [Theory]
    [InlineData("Endless One", 3)]
    [InlineData("Hydroid Krasis", 1)]
    public async Task ANamedXSpell_IsRefusedBeforeXIsAsked(string name, int x)
    {
        // Both X values are ones Void Winnower allows: only the name stops it.
        var r = await BobCasts(["Void Winnower", "Meddling Mage"], name, x, choice: name);

        r.Offered.Should().BeFalse();
        r.RefusedUnlisted.Should().BeTrue("the engine takes only what it offers");
        r.XPrompt.Should().BeNull("a spell that can't be begun asks for nothing (CR 601.3)");
        r.Spell.Zone.Should().Be(ZoneType.Hand);
        r.Tapped.Should().Be(0);
    }

    [Fact]
    public async Task AnXSpellThatIsNotTheNamedOne_PassesTheNameCheckBeforeX()
    {
        var r = await BobCasts(["Void Winnower", "Meddling Mage"], "Endless One", x: 3, choice: "Shock");

        r.Offered.Should().BeTrue();
        r.Spell.Zone.Should().Be(ZoneType.Battlefield);
        r.PlusOneCounters.Should().Be(3);
    }

    // ── no X to announce: X = 0 (CR 107.3b) ─────────────────────────────

    [Theory]
    [InlineData("Void Winnower", null, "Endless One")]
    [InlineData("Sanctum Prelate", "1", "Secure the Wastes")]
    public async Task ACascadedXSpell_IsJudgedWithXZero(string piece, string? number, string hit)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [piece], Battlefield: [.. AliceLands, .. AliceLands]),
            new Seat(Hand: ["Shardless Agent"], Library: [hit], Battlefield: Mana));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var agent = t.In(t.Bob, ZoneType.Hand, "Shardless Agent"); // {1}{G}{U}: odd
        var found = t.In(t.Bob, ZoneType.Library, hit);
        if (number is not null) t.PreferNames.Add(number);
        var sent = false;
        var castIt = false;
        t.Facade.EventBus.Subscribe<SpellCastEvent>(e => castIt |= ReferenceEquals(e.Spell.Card, found));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), _ =>
        {
            if (sent || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return LiveTable.Cast(agent);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        agent.Zone.Should().Be(ZoneType.Battlefield);
        castIt.Should().BeFalse("a free cast announces no X");
        found.Zone.Should().Be(ZoneType.Library);
    }

    // ── the default bot: a legal X, or no cast ──────────────────────────

    [Theory]
    [InlineData("Endless One", true)]
    [InlineData("Hydroid Krasis", true)]
    [InlineData("Chalice of the Void", false)]
    public async Task VoidWinnower_TheBotAnnouncesALegalXOrDoesNotPropose(string name, bool casts)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Void Winnower"], Battlefield: AliceLands),
            new Seat(Hand: [name, "Forest", "Island"], Library: Enumerable.Repeat("Enormous Baloth", 20).ToArray(),
                Battlefield: ["Forest", "Island", "Forest", "Island"], Wastes: 0));
        var winnower = t.In(t.Alice, ZoneType.Hand, "Void Winnower");
        var refused = new ConcurrentBag<string>();
        var announced = new ConcurrentQueue<int>();
        t.Facade.ReplaceBobAgent(BotCastsUnderCostModifiersTests.Reasons.Wrap(
            Majik.Bot.BotSeat.Create(t.Facade.Bob, "Burn", seed: 1), refused));
        t.Facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Controller, t.Bob)) announced.Enqueue(((Card)e.Spell.Card).PendingCastX ?? 0);
        });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(winnower)), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        winnower.Zone.Should().Be(ZoneType.Battlefield);
        refused.Should().BeEmpty("the engine reverses none of its casts");
        if (casts) announced.Should().ContainSingle().Which.Should().Match(x => x % 2 == 1);
        else announced.Should().BeEmpty();
    }
}
