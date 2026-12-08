using FluentAssertions;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.Stack;
using Moq;
using Xunit;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #4453 — CR 707.10c / 115.7: the bot's answer to a spell copy's "choose new
/// targets" prompt. An empty answer keeps the copy's targets.
/// </summary>
public class CopyRetargetPolicyTests
{
    private readonly BotTestScenario _s = new();

    private static Instant Card(string name) => new(name, "{1}");

    private static IReadOnlyList<object> Answer(
        BotTestScenario s, string spell, object[] current, object[] candidates, int slot = 0, int slots = 1) =>
        TargetPolicy.Pick(s.Context, s.Self, new TargetRequest("new target", 0, current.Length, candidates)
        {
            CopyRetarget = new SpellCopyRetarget(Card(spell), current, slot, slots),
        });

    private Majik.Core.Spells.Spell SpellOf(Player p, string name, string cost)
    {
        var card = new Instant(name, cost);
        card.ChangeOwner(p);
        return new Majik.Core.Spells.Spell(card, p, effects: Array.Empty<IEffect>());
    }

    [Theory]
    [InlineData("Giant Growth")]
    [InlineData("Mutagenic Growth")]
    [InlineData("Snakeskin Veil")]
    public void HelpfulSpell_OnTheBotsCreature_IsKept(string pump)
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Wurm", 6, 6);

        Answer(_s, pump, [mine], [mine, theirs]).Should().BeEmpty();
    }

    [Fact]
    public void HelpfulSpell_OnTheOpponentsCreature_MovesToTheBots()
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Wurm", 6, 6);

        Answer(_s, "Giant Growth", [theirs], [mine, theirs]).Should().ContainSingle().Which.Should().BeSameAs(mine);
    }

    [Fact]
    public void HarmfulSpell_OnTheBotsCreature_MovesToTheOpponents()
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Elf", 1, 1);

        Answer(_s, "Lightning Bolt", [mine], [mine, theirs, _s.Self, _s.Opponent])
            .Should().ContainSingle().Which.Should().BeSameAs(theirs);
    }

    [Fact]
    public void HarmfulSpell_WithOnlyTheBotsOtherObjects_IsKept()
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var other = _s.AddCreatureToBattlefield(_s.Self, "Courser", 3, 3);

        Answer(_s, "Lightning Bolt", [mine], [mine, other, _s.Self]).Should().BeEmpty();
        // The current target is gone: still never the bot's own.
        Answer(_s, "Lightning Bolt", [_s.Opponent], [mine, other, _s.Self]).Should().BeEmpty();
    }

    [Fact]
    public void Burn_AtTheFace_StaysWhenNoCreatureWouldDie()
    {
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Bears", 2, 2);

        Answer(_s, "Grapeshot", [_s.Opponent], [theirs, _s.Self, _s.Opponent]).Should().BeEmpty();
    }

    [Fact]
    public void Burn_AtTheFace_MovesToACreatureItKills()
    {
        var elf = _s.AddCreatureToBattlefield(_s.Opponent, "Elf", 1, 1);

        Answer(_s, "Grapeshot", [_s.Opponent], [elf, _s.Self, _s.Opponent])
            .Should().ContainSingle().Which.Should().BeSameAs(elf);
    }

    [Fact]
    public void Burn_ThatWinsAtTheFace_GoesThere()
    {
        var s = new BotTestScenario(oppLife: 3);
        var theirs = s.AddCreatureToBattlefield(s.Opponent, "Bears", 2, 2);

        Answer(s, "Lightning Bolt", [theirs], [theirs, s.Self, s.Opponent])
            .Should().ContainSingle().Which.Should().BeSameAs(s.Opponent);
    }

    [Theory]
    [InlineData("Remand")]
    [InlineData("Counterspell")]
    [InlineData("Mana Leak")]
    public void Counterspell_NeverMovesToTheBotsOwnSpell(string counter)
    {
        var mine = SpellOf(_s.Self, "Big Spell", "{5}{U}");
        var theirs = SpellOf(_s.Opponent, "Small Spell", "{U}");

        Answer(_s, counter, [theirs], [mine, theirs]).Should().BeEmpty("the opponent's spell is the right target");
        Answer(_s, counter, [theirs], [mine]).Should().BeEmpty("the current target is gone; the bot's own spell is no better");
        Answer(_s, counter, [mine], [mine, theirs]).Should().ContainSingle().Which.Should().BeSameAs(theirs);
    }

    [Theory]
    [InlineData("Sign in Blood")]  // draws and loses life: both
    [InlineData("Twincast")]       // neither
    [InlineData("A Card That Does Not Exist")]
    public void SpellOfUnknownEffect_IsKept(string spell)
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Wurm", 6, 6);

        Answer(_s, spell, [mine], [mine, theirs, _s.Self, _s.Opponent]).Should().BeEmpty();
    }

    [Fact]
    public void TwoTargetSlot_ReplacesOnlyTheWorseTarget_WithAsManyTargets()
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var kept = _s.AddCreatureToBattlefield(_s.Opponent, "Wurm", 6, 6);
        var better = _s.AddCreatureToBattlefield(_s.Opponent, "Courser", 3, 3);

        Answer(_s, "Path to Exile", [kept, mine], [mine, kept, better])
            .Should().Equal(kept, better);
    }

    [Theory]
    [InlineData("Giant Growth", "Beneficial")]
    [InlineData("Mutagenic Growth", "Beneficial")]
    [InlineData("Vines of Vastwood", "Beneficial")]
    [InlineData("Lightning Bolt", "Harmful")]
    [InlineData("Fatal Push", "Harmful")]
    [InlineData("Path to Exile", "Harmful")]
    [InlineData("Unsummon", "Harmful")]
    [InlineData("Remand", "Harmful")]
    [InlineData("Thoughtseize", "Harmful")]
    [InlineData("Disfigure", "Harmful")]
    [InlineData("Ephemerate", "Unknown")]
    [InlineData("Reverberate", "Unknown")]
    public void Polarity_IsReadFromTheCardsText(string name, string expected) =>
        TargetEffect.Of(Card(name), new TargetRequest("target", 1, 1, Array.Empty<object>()), 0, 1)
            .Polarity.ToString().Should().Be(expected);

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public void Damage_IsReadPerSlot(int slot, int damage) =>
        TargetEffect.Of(Card("Arc Trail"), new TargetRequest("any target", 1, 1, Array.Empty<object>()), slot, 2)
            .Damage.Should().Be(damage);

    [Fact]
    public void ReturnFromAGraveyardToItsOwnersHand_KeepsTheBotsCard()
    {
        var mine = new Creature("Mine", "{1}", 1, 1);
        mine.ChangeOwner(_s.Self);
        var theirs = new Creature("Theirs", "{5}", 5, 5);
        theirs.ChangeOwner(_s.Opponent);

        Answer(_s, "Pulse of Murasa", [mine], [mine, theirs]).Should().BeEmpty();
        Answer(_s, "Pulse of Murasa", [theirs], [mine, theirs]).Should().Equal(mine);
    }

    [Theory]
    [InlineData("Noxious Revival")]
    [InlineData("Long Road Home")]
    [InlineData("Otherworldly Journey")]
    public void SpellThatCanHelpOrHarm_KeepsItsTarget(string spell)
    {
        var mine = _s.AddCreatureToBattlefield(_s.Self, "Bears", 2, 2);
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Wurm", 6, 6);

        Answer(_s, spell, [mine], [mine, theirs]).Should().BeEmpty();
    }

    [Fact]
    public void BurnOfUnreadAmount_StaysOnTheOpponentsFace()
    {
        var theirs = _s.AddCreatureToBattlefield(_s.Opponent, "Wurm", 6, 6);

        Answer(_s, "Tribal Flames", [_s.Opponent], [_s.Opponent, theirs]).Should().BeEmpty();
        Answer(_s, "Tribal Flames", [_s.Self], [_s.Self, _s.Opponent]).Should().Equal(_s.Opponent);
    }

    [Fact]
    public void CounterCopy_OnAVanishedTarget_MovesToTheOpponentsAbility()
    {
        var ability = new Mock<IStackObject>();
        ability.SetupGet(a => a.Controller).Returns(_s.Opponent);
        var gone = SpellOf(_s.Opponent, "Gone", "{1}");

        Answer(_s, "Consign to Memory", [gone], [ability.Object]).Should().Equal(ability.Object);
    }
}
