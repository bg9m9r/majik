using Majik.TestSupport;
using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DoneRecords;

/// <summary>
/// #4886 (owner decision #4884) — the one guard of the done records. Every
/// card with a definition, and every other card a test claims a line of
/// (#4937), has a record file equal to what the card data and
/// the tests give (<see cref="DoneRecords.Expected()"/>): each printed line,
/// the tests that prove it, the hash of the printed card. So a card with no
/// record, a test that is gone, a line that changed and a line nobody claims
/// all fail here or leave the card refused. Every test a record names plays
/// a real game. The engine refuses every card of the pool without a complete
/// record (<see cref="CardImplementation.NotProved"/>).
/// <para>Write the files with <c>MAJIK_UPDATE_CARD_RECORDS=1</c> (filter
/// <c>CardRecordGuardTests</c>), then build again: the engine reads the
/// records embedded in <c>Majik.Core</c>.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class CardRecordGuardTests(ITestOutputHelper output)
{
    [Fact]
    public void AModalLine_RequiresAPlayedClaimForEveryMode()
    {
        var card = EmbeddedCardRepository.Shared.GetByName("Pick Your Poison")!;
        var line = PrintedLines.Of(card).Single(l => l.IsModal);
        var key = (card.Name, line.Number);
        var first = (key, new LineProofClaim("Proof.First", [1]));
        var second = (key, new LineProofClaim("Proof.Second", [2]));
        var third = (key, new LineProofClaim("Proof.Third", [3]));
        var restriction = (key, new LineProofClaim("Proof.Restriction", [2], IsRestrictionCheck: true));

        Action incomplete = () => DeckValidation.DeckValidation.CheckClaims([first, restriction]);
        incomplete.Should().Throw<InvalidOperationException>().WithMessage("*Pick Your Poison*mode 2, mode 3*");

        var claims = DeckValidation.DeckValidation.CheckClaims([first, second, third, restriction]);
        var record = DoneRecords.Of(card, claims);
        record.Lines.Single(l => l.Line == line.Number).ProvedBy
            .Should().Equal("Proof.First", "Proof.Restriction", "Proof.Second", "Proof.Third");

        var unclaimed = DoneRecords.Of(card, DeckValidation.DeckValidation.CheckClaims([]));
        unclaimed.Lines.Single(l => l.Line == line.Number).IsProved.Should().BeFalse();
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 4 })]
    public void AModalClaim_MustNameAPrintedMode(int[] modes)
    {
        Action claim = () => DeckValidation.DeckValidation.CheckClaims(
            [(("Pick Your Poison", 1), new LineProofClaim("Proof.Invalid", modes))]);

        claim.Should().Throw<InvalidOperationException>().WithMessage("*Pick Your Poison*Proof.Invalid*");
    }

    [Fact]
    public void ATestThatResolvesOneMode_CannotClaimTheOthers()
    {
        var (key, claim) = DeckValidation.DeckValidation.Attributed().Single(entry =>
            entry.Item1 == ("Pick Your Poison", 1)
            && entry.Claim.Test.EndsWith(".PickYourPoison_ArtifactMode_BobSacrificesTheArtifactHeChooses",
                StringComparison.Ordinal));

        Action overclaim = () => DeckValidation.DeckValidation.CheckClaims(
            [(key, claim with { Modes = [1, 2, 3] })], new ModalProofReplay());
        overclaim.Should().Throw<InvalidOperationException>()
            .WithMessage("*Pick Your Poison*did not resolve mode(s) 2, 3*");
    }

    [Fact]
    public void EveryCardWithADefinition_HasItsRecord_AndTheRecordIsCurrent()
    {
        var expected = DoneRecords.Expected();
        var folder = DoneRecords.Folder();
        expected.Keys.GroupBy(CardRecords.FileName, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => string.Join(" / ", g)).Should().BeEmpty("each card has its own file");

        if (Environment.GetEnvironmentVariable(DoneRecords.UpdateVariable) == "1")
        {
            DoneRecords.Write(expected, folder);
            return;
        }

        var differences = DoneRecords.Differences(expected, folder);
        foreach (var d in differences.Take(40)) output.WriteLine(d);
        differences.Should().BeEmpty(
            $"each record under Majik.Core/CardData/Records must match the card data and the [Validates] tests; {GeneratedTables.HowToRegenerate("records")}");

        // What the engine ships is what the source tree holds.
        CardRecords.All.Keys.Should().BeEquivalentTo(expected.Keys, "the records embedded in Majik.Core are these files: build again");
        CardRecords.All.Where(r => CardRecords.Format(r.Value) != CardRecords.Format(expected[r.Key])).Select(r => r.Key)
            .Should().BeEmpty("the records embedded in Majik.Core are these files: build again");
    }

    [Fact]
    public void EveryProofARecordNames_IsARealGameTest()
    {
        var proofs = CardRecords.All.Values.SelectMany(r => r.Lines).SelectMany(l => l.ProvedBy).Distinct(StringComparer.Ordinal).ToList();
        proofs.Should().NotBeEmpty();
        var notReal = new List<string>();
        // A family citation stands only on the card and line the family claims.
        var families = Families.FamilyRegistry.Claims().Select(c => (c.Item1.Card, c.Item1.Line, c.Citation)).ToHashSet();
        notReal.AddRange(CardRecords.All.Values.SelectMany(r => r.Lines.SelectMany(l => l.ProvedBy
                .Where(p => p.StartsWith(CardRecords.FamilyProofPrefix, StringComparison.Ordinal) && !families.Contains((r.Card, l.Line, p)))
                .Select(p => $"{r.Card} line {l.Line}: {p} is no family's claim"))));
        foreach (var proof in proofs.Where(p => !p.StartsWith(CardRecords.FamilyProofPrefix, StringComparison.Ordinal)))
        {
            if (!DoneRecords.IsARealGameTest(proof, out var why)) notReal.Add($"{proof}: {why}");
        }
        notReal.Should().BeEmpty("a line is proved by a test of this assembly that plays a real game");

        DoneRecords.IsARealGameTest("DeckValidationTableTests.TheUnprovedLineList_IsSorted_WellFormed_AndEachEntryNamesAnIssue", out var guard).Should().BeFalse(
            "a test that plays no game proves no line");
        guard.Should().Contain("never builds a game");
        DoneRecords.IsARealGameTest("DeckValidationTableTests.NoSuchTest", out var missing).Should().BeFalse();
        missing.Should().Be("no such test");
        DoneRecords.IsARealGameTest($"{nameof(DoneRecords)}.{nameof(DoneRecords.Expected)}", out var notATest).Should().BeFalse();
        notATest.Should().Be("not a test");
        DoneRecords.IsARealGameTest($"{nameof(CardRecordGuardTests)}.{nameof(ASkippedTest_ProvesNoLine)}", out var skipped).Should().BeFalse();
        skipped.Should().Be("the test is skipped");
        DoneRecords.IsARealGameTest($"{nameof(CardRecordGuardTests)}.{nameof(AnExpectedFailure_ProvesNoLine)}", out var expected).Should().BeFalse();
        expected.Should().Contain("expected failure");
    }

    // The two shapes of a test that passes without proving anything; the
    // guard above refuses each as a proof.
    [Fact(Skip = "A fixture of EveryProofARecordNames_IsARealGameTest: a skipped test proves no line.")]
    public void ASkippedTest_ProvesNoLine() => _ = new Majik.TestSupport.TestGame();

    [Fact]
    public void AnExpectedFailure_ProvesNoLine()
    {
        using var game = new Majik.TestSupport.TestGame();
        try
        {
            Majik.TestSupport.ExpectedFailure.Because(4886, () => game.Alice.Should().NotBeNull());
        }
        catch (Xunit.Sdk.XunitException)
        {
            // The answer is right, so the marker asks to be removed.
            return;
        }
        throw new Xunit.Sdk.XunitException("An ExpectedFailure marker over a right answer must fail.");
    }

    [Fact]
    public void ACardWithADefinition_IsRefused_ExactlyWhenItsRecordLeavesALineOpen()
    {
        var proved = 0;
        var refused = 0;
        var newlyRefused = 0;
        foreach (var row in CardRecords.CardsWithADefinition())
        {
            var record = CardRecords.All.GetValueOrDefault(row.Name);
            var open = record?.Lines.Where(l => !l.IsProved).Select(l => l.Line).ToList();
            var verdict = CardImplementation.NotProved(row.Name);
            if (open is { Count: 0 })
            {
                verdict.Should().BeNull($"every printed line of {row.Name} is proved");
                proved++;
                continue;
            }
            refused++;
            // Refused by this rule alone: the lists of text the engine does not run let it through.
            if (CardImplementation.IsImplementedInFull(row.Name, out _)) newlyRefused++;
            verdict.Should().NotBeNull($"{row.Name} has an unproved line");
            verdict!.Lines.Should().Equal(open, $"the reason of {row.Name} is data: the lines not proved");
            CardImplementation.IsPlayable(row.Name, out var reason).Should().BeFalse(row.Name);
            if (reason == verdict.Reason)
                reason.Should().Contain(row.Name).And.Contain(open!.Count == 1 ? $"line {open[0]} not proved" : "not proved");
        }
        output.WriteLine($"CARD RECORDS: {proved + refused} cards with a definition, {proved} proved, {refused} not proved, of which {newlyRefused} no other rule refuses by name");
        proved.Should().BePositive();

        // No card of the pool: nothing to prove.
        CardImplementation.NotProved("No Such Card").Should().BeNull();
        CardImplementation.NotProved(null).Should().BeNull();
    }

    /// <summary>#4937 — the guard of the whole pool. Every card of it is built
    /// as a player's game builds it and asked for its verdict; one that may be
    /// cast or played has a record with every printed line proved, whether it
    /// has a card definition or is built from its text alone. A change that
    /// makes the engine run more text therefore releases no card by itself.</summary>
    [Fact]
    [ExpectsContainedFault] // building the pool reports each flashback cost the engine cannot pay
    public void EveryCardAPlayerCouldCastOrPlay_HasACompleteDoneRecord()
    {
        var repo = new EmbeddedCardRepository();
        var defined = CardRecords.CardsWithADefinition().Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var released = new List<string>();
        var undefinedOnlyThisRule = new List<CardEntity>();
        var playableNames = new List<string>();
        int cards = 0, playable = 0;
        foreach (var chunk in repo.Search(null, implementedOnly: false, limit: int.MaxValue).Chunk(2000))
        {
            var refused = CardPlayability.RefusedIn(chunk.Select(r => r.Name), repo).ToDictionary(r => r.Name, r => r.Reason, StringComparer.Ordinal);
            foreach (var row in chunk)
            {
                cards++;
                var reason = refused.GetValueOrDefault(row.Name);
                if (reason is not null)
                {
                    if (!defined.Contains(row.Name) && reason == CardImplementation.NotProved(row.Name)?.Reason)
                        undefinedOnlyThisRule.Add(row);
                    continue;
                }
                playable++;
                playableNames.Add(row.Name);
                // A reversible printing is built as its card and judged by that card's record (below).
                var judged = CardOfAReversiblePrinting(row, repo) ?? row;
                if (CardRecords.Judge(judged, CardRecords.All.GetValueOrDefault(judged.Name)) is { } why) released.Add(why.Reason);
            }
        }
        bool IsSpell(CardEntity r) => r.TypeLine.Contains("Instant", StringComparison.Ordinal) || r.TypeLine.Contains("Sorcery", StringComparison.Ordinal);
        output.WriteLine($"POOL: {cards} cards, {playable} playable; refused only as not proved, with no definition: {undefinedOnlyThisRule.Count} "
            + $"({undefinedOnlyThisRule.Count(IsSpell)} instants and sorceries)");
        foreach (var r in released.Take(40)) output.WriteLine(r);
        released.Should().BeEmpty("a card a player can cast or play has every printed line proved in a real game (#4884, #4937)");
        playable.Should().BePositive();

        // One verdict: the deck check refuses none of the cards a game plays,
        // with a definition or without one (the pool's implemented flag is not a rule).
        DeckCheck.Problems(playableNames.Select(n => new Majik.Core.Rules.DeckListEntry(n, 1)).ToList(), [], Majik.Core.Rules.GameFormat.Vintage, repo)
            .Where(p => p.Kind is Majik.Core.Rules.DeckProblemKind.NotImplemented or Majik.Core.Rules.DeckProblemKind.NotPlayable)
            .Select(p => p.Message).Should().BeEmpty("the deck check asks the game's own verdict");
    }

    /// <summary>The card a reversible printing prints on both sides (pool
    /// row "Birds of Paradise // Birds of Paradise", layout reversible_card):
    /// the pool's row of that one name. Null for any other row.</summary>
    private static CardEntity? CardOfAReversiblePrinting(CardEntity row, ICardRepository repo)
    {
        if (row.Layout != "reversible_card" || row.Faces.Count < 2) return null;
        var name = row.Faces[0].Name;
        if (row.Faces.Any(f => f.Name != name) || row.Name == name) return null;
        return repo.GetByName(name) is { } card && card.Name == name ? card : null;
    }

    /// <summary>
    /// A reversible printing a game plays is the card it prints twice, so that
    /// card's record is its proof: built in a game, it has the card's name,
    /// printed characteristics and abilities, and the game's verdict is the
    /// card's own. A printing built as anything else stays refused.
    /// </summary>
    [Fact]
    [ExpectsContainedFault]
    public void AReversiblePrintingAGamePlays_IsBuiltAsTheCardItPrints()
    {
        var repo = new EmbeddedCardRepository();
        var printings = repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Select(row => (Row: row, Card: CardOfAReversiblePrinting(row, repo))).Where(p => p.Card is not null).ToList();
        printings.Should().NotBeEmpty();
        var refused = CardPlayability.RefusedIn(printings.Select(p => p.Row.Name), repo).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var played = printings.Where(p => !refused.Contains(p.Row.Name)).ToList();
        foreach (var (row, card) in played)
        {
            CardImplementation.NotProved(card!.Name).Should().BeNull($"{row.Name} is played, so {card.Name} is proved");
            using var game = new Majik.TestSupport.TestGame(playersGame: true);
            var printing = game.Game.CreateCard(game.Alice, row.Name);
            var single = game.Game.CreateCard(game.Alice, card.Name);
            Shape(printing).Should().Be(Shape(single), $"{row.Name} is built as {card.Name}");
            CardPlayability.Of(printing).IsPlayable.Should().BeTrue();
        }
        output.WriteLine($"reversible printings: {printings.Count}; played as their card: {string.Join(", ", played.Select(p => p.Row.Name))}");

        static string Shape(Majik.Core.Cards.ICard c) => string.Join(" | ", c.Name, c.ManaCost, c.GetType().Name,
            string.Join(",", c.Abilities.Select(a => a.GetType().Name).OrderBy(n => n, StringComparer.Ordinal)),
            c is Majik.Core.Cards.Creature creature ? $"{creature.GetEffectivePower()}/{creature.GetEffectiveToughness()}" : "",
            c is Majik.Core.Cards.Card { MdfcState: not null } ? "two faces" : "one face");
    }

    /// <summary>#4937 — a card with no definition and no record, built from
    /// its text alone: a spell a template binds and a creature with no text. Refused in a
    /// player's game, playable where it gets proved.</summary>
    [Theory]
    [InlineData("Natural Spring", "3GG")]
    [InlineData("Catalog", "2U")] // refused by name until #4937 judged the class
    public async Task InAPlayersGame_ACardWithNoDefinitionAndNoRecordIsNotCast(string name, string mana)
    {
        CardRecords.CardsWithADefinition().Select(r => r.Name).Should().NotContain(name);
        var refusal = new CardRefusal($"{name} is not proved in a game yet: it has no record of proofs.", CardRecords.NotProvedSummary);

        var players = new Majik.TestSupport.TestGame(playersGame: true);
        var refused = players.Place(players.Alice, name, Majik.Core.Zones.ZoneType.Hand);
        players.AddMana(players.Alice, mana);
        CardImplementation.RefusalOf(refused).Should().Be(refusal);
        CardPlayability.Of(refused).Should().Be(new CardPlayability.Verdict(false, refusal.Reason, refusal.Summary));
        (await players.CastAsync(players.Alice, refused, players.Bob)).Should().BeFalse();
        refused.Zone.Should().Be(Majik.Core.Zones.ZoneType.Hand);

        var proving = new Majik.TestSupport.TestGame();
        var cast = proving.Place(proving.Alice, name, Majik.Core.Zones.ZoneType.Hand);
        proving.AddMana(proving.Alice, mana);
        CardImplementation.RefusalOf(cast).Should().BeNull("the harness's game is where the card gets proved");
        (await proving.CastAsync(proving.Alice, cast, proving.Bob)).Should().BeTrue();
    }

    /// <summary>The refusal in a real game: a card that only this rule
    /// refuses is not cast in a player's game, the snapshot and the deck
    /// check say why, and the harness's game casts it.</summary>
    [Fact]
    public async Task InAPlayersGame_AnUnprovedCardIsNotCast_AndTheSnapshotAndTheDeckCheckSayWhy()
    {
        var repo = new EmbeddedCardRepository();
        var simpleCost = new System.Text.RegularExpressions.Regex(@"^(\{[0-9WUBRG]\})+$");
        // A card with a definition (the deck check calls one without it not implemented) and a creature
        // whose text is only keywords, so that the game asks nothing when it is cast, and that every rule
        // but its record lets through: whichever card that is while some card is not proved.
        var row = repo.Search(null, implementedOnly: false, limit: int.MaxValue).OrderBy(r => r.Name, StringComparer.Ordinal).First(r =>
            r.TypeLine.StartsWith("Creature", StringComparison.Ordinal) && simpleCost.IsMatch(r.ManaCost ?? "")
            && r.Faces.Count == 0 && r.Layout == "normal" && EmbeddedCardRepository.HasFactory(r.Name)
            && !string.IsNullOrEmpty(r.OracleText) && !System.Text.RegularExpressions.Regex.IsMatch(r.OracleText, @"[:(]|\b(?:When|Whenever|At|target|enters|each|choose)\b|\n")
            && CardImplementation.NotProved(r.Name) is { } unproved
            && CardPlayability.RefusedIn([r.Name], repo) is [{ } only] && only.Reason == unproved.Reason);
        var mana = row.ManaCost!.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);
        var why = CardImplementation.NotProved(row.Name)!;
        output.WriteLine($"{row.Name}: {why.Reason}");

        var players = new Majik.TestSupport.TestGame(playersGame: true);
        var refused = players.Place(players.Alice, row.Name, Majik.Core.Zones.ZoneType.Hand);
        players.AddMana(players.Alice, mana);
        CardImplementation.IsPlayable(refused, out var reason).Should().BeFalse();
        reason.Should().Be(why.Reason).And.Contain("not proved");
        (await players.CastAsync(players.Alice, refused)).Should().BeFalse("a player's game refuses a card that is not proved");
        refused.Zone.Should().Be(Majik.Core.Zones.ZoneType.Hand);
        CardPlayability.Of(refused).Should().Be(new CardPlayability.Verdict(false, why.Reason, CardRecords.NotProvedSummary));
        // One source of refusals (#4879): the reason and the plain words come from RefusalOf.
        CardImplementation.RefusalOf(refused).Should().Be(new CardRefusal(why.Reason, CardRecords.NotProvedSummary));
        CardImplementation.RefusalOf(row.Name).Should().Be(new CardRefusal(why.Reason, CardRecords.NotProvedSummary));
        var seen = StateSnapshotter.Snapshot(Guid.NewGuid(), 1, Majik.Core.StateMachine.StepStateType.PreCombatMain, players.Alice,
                players.Game.Players, players.Services.Stack, viewer: players.Alice)
            .Players.Single(p => p.Id == players.Alice.Id).Hand.Cards.Single(c => c.InstanceId == refused.InstanceId);
        seen.IsPlayable.Should().BeFalse();
        seen.NotPlayableReason.Should().Be(why.Reason);
        seen.NotPlayableSummary.Should().Be(CardRecords.NotProvedSummary, "a client shows the plain words beside the card");
        CardPlayability.RefusedIn([row.Name], repo).Should().Equal(new CardPlayability.Refused(row.Name, why.Reason, CardRecords.NotProvedSummary));

        CardPlayability.NotPlayableIn([row.Name, "Lightning Bolt"], repo).Should().Equal((row.Name, why.Reason));
        DeckCheck.Problems([new(row.Name, 4), new("Mountain", 56)], [], Majik.Core.Rules.GameFormat.Modern, repo)
            .Should().ContainSingle().Which.Should().Match<Majik.Core.Rules.DeckProblem>(p =>
                p.Kind == Majik.Core.Rules.DeckProblemKind.NotPlayable && p.CardName == row.Name && p.Message.Contains("not proved"));

        var proving = new Majik.TestSupport.TestGame();
        var cast = proving.Place(proving.Alice, row.Name, Majik.Core.Zones.ZoneType.Hand);
        proving.AddMana(proving.Alice, mana);
        CardImplementation.IsPlayable(cast, out _).Should().BeTrue("the harness's game is where the card gets proved");
        CardImplementation.RefusalOf(cast).Should().BeNull();
        (await proving.CastAsync(proving.Alice, cast)).Should().BeTrue();
        new Majik.Core.Game.GameOptions().UnprovedCardsArePlayable.Should().BeTrue("this test project's games prove cards");
        new Majik.Core.Game.GameOptions { UnprovedCardsArePlayable = false }.UnprovedCardsArePlayable.Should().BeFalse();
    }

    /// <summary>The mutation check: take a named test away, or change a
    /// printed line, and the record is no longer the card's.</summary>
    [Fact]
    public void RemovingANamedTest_OrChangingThePrintedText_FailsTheGuard_AndRefusesTheCard()
    {
        const string card = "Lightning Bolt";
        var repo = new EmbeddedCardRepository();
        var row = repo.GetByName(card)!;
        var proofs = DeckValidation.DeckValidation.Proofs();
        var record = DoneRecords.Of(row, proofs);
        record.Lines.Should().OnlyContain(l => l.IsProved, "the seed card is proved");
        CardRecords.Judge(row, record).Should().BeNull();

        var folder = Path.Combine(Path.GetTempPath(), "majik-card-records-" + Guid.NewGuid().ToString("N"));
        try
        {
            var one = new Dictionary<string, CardRecord>(StringComparer.Ordinal) { [card] = record };
            DoneRecords.Write(one, folder);
            DoneRecords.Differences(one, folder).Should().BeEmpty();

            // A named test is removed: its claim goes with it.
            var gone = record.Lines[1].ProvedBy[0];
            var without = proofs.SelectMany(g => g.Select(test => (g.Key, Test: test))).Where(p => p.Test != gone)
                .ToLookup(p => p.Key, p => p.Test);
            var afterRemoval = DoneRecords.Of(row, without);
            DoneRecords.Differences(new Dictionary<string, CardRecord>(StringComparer.Ordinal) { [card] = afterRemoval }, folder)
                .Should().ContainSingle().Which.Should().Contain(card).And.Contain(gone);
            if (record.Lines[1].ProvedBy.Count == 1)
                CardRecords.Judge(row, afterRemoval)!.Lines.Should().Equal(1);

            // The printed text changes (errata): the hash no longer matches.
            var errata = new CardEntity
            {
                Name = row.Name, ManaCost = row.ManaCost, TypeLine = row.TypeLine, Power = row.Power, Toughness = row.Toughness,
                Loyalty = row.Loyalty, Faces = row.Faces, OracleText = row.OracleText!.Replace("3 damage", "4 damage", StringComparison.Ordinal),
            };
            errata.OracleText.Should().NotBe(row.OracleText);
            DoneRecords.Differences(new Dictionary<string, CardRecord>(StringComparer.Ordinal) { [card] = DoneRecords.Of(errata, proofs) }, folder)
                .Should().ContainSingle().Which.Should().Contain(card);
            CardRecords.Judge(errata, record)!.Why.Should().Be("its printed text changed after it was proved");

            // No record at all, a record of no card, and a line with no proof.
            CardRecords.Judge(row, null)!.Why.Should().Be("it has no record of proofs");
            DoneRecords.Differences(new Dictionary<string, CardRecord>(StringComparer.Ordinal), folder)
                .Should().ContainSingle().Which.Should().Contain("a record of no card");
            File.Delete(Path.Combine(folder, CardRecords.FileName(card)));
            DoneRecords.Differences(one, folder).Should().ContainSingle().Which.Should().Contain("no record");
            var open = record with { Lines = record.Lines.Select(l => l.Line == 1 ? l with { ProvedBy = [] } : l).ToList() };
            CardRecords.Judge(row, open)!.Should().Match<UnprovedCard>(u => u.Why == "line 1 not proved" && u.Lines.SequenceEqual(new[] { 1 }));
            CardRecords.Parse(CardRecords.Format(open)).Should().BeEquivalentTo(open);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The count for the pull request and for a status report: per
    /// built-in deck, the main-deck cards a game still plays.</summary>
    [Fact]
    public void Report_EachBuiltInDeck_WithTheCardsAGameRefuses()
    {
        var repo = new EmbeddedCardRepository();
        foreach (var archetype in BotDeckCatalog.AllArchetypes)
        {
            var a = BotDeckAvailability.Of(archetype, repo);
            output.WriteLine($"DECK {archetype}: {a.PlayableCards} of {a.MainDeckCards} main-deck cards playable, {(a.IsAvailable ? "available" : "unavailable")}; refused: "
                + string.Join("; ", a.Refused.Select(r => $"{r.Copies} {r.Name}{(r.NotProved ? "" : " (other)")}")));
            a.PlayableCards.Should().Be(a.MainDeckCards - a.Refused.Sum(r => r.Copies));
            a.IsAvailable.Should().Be(a.PlayableCards >= Majik.Core.Rules.DeckValidator.ConstructedMinimum);
        }
    }
}
