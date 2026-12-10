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
/// permanent does when it enters, dies, either, or deals combat damage to a
/// player), played in a real game.
/// What the token is and does is <see cref="PredefinedTokenFamilyInAGameTests"/>;
/// together they are the <c>family:&lt;token&gt;(you;N)</c> proof of the card's
/// done record, with <c>;tapped</c> for tokens created tapped and
/// <c>;this enters</c>, <c>;this dies</c>, <c>;this enters or dies</c> or
/// <c>;this deals combat damage to a player</c> for a permanent's trigger
/// (the form of the keyword action families, #4888). "Incubate N" is the same
/// line for the Incubator, which enters with N +1/+1 counters (CR 701.53a):
/// <c>family:incubator(you;incubate N)</c>. A Role is created attached to a
/// creature the line names (CR 111.10j to 111.10r):
/// <c>family:cursed-role(you;1;attached to it;this enters)</c>; what a Role
/// is and does is <see cref="RoleTokenFamilyInAGameTests"/>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PredefinedTokenLinesInAGameTests
{
    /// <param name="When">"" for a spell's instruction, else the trigger:
    /// "this enters", "this dies", "this enters or dies" or "this deals combat
    /// damage to a player".</param>
    /// <param name="Counters">The +1/+1 counters each token enters with, for
    /// "incubate N"; -1 for a line that creates tokens by name.</param>
    /// <param name="AttachedTo">What a Role is created attached to, as the
    /// line prints it ("it", "another target creature you control"); "" for a
    /// token that is no Role.</param>
    public sealed record TokenLine(
        string Card, int Line, PredefinedToken Token, int Count, bool Tapped, string When, int Counters = -1,
        string AttachedTo = "")
    {
        public bool IsRole => AttachedTo.Length > 0;

        public bool IsSpell => When.Length == 0;
        public bool OnEntering => When.Contains("enters", StringComparison.Ordinal);
        public bool OnDying => When.Contains("dies", StringComparison.Ordinal);
        public bool OnCombatDamage => When.Contains("combat damage", StringComparison.Ordinal);

        public string Citation =>
            $"{CardRecords.FamilyProofPrefix}{Token.FamilyName}(you;{(Counters >= 0 ? $"incubate {Counters}" : Count)}{(Tapped ? ";tapped" : "")}{(IsRole ? ";attached to " + AttachedTo : "")}{(IsSpell ? "" : ";" + When)})";

        /// <summary>Whether <paramref name="made"/> is one of the tokens the line creates for <paramref name="you"/>.</summary>
        public bool Makes(Permanent made, Majik.Core.Players.Player you) =>
            made.Name == Token.TokenName && made.Controller == you && made.Owner == you && made.IsTapped == Tapped
            && (Counters < 0 || made.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne) == Counters);
    }

    private static readonly string[] Numbers = ["a", "two", "three", "four"];

    private static readonly Regex Creates = new(
        @"^(?<when>(When this (creature|artifact|enchantment)|Whenever this creature) (?<event>enters|dies|enters or dies|deals combat damage to a player), c|C)reate (?<n>a|two|three|four) (?<tapped>tapped )?(?<token>"
        + string.Join("|", PredefinedToken.All.Select(t => t.Name)) + @") tokens?\.$",
        RegexOptions.Compiled);

    private static readonly Regex Incubates = new(
        @"^When this (creature|artifact|enchantment) (?<event>enters|dies|enters or dies), incubate (?<n>\d+)\.$",
        RegexOptions.Compiled);

    private static readonly Regex CreatesARole = new(
        @"^When this creature (?<event>enters|dies), create a (?<token>"
        + string.Join("|", PredefinedToken.All.Where(t => t.IsAura).Select(t => t.Name))
        + @") token attached to (?<host>it|target creature you control|another target creature you control|up to one target creature you control)[.]$",
        RegexOptions.Compiled);

    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Canyon Crawler"] = "#5391 a game builds it with no \"When this creature enters, create a Food token.\" trigger",
        ["Injector Crocodile"] = "#5391 a game builds it with no \"When this creature dies, incubate 3.\" trigger",
        ["Orchard Strider"] = "#5391 a game builds it with no \"When this creature enters, create two Food tokens.\" trigger",
    };

    private static readonly Lazy<IReadOnlyList<TokenLine>> All = new(() =>
        // A card another rule refuses cannot be cast: no game proves it.
        FamilyCards.Rows()
            .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
            .SelectMany(Of)
            .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line).ToList());

    /// <summary>The numbers of the lines of a card that this family reads (#5374).</summary>
    public static IEnumerable<int> LinesRead(CardEntity row) => Of(row).Select(l => l.Line);

    private static IEnumerable<TokenLine> Of(CardEntity row)
    {
        if (row.Name.Contains(" // ", StringComparison.Ordinal)) yield break;
        var spell = row.TypeLine.Contains("Instant", StringComparison.Ordinal)
            || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal);
        foreach (var (line, text) in DeckValidation.DeckValidation.Lines(row))
        {
            if (Incubates.Match(text) is { Success: true } incubate && !spell)
            {
                yield return new TokenLine(row.Name, line, PredefinedToken.Incubator, 1, false,
                    "this " + incubate.Groups["event"].Value, int.Parse(incubate.Groups["n"].Value));
                continue;
            }
            if (CreatesARole.Match(text) is { Success: true } role && !spell)
            {
                yield return new TokenLine(row.Name, line, PredefinedToken.Named(role.Groups["token"].Value), 1, false,
                    "this " + role.Groups["event"].Value, AttachedTo: role.Groups["host"].Value);
                continue;
            }
            var match = Creates.Match(text);
            // A bare "Create …" is the whole instruction only on a spell.
            if (!match.Success || (match.Groups["when"].Value == "C") != spell) continue;
            yield return new TokenLine(row.Name, line, PredefinedToken.Named(match.Groups["token"].Value),
                Array.IndexOf(Numbers, match.Groups["n"].Value) + 1, match.Groups["tapped"].Success,
                spell ? "" : "this " + match.Groups["event"].Value);
        }
    }

    /// <summary>Every such line.</summary>
    public static IReadOnlyList<TokenLine> Claims() => All.Value.Where(l => !NotYet.ContainsKey(l.Card)).ToList();

    public static TheoryData<string, int> Lines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims().Where(l => !l.IsRole)) data.Add(line.Card, line.Line);
        return data;
    }

    /// <summary>The card is cast with its lands: a spell's instruction and an
    /// "enters" trigger create the tokens, a "dies" trigger does not. A spell's
    /// other line is its own family's proof: it is given a creature to target.</summary>
    [Theory]
    [MemberData(nameof(Lines))]
    public async Task ACardWhoseWholeLineCreatesThem_CreatesThem(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        var row = new EmbeddedCardRepository().GetByName(card)!;
        var targets = row.OracleText!.Contains("Target creature", StringComparison.Ordinal);
        string[] creature = targets ? ["Grizzly Bears"] : [];
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: [.. PayingLands(row.ManaCost), .. creature]),
            new Seat());
        var cast = t.In(t.Alice, ZoneType.Hand, card);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cast)));

        t.Problems.Should().BeEmpty();
        cast.Zone.Should().Be(claim.IsSpell ? ZoneType.Graveyard : ZoneType.Battlefield);
        var made = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken).ToList();
        if (claim.IsSpell || claim.OnEntering)
        {
            // A spell's other line may make a token of its own: "Amass Orcs 2" makes an Army (its family's proof).
            var beside = made.Where(p => !claim.Makes(p, t.Alice)).ToList();
            beside.Should().OnlyContain(p => row.OracleText!.Contains("Amass", StringComparison.Ordinal) && p.Name.EndsWith("Army", StringComparison.Ordinal),
                "the only tokens besides these are an Army that another line of the card amasses");
            made.Except(beside).Should().HaveCount(claim.Count).And.OnlyContain(p => claim.Makes(p, t.Alice));
        }
        else made.Should().BeEmpty("it does not create them when it enters");
        t.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().BeEmpty("the line only creates tokens");
        t.Alice.LifeTotal.Should().Be(20);
        t.Bob.LifeTotal.Should().Be(20);
    }

    public static TheoryData<string, int> PermanentLines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims().Where(l => !l.IsSpell && !l.IsRole)) data.Add(line.Card, line.Line);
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
            Tokens(game).Should().HaveCount(claim.Count).And.OnlyContain(p => claim.Makes(p, game.Alice));
        }
        else Tokens(game).Should().BeEmpty("it does not create them when it dies");
        game.Alice.LifeTotal.Should().Be(20);
        game.Bob.LifeTotal.Should().Be(20);
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
    }

    public static TheoryData<string, int> CombatDamageLines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims().Where(l => l.OnCombatDamage)) data.Add(line.Card, line.Line);
        return data;
    }

    /// <summary>The creature attacks and is not blocked: each time it deals
    /// combat damage to the player (CR 510.2; twice with double strike,
    /// CR 702.4b) its controller creates the tokens.</summary>
    [Theory]
    [MemberData(nameof(CombatDamageLines))]
    public async Task ACreatureWhoseLineCreatesThem_CreatesThemWhenItDealsCombatDamageToAPlayer(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        var t = LiveTable.Create(new Seat(Battlefield: [card]), new Seat());
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var strikes = new EmbeddedCardRepository().GetByName(card)!.OracleText!.Contains("Double strike", StringComparison.Ordinal) ? 2 : 1;
        t.Attack.Add(attacker.InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20 - strikes * attacker.GetPower());
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken)
            .Should().HaveCount(strikes * claim.Count).And.OnlyContain(p => claim.Makes(p, t.Alice));
        t.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    /// <summary>Blocked by a creature it deals no excess damage to, it deals
    /// combat damage to no player and creates nothing.</summary>
    [Theory]
    [MemberData(nameof(CombatDamageLines))]
    public async Task ACreatureWhoseLineCreatesThem_CreatesNoneWhenItsDamageIsDealtToACreature(string card, int line)
    {
        _ = line;
        var t = LiveTable.Create(new Seat(Battlefield: [card]), new Seat(Battlefield: ["Colossal Dreadmaw"]));
        var attacker = t.In(t.Alice, ZoneType.Battlefield, card).InstanceId;
        t.Attack.Add(attacker);
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Colossal Dreadmaw").InstanceId, attacker));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20);
        new[] { t.Alice, t.Bob }.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Should().NotContain(p => p.IsToken);
    }

    // ── Roles ───────────────────────────────────────────────────────────

    public static TheoryData<string, int> RoleLines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims().Where(l => l.IsRole)) data.Add(line.Card, line.Line);
        return data;
    }

    /// <summary>The line's event happens with another creature of Alice's
    /// (Grizzly Bears) and one of Bob's on the battlefield, and Alice prefers
    /// Bob's creature, then the card, then the Bears as a target: the Role is
    /// created under Alice's control attached to the creature the line names
    /// ("it": the card; "target creature you control": the card, the first she
    /// may choose; "another target creature you control": the Bears).</summary>
    [Theory]
    [MemberData(nameof(RoleLines))]
    public async Task ACardWhoseLineCreatesARole_AttachesItToTheCreatureTheLineNames(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        var (t, permanent, bears) = await RoleEventAsync(claim, withBears: true);

        t.Problems.Should().BeEmpty();
        var roles = RolesOnTheBattlefield(t);
        var role = roles.Should().ContainSingle().Subject;
        role.Name.Should().Be(claim.Token.TokenName);
        role.Controller.Should().Be(t.Alice);
        role.Owner.Should().Be(t.Alice);
        var host = claim.OnDying || claim.AttachedTo.StartsWith("another", StringComparison.Ordinal) ? bears! : permanent;
        role.AttachedTo.Should().Be(host, $"the line says \"attached to {claim.AttachedTo}\"");
        t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle("Bob's creature is no creature Alice controls")
            .Which.Attachments.Should().BeEmpty();
    }

    /// <summary>With no other creature: "it" and "target creature you
    /// control" still find the card itself as it enters; "another target
    /// creature you control" has no legal target, so the ability is removed
    /// from the stack (CR 603.3d); a dying creature's "up to one target
    /// creature you control" has none to choose. No Role is created attached
    /// to nothing (CR 303.4i).</summary>
    [Theory]
    [MemberData(nameof(RoleLines))]
    public async Task ACardWhoseLineCreatesARole_CreatesNoneWithNoCreatureToAttachItTo(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        var (t, permanent, _) = await RoleEventAsync(claim, withBears: false);

        t.Problems.Should().BeEmpty();
        var itself = claim.OnEntering && !claim.AttachedTo.StartsWith("another", StringComparison.Ordinal);
        if (itself) RolesOnTheBattlefield(t).Should().ContainSingle().Which.AttachedTo.Should().Be(permanent);
        else RolesOnTheBattlefield(t).Should().BeEmpty();
    }

    private static List<Permanent> RolesOnTheBattlefield(LiveTable t) =>
        new[] { t.Alice, t.Bob }.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Where(p => p.IsToken && p.HasSubtype(Majik.Core.Cards.Types.CardSubtype.Role)).ToList();

    /// <summary>Alice casts the card (an "enters" line), or has it and casts
    /// Murder on it (a "dies" line).</summary>
    private static async Task<(LiveTable Table, Permanent Card, Permanent? Bears)> RoleEventAsync(TokenLine claim, bool withBears)
    {
        string[] bearsOrNot = withBears ? ["Grizzly Bears"] : [];
        var lands = PayingLands(new EmbeddedCardRepository().GetByName(claim.Card)!.ManaCost);
        var t = claim.OnDying
            ? LiveTable.Create(
                new Seat(Hand: ["Murder"], Battlefield: ["Swamp", "Swamp", "Swamp", claim.Card, .. bearsOrNot]),
                new Seat(Battlefield: ["Hill Giant"]))
            : LiveTable.Create(
                new Seat(Hand: [claim.Card], Battlefield: [.. lands, .. bearsOrNot]), new Seat(Battlefield: ["Hill Giant"]));
        var card = t.In(t.Alice, claim.OnDying ? ZoneType.Battlefield : ZoneType.Hand, claim.Card);
        var bears = withBears ? (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears") : null;
        if (claim.OnDying)
        {
            // Murder's target, then the trigger's.
            t.TargetOrder.Enqueue(card.InstanceId);
            if (bears is not null) t.TargetOrder.Enqueue(bears.InstanceId);
        }
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId);
        t.PreferTargets.Add(card.InstanceId);
        if (bears is not null) t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(() =>
            LiveTable.Cast(claim.OnDying ? t.In(t.Alice, ZoneType.Hand, "Murder") : card)));
        return (t, (Permanent)card, bears);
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
