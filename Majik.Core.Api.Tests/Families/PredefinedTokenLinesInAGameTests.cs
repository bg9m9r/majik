using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4889, #4942 — every printed line of a card with a definition that is
/// wholly "create N predefined tokens" (a spell's instruction, or what a
/// permanent does when it enters, dies, or either), played in a real game.
/// What the token is and does is <see cref="PredefinedTokenFamilyInAGameTests"/>;
/// together they are the <c>family:&lt;token&gt;(you;N)</c> proof of the card's
/// done record, with <c>;tapped</c> for tokens created tapped and
/// <c>;this enters</c>, <c>;this dies</c> or <c>;this enters or dies</c> for
/// a permanent's trigger (the form of the keyword action families, #4888).
/// </summary>
public sealed class PredefinedTokenLinesInAGameTests
{
    /// <param name="When">"" for a spell's instruction, else the trigger:
    /// "this enters", "this dies" or "this enters or dies".</param>
    public sealed record TokenLine(string Card, int Line, PredefinedToken Token, int Count, bool Tapped, string When)
    {
        public bool IsSpell => When.Length == 0;
        public bool OnEntering => When.Contains("enters", StringComparison.Ordinal);
        public bool OnDying => When.Contains("dies", StringComparison.Ordinal);

        public string Citation =>
            $"{CardRecords.FamilyProofPrefix}{Token.FamilyName}(you;{Count}{(Tapped ? ";tapped" : "")}{(IsSpell ? "" : ";" + When)})";
    }

    private static readonly string[] Numbers = ["a", "two", "three", "four"];

    private static readonly Regex Creates = new(
        @"^(?<when>When this (creature|artifact|enchantment) (?<event>enters|dies|enters or dies), c|C)reate (?<n>a|two|three|four) (?<tapped>tapped )?(?<token>"
        + string.Join("|", PredefinedToken.All.Select(t => t.Name)) + @") tokens?\.$",
        RegexOptions.Compiled);

    private static readonly Lazy<IReadOnlyList<TokenLine>> All = new(() =>
        // A card another rule refuses cannot be cast: no game proves it.
        CardRecords.CardsWithADefinition()
            .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
            .SelectMany(Of)
            .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line).ToList());

    private static IEnumerable<TokenLine> Of(CardEntity row)
    {
        if (row.Name.Contains(" // ", StringComparison.Ordinal)) yield break;
        var spell = row.TypeLine.Contains("Instant", StringComparison.Ordinal)
            || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal);
        foreach (var (line, text) in DeckValidation.DeckValidation.Lines(row))
        {
            var match = Creates.Match(text);
            // A bare "Create …" is the whole instruction only on a spell.
            if (!match.Success || (match.Groups["when"].Value == "C") != spell) continue;
            yield return new TokenLine(row.Name, line, PredefinedToken.Named(match.Groups["token"].Value),
                Array.IndexOf(Numbers, match.Groups["n"].Value) + 1, match.Groups["tapped"].Success,
                spell ? "" : "this " + match.Groups["event"].Value);
        }
    }

    /// <summary>Every such line.</summary>
    public static IReadOnlyList<TokenLine> Claims() => All.Value;

    public static TheoryData<string, int> Lines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims()) data.Add(line.Card, line.Line);
        return data;
    }

    /// <summary>The card is cast with its lands: a spell's instruction and an
    /// "enters" trigger create the tokens, a "dies" trigger does not.</summary>
    [Theory]
    [MemberData(nameof(Lines))]
    public async Task ACardWhoseWholeLineCreatesThem_CreatesThem(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: PayingLands(new EmbeddedCardRepository().GetByName(card)!.ManaCost)),
            new Seat());
        var cast = t.In(t.Alice, ZoneType.Hand, card);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cast)));

        t.Problems.Should().BeEmpty();
        cast.Zone.Should().Be(claim.IsSpell ? ZoneType.Graveyard : ZoneType.Battlefield);
        var made = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken).ToList();
        if (claim.IsSpell || claim.OnEntering)
        {
            made.Should().HaveCount(claim.Count).And.OnlyContain(p =>
                p.Name == claim.Token.TokenName && p.Controller == t.Alice && p.Owner == t.Alice && p.IsTapped == claim.Tapped);
        }
        else made.Should().BeEmpty("it creates them when it dies, not when it enters");
        t.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().BeEmpty("the line only creates tokens");
        t.Alice.LifeTotal.Should().Be(20);
        t.Bob.LifeTotal.Should().Be(20);
    }

    public static TheoryData<string, int> PermanentLines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims().Where(l => !l.IsSpell)) data.Add(line.Card, line.Line);
        return data;
    }

    /// <summary>The permanent dies (CR 700.4): a "dies" trigger creates the
    /// tokens for the player who controlled it, an "enters" trigger does not,
    /// and no other permanent's death does.</summary>
    [Theory]
    [MemberData(nameof(PermanentLines))]
    public async Task APermanentWhoseLineCreatesThem_CreatesThemWhenItDies_OnlyIfItSaysSo(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        using var game = new TestGame();
        var permanent = game.Place(game.Alice, card);
        var other = game.Place(game.Alice, "Grizzly Bears");
        var theirs = game.Place(game.Bob, "Grizzly Bears");

        using (game.Game.EnterScope())
        {
            game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Graveyard);
            game.Services.Zones.MoveCard(theirs, ZoneType.Battlefield, ZoneType.Graveyard);
        }
        await game.ResolveAsync();
        Tokens(game).Should().BeEmpty("another creature's death is not this one's");

        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(permanent, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();

        permanent.Zone.Should().Be(ZoneType.Graveyard);
        if (claim.OnDying)
        {
            Tokens(game).Should().HaveCount(claim.Count).And.OnlyContain(p =>
                p.Name == claim.Token.TokenName && p.Controller == game.Alice && p.Owner == game.Alice && p.IsTapped == claim.Tapped);
        }
        else Tokens(game).Should().BeEmpty("it creates them when it enters, not when it dies");
        game.Alice.LifeTotal.Should().Be(20);
        game.Bob.LifeTotal.Should().Be(20);
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
    }

    private static List<Permanent> Tokens(TestGame game) =>
        game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>().Where(p => p.IsToken).ToList();

    private static readonly Dictionary<string, string> BasicFor = new()
    {
        ["W"] = "Plains", ["U"] = "Island", ["B"] = "Swamp", ["R"] = "Mountain", ["G"] = "Forest",
    };

    /// <summary>One land for each mana of the cost; a hybrid symbol is paid
    /// with its first colour (CR 107.4e).</summary>
    internal static string[] PayingLands(string? manaCost) =>
        Regex.Matches(manaCost ?? "", @"\{([^}]+)\}").SelectMany(m =>
            int.TryParse(m.Groups[1].Value, out var generic)
                ? Enumerable.Repeat("Wastes", generic)
                : [BasicFor.GetValueOrDefault(m.Groups[1].Value.Split('/')[0], "Wastes")]).ToArray();
}
