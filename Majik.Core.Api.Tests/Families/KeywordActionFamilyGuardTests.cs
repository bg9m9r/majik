using System.Reflection;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Keywords;
using Xunit;
using Xunit.Abstractions;
using F = Majik.Core.Keywords.KeywordActionFamilies;
using P = Majik.Core.Api.Tests.Families.KeywordActionProof;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4888 — the guard of the keyword action families: every proved family has a
/// real-game test of every kind of interaction (or a written reason why a kind
/// does not apply), every keyword action of the item is a family or is listed
/// as missing, and the reader takes only whole lines with numbers a proof
/// covers. The class inventory is printed from the card data's keywords.
/// </summary>
public sealed class KeywordActionFamilyGuardTests(ITestOutputHelper output)
{
    /// <summary>A kind of proof that does not apply to a family, and why.</summary>
    private static readonly Dictionary<(string Family, P Proof), string> DoesNotApply = new()
    {
        [(F.Scry, P.Replacement)] = "no card in the engine replaces a scry or any part of it (a scry moves cards only within the library)",
        [(F.Scry, P.ThreeSeats)] = "a family line's scry is \"you\"; no other player is named",
        [(F.Surveil, P.ThreeSeats)] = "a family line's surveil is \"you\"; no other player is named",
        [(F.Explore, P.ThreeSeats)] = "the permanent explores; no player is named",
        // CR 707 — no card in the engine can make a second explore or connive
        // from one: no spell does either, nothing copies an ability, and a copy
        // of a permanent does not get its abilities yet (#3703, #4590).
        [(F.Explore, P.Copy)] = "#3703 a copy of a permanent does not get its abilities, and no spell explores",
        [(F.Connive, P.Copy)] = "#3703 a copy of a permanent does not get its abilities, and no spell connives",
        [(F.Connive, P.ThreeSeats)] = "the permanent connives; no player is named",
        // #4927.
        [(F.Amass, P.ThreeSeats)] = "a family line's amass is \"you\"; no other player is named",
        [(F.Adapt, P.Copy)] = "#3703 a copy of a permanent does not get its abilities, and no spell adapts (CR 701.46a names \"this permanent\")",
        [(F.Adapt, P.ThreeSeats)] = "the permanent adapts; no player is named",
        [(F.Populate, P.ThreeSeats)] = "a family line's populate is \"you\"; no other player is named",
        [(F.Exert, P.Replacement)] = "an exertion moves no object and puts no counter: no replacement effect in the engine applies to it",
        [(F.Exert, P.Copy)] = "#3703 a copy of a permanent does not get its abilities, and no spell exerts",
        // #4928.
        [(F.Bolster, P.ThreeSeats)] = "a family line's bolster is \"you\"; no other player is named",
        [(F.Discover, P.Replacement)] = "a discover exiles from a library, casts a card or puts it into a hand, and puts cards on the bottom of a library: no replacement effect in the engine applies to any of these",
        [(F.Discover, P.Copy)] = "#3703 a copy of a permanent does not get its abilities, nothing copies an ability, and no spell the engine binds in full discovers",
        [(F.Discover, P.ThreeSeats)] = "a family line's discover is \"you\"; no other player is named",
    };

    private static List<(string Test, ProvesKeywordActionAttribute Proof)> Proofs() =>
        typeof(KeywordActionFamilyGuardTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Where(m => m.GetCustomAttributes<FactAttribute>().Any(a => a.Skip is null))
            .SelectMany(m => m.GetCustomAttributes<ProvesKeywordActionAttribute>()
                .Select(a => (Test: $"{m.DeclaringType!.Name}.{m.Name}", Proof: a)))
            .ToList();

    [Fact]
    public void EveryProvedFamily_HasARealGameTestOfEveryKindThatApplies()
    {
        var proofs = Proofs();
        var have = proofs.Select(p => (p.Proof.Family, p.Proof.Proof)).ToHashSet();
        var missing = F.All.Where(f => f.Proved)
            .SelectMany(f => Enum.GetValues<P>().Select(kind => (f.Name, kind)))
            .Where(x => !have.Contains(x) && !DoesNotApply.ContainsKey(x))
            .Select(x => $"{x.Name}: {x.kind}").ToList();
        missing.Should().BeEmpty("a family is proved only with every interaction that applies to it");
        DoesNotApply.Keys.Where(have.Contains).Should().BeEmpty("a kind that has its test is not listed as not applying");
        proofs.Select(p => p.Proof.Family).Distinct().Should().BeSubsetOf(F.All.Where(f => f.Proved).Select(f => f.Name));
        foreach (var (test, _) in proofs)
        {
            DoneRecords.DoneRecords.IsARealGameTest(test, out var why).Should().BeTrue($"{test}: {why}");
        }
    }

    [Fact]
    public void EveryKeywordActionOfTheItem_IsAFamily_OrListedAsMissing()
    {
        var listed = F.All.Select(f => f.ScryfallKeyword).Concat(F.NotImplemented.Keys).Concat(F.NoSharedAction.Keys).ToList();
        listed.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(
            "Scry", "Surveil", "Mill", "Fight", "Proliferate", "Explore", "Connive", "Amass", "Investigate",
            "Discover", "Populate", "Bolster", "Adapt", "Exert");
    }

    [Theory]
    [InlineData("Scry 2.", "family:scry(you;2)")]
    [InlineData("Surveil 5.", "family:surveil(you;5)")]
    [InlineData("Target player mills three cards.", "family:mill(target player;3)")]
    [InlineData("Mill a card.", "family:mill(you;1)")]
    [InlineData("Target creature you control fights target creature you don't control.", "family:fight(target creature you control;target creature you don't control)")]
    [InlineData("Investigate.", "family:investigate(you;1)")]
    [InlineData("When this land enters, surveil 1.", "family:surveil(you;1;this enters)")]
    [InlineData("When this creature enters or dies, mill three cards.", "family:mill(you;3;this enters or dies)")]
    [InlineData("When this creature enters, it explores.", "family:explore(it;1;this enters)")]
    [InlineData("Amass Zombies 3.", "family:amass(you;3 Zombies)")]
    [InlineData("When this creature enters, amass Orcs 2.", "family:amass(you;2 Orcs;this enters)")]
    [InlineData("When this creature dies, amass Zombies 1.", "family:amass(you;1 Zombies;this dies)")]
    [InlineData("{2}{U}: Adapt 2.", "family:adapt(it;2;cost {2}{U})")]
    [InlineData("Populate.", "family:populate(you;1)")]
    [InlineData("{2}{G}{W}: Populate.", "family:populate(you;1;cost {2}{G}{W})")]
    [InlineData("{1}{G}{W}, {T}: Populate.", "family:populate(you;1;cost {1}{G}{W} + {T})")]
    [InlineData("You may exert this creature as it attacks.", "family:exert(you;1;as it attacks)")]
    [InlineData("Bolster 3.", "family:bolster(you;3)")]
    [InlineData("When this creature enters, bolster 5.", "family:bolster(you;5;this enters)")]
    [InlineData("When this creature dies, bolster 2.", "family:bolster(you;2;this dies)")]
    [InlineData("{2}{W}: Bolster 1.", "family:bolster(you;1;cost {2}{W})")]
    [InlineData("Discover 4.", "family:discover(you;4)")]
    [InlineData("When this creature dies, discover 3.", "family:discover(you;3;this dies)")]
    [InlineData("When this creature enters, discover 5.", "family:discover(you;5;this enters)")]
    public void TheReader_TakesAWholeLine(string line, string citation) =>
        F.Read(line)!.Citation.Should().Be(citation).And.NotContain(",");

    [Theory]
    [InlineData("Scry 2, then draw a card.")]
    [InlineData("{1}, {T}: Scry 2.")]
    [InlineData("Draw a card. Investigate.")]
    [InlineData("Scry X.")]
    [InlineData("Scry 21.")] // more than the proof covers
    [InlineData("You may scry 1.")]
    [InlineData("When this creature enters, you may mill three cards.")]
    [InlineData("Whenever this creature enters, scry 1.")]
    [InlineData("When another creature enters, scry 1.")]
    [InlineData("When this creature enters, it explores, then it explores again.")]
    [InlineData("Adapt 1.")] // CR 701.46a: adapt is a permanent's ability; a bare instruction names no permanent
    [InlineData("{2}{U}: Adapt 6.")] // more than the proof covers
    [InlineData("{T}, Sacrifice a creature: Populate.")]
    [InlineData("Amass Orcs X.")]
    [InlineData("Amass Zombies 2, then draw a card.")]
    [InlineData("When Gothmog enters, amass Orcs 1.")]
    [InlineData("At the beginning of your upkeep, populate.")]
    [InlineData("You may exert this creature as it attacks. When you do, it gets +2/+2 until end of turn.")]
    [InlineData("Bolster X, where X is the number of cards in your hand.")]
    [InlineData("Bolster 6.")] // more than the proof covers
    [InlineData("You gain 4 life. Bolster 2.")]
    [InlineData("Bolster 1, then put a +1/+1 counter on each creature you control with a +1/+1 counter on it.")]
    [InlineData("Whenever this creature attacks, bolster 1.")]
    [InlineData("Discover X, where X is that spell's mana value.")]
    [InlineData("Discover 11.")] // more than the proof covers
    [InlineData("When this creature enters, if you cast it, discover 3.")]
    [InlineData("At the beginning of your end step, discover 5.")]
    [InlineData("{4}{R}, {T}, Sacrifice this land: Discover 4. Activate only as a sorcery.")]
    [InlineData("When this creature dies, you may pay {4}. If you do, discover 4.")]
    [InlineData("Choose one —")]
    public void TheReader_LeavesAnythingElse(string line) => F.Read(line).Should().BeNull();

    /// <summary>The class inventory per action, from the card data's keywords.</summary>
    [Fact]
    public void Inventory_CardsThatPrintEachAction()
    {
        var pool = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue).ToList();
        var defined = CardRecords.CardsWithADefinition().Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var claimed = KeywordActionLinesInAGameTests.All.Concat(ArmyTokenAndExertLinesInAGameTests.All)
            .Concat(BolsterAndDiscoverLinesInAGameTests.All).ToLookup(l => l.Action.Family.ScryfallKeyword);
        var rows = F.All.Select(f => (f.ScryfallKeyword, State: f.Proved ? "proved" : "no proof yet"))
            .Concat(F.NotImplemented.Keys.Select(k => (k, "not implemented")))
            .Concat(F.NoSharedAction.Keys.Select(k => (k, "no shared action")));
        foreach (var (keyword, state) in rows)
        {
            var prints = pool.Where(r => r.ScryfallKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase)).ToList();
            output.WriteLine($"{keyword} ({state}): {prints.Count} cards in the pool, {prints.Count(r => defined.Contains(r.Name))} with a definition, "
                + $"{claimed[keyword].Count()} lines claimed");
            prints.Should().NotBeEmpty($"the card data names {keyword}");
        }
    }
}
