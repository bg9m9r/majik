using System.Linq;
using FluentAssertions;
using Majik.Core.CardData.Definitions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4908 — CR 205.2a, 115.1, 601.2c, 608.2b: a target phrase that joins
/// types is read exactly. Types side by side are all required ("artifact
/// creature"), a list offers each alternative with its own describing words
/// ("land or nonblack creature"), "non-" excludes, and a positive "token" is
/// applied. A wording the reader cannot read exactly is reported, never read
/// as a wider one.
/// </summary>
public class CompoundTypeTargetTests
{
    private readonly TestGame _game = new();

    private GameContext Ctx() => _game.Context();

    private string[] Offered(string phrase)
    {
        var pool = TargetCandidateService.GatherCandidates(phrase, Ctx(), _game.Alice);
        return pool.OfType<ICard>().Select(c => c is Permanent { IsToken: true } ? "token " + c.Name : c.Name)
            .OrderBy(n => n, System.StringComparer.Ordinal).ToArray();
    }

    private void Board(params string[] names)
    {
        foreach (var n in names) _game.Place(_game.Bob, n);
    }

    [Theory]
    [InlineData("target artifact creature", "Ornithopter")]
    [InlineData("target enchantment creature", "Nyxborn Courser")]
    [InlineData("target artifact land", "Darksteel Citadel")]
    [InlineData("target noncreature artifact", "Darksteel Citadel,Darksteel Relic,Smuggler's Copter")]
    [InlineData("target nonartifact creature", "Dryad Arbor,Grizzly Bears,Nyxborn Courser")]
    [InlineData("target creature or Vehicle", "Dryad Arbor,Grizzly Bears,Nyxborn Courser,Ornithopter,Smuggler's Copter")]
    [InlineData("target artifact or enchantment", "Darksteel Citadel,Darksteel Relic,Glorious Anthem,Nyxborn Courser,Ornithopter,Smuggler's Copter")]
    [InlineData("target artifact, creature, enchantment, or planeswalker",
        "Darksteel Citadel,Darksteel Relic,Dryad Arbor,Glorious Anthem,Grizzly Bears,Jace Beleren,Nyxborn Courser,Ornithopter,Smuggler's Copter")]
    [InlineData("target nonland permanent", "Darksteel Relic,Glorious Anthem,Grizzly Bears,Jace Beleren,Nyxborn Courser,Ornithopter,Smuggler's Copter")]
    [InlineData("up to two target artifact creatures", "Ornithopter")]
    [InlineData("target Forest or Plains", "Dryad Arbor,Forest")]
    [InlineData("target creature, planeswalker, or Clue", "Dryad Arbor,Grizzly Bears,Jace Beleren,Nyxborn Courser,Ornithopter")]
    [InlineData("target creature or Food", "Dryad Arbor,Grizzly Bears,Nyxborn Courser,Ornithopter")]
    [InlineData("target artifact creature or enchantment land", "Ornithopter")]
    public void APhraseThatJoinsTypes_OffersExactlyWhatItNames(string phrase, string expected)
    {
        Board("Grizzly Bears", "Darksteel Relic", "Ornithopter", "Glorious Anthem", "Nyxborn Courser", "Forest",
            "Darksteel Citadel", "Dryad Arbor", "Jace Beleren", "Smuggler's Copter");

        Offered(phrase).Should().Equal(expected.Split(','));
        TargetCandidateService.UnreadRestriction(phrase).Should().BeNull("the reader applies every word of it");
    }

    [Fact]
    public void ADescribingWordOfOneAlternative_IsThatAlternativesAlone()
    {
        // Swamp is no creature; Typhoid Rats is a black creature.
        Board("Grizzly Bears", "Typhoid Rats", "Swamp", "Darksteel Relic");

        Offered("target land or nonblack creature").Should().Equal("Grizzly Bears", "Swamp");
    }

    [Fact]
    public void CreatureToken_OffersOnlyTokens()
    {
        Board("Grizzly Bears");
        var token = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        token.MarkAsToken();

        Offered("target creature token").Should().Equal("token Grizzly Bears");
        TargetCandidateService.UnreadRestriction("target creature token").Should().BeNull();
    }

    [Fact]
    public void ArtifactCreature_GoesByCurrentTypes_AndStopsBeingLegalWhenTheTypeIsLost()
    {
        // CR 613.1d — the types a permanent has now; CR 608.2b — rechecked on resolution.
        var bears = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var spec = TargetSpec.Target("target artifact creature");
        var chooser = new TargetChooser(_game.Alice);
        TargetEvaluator.Candidates(spec, Ctx(), chooser).Should().NotContain(bears);

        var becomesArtifact = new AddCardTypeEffect(bears, CardType.Artifact);
        _game.Services.Effects.Register(becomesArtifact);
        TargetEvaluator.Candidates(spec, Ctx(), chooser).Should().Contain(bears, "it is an artifact creature now");
        TargetEvaluator.StillLegal(spec, bears, Ctx(), chooser).Should().BeTrue();

        _game.Services.Effects.Unregister(becomesArtifact);
        TargetEvaluator.StillLegal(spec, bears, Ctx(), chooser).Should().BeFalse(
            "a target that stopped being an artifact is illegal on resolution (CR 608.2b)");
    }

    [Theory]
    [InlineData("target artifact")]
    [InlineData("target artifact or enchantment")]
    [InlineData("target artifact or land")]
    [InlineData("target artifact, enchantment, or land")]
    public void ASingleTypeAndAList_GoByCurrentTypes_AndStopBeingLegalWhenTheTypeIsLost(string phrase)
    {
        // CR 613.1d, 608.2b — the same read as "artifact creature": the types
        // the permanent has now, in the pool and in the recheck.
        var bears = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var spec = TargetSpec.Target(phrase);
        var chooser = new TargetChooser(_game.Alice);
        TargetEvaluator.Candidates(spec, Ctx(), chooser).Should().NotContain(bears);

        var becomesArtifact = new AddCardTypeEffect(bears, CardType.Artifact);
        _game.Services.Effects.Register(becomesArtifact);
        TargetEvaluator.Candidates(spec, Ctx(), chooser).Should().Contain(bears, "it is an artifact now");
        TargetCandidateService.BuildLegalityPredicate(phrase)!(bears).Should().BeTrue();

        _game.Services.Effects.Unregister(becomesArtifact);
        TargetEvaluator.StillLegal(spec, bears, Ctx(), chooser).Should().BeFalse();
        TargetCandidateService.BuildLegalityPredicate(phrase)!(bears).Should().BeFalse();
    }

    [Fact]
    public void AnObjectMatchesAList_WhenItMatchesOneAlternative_WithThatAlternativesWordsOnly()
    {
        // CR 303.4c, 704.5m — what an Aura's enchant line asks of its host
        // ("Enchant creature or Vehicle"): a creature that is no Vehicle is one
        // alternative; the Vehicle's subtype is not asked of it.
        var bears = _game.Place(_game.Bob, "Grizzly Bears");
        var copter = _game.Place(_game.Bob, "Smuggler's Copter");
        var relic = _game.Place(_game.Bob, "Darksteel Relic");
        var rats = _game.Place(_game.Bob, "Typhoid Rats");
        var swamp = _game.Place(_game.Bob, "Swamp");
        var mine = _game.Place(_game.Alice, "Grizzly Bears");

        TargetCandidateService.MatchesPhrase(bears, "target creature or Vehicle", _game.Alice).Should().BeTrue();
        TargetCandidateService.MatchesPhrase(copter, "target creature or Vehicle", _game.Alice).Should().BeTrue();
        TargetCandidateService.MatchesPhrase(relic, "target creature or Vehicle", _game.Alice).Should().BeFalse();

        TargetCandidateService.MatchesPhrase(swamp, "target land or nonblack creature", _game.Alice).Should().BeTrue();
        TargetCandidateService.MatchesPhrase(bears, "target land or nonblack creature", _game.Alice).Should().BeTrue();
        TargetCandidateService.MatchesPhrase(rats, "target land or nonblack creature", _game.Alice).Should().BeFalse();

        // CR 109.5 — a controller stated once after the list is every alternative's.
        TargetCandidateService.MatchesPhrase(mine, "target artifact or creature you control", _game.Alice).Should().BeTrue();
        TargetCandidateService.MatchesPhrase(bears, "target artifact or creature you control", _game.Alice).Should().BeFalse();
        TargetCandidateService.MatchesPhrase(relic, "target artifact or creature you control", _game.Alice).Should().BeFalse();
    }

    [Theory]
    [InlineData("target permanent or player")]
    [InlineData("target creature or player or permanent")]
    public void AWordingTheReaderCannotReadExactly_IsReported_NotReadWider(string phrase)
    {
        (TargetCandidateService.UnreadRestriction(phrase) is not null
         || TargetCandidateService.Classify(phrase) == TargetCategory.None)
            .Should().BeTrue("CR 115.1: an unread wording is refused, never offered a broader target");
    }

    [Fact]
    public void ADescriptionAfterTheList_IsEveryAlternatives()
    {
        TargetCandidateService.UnreadRestriction("target spell or permanent that's red or green").Should().BeNull();
    }

    [Fact]
    public void AnUnknownFilterKey_HasNoLegalTarget()
    {
        var bears = _game.Place(_game.Bob, "Grizzly Bears");

        TargetFilters.Matches("no_such_filter", bears).Should().BeFalse();
        TargetFilters.Matches("no_such_filter", _game.Bob).Should().BeFalse(
            "an unknown filter is never read as \"any target\" (CR 115.1)");
    }

    [Theory]
    [InlineData("Destroy target artifact creature.", "target artifact creature", true)]
    [InlineData("Destroy target artifact creature.", "target creature", false)]
    [InlineData("Destroy target artifact creature.", "target artifact", false)]
    [InlineData("Return target creature or Vehicle to its owner's hand.", "target creature", false)]
    [InlineData("Tap target creature you control.", "target creature", false)]
    [InlineData("Target opponent discards a card.", "target player", false)]
    [InlineData("It deals 3 damage divided as you choose among one, two, or three targets.", "any target", true)]
    [InlineData("Destroy up to two target creatures.", "target creature", true)]
    public void ATemplatesTargetPhrase_IsPrintedOnlyWhenTheCardSaysExactlyThat(string text, string phrase, bool printed)
    {
        PrintedTargets.IsPrinted(text, phrase).Should().Be(printed);
    }
}
