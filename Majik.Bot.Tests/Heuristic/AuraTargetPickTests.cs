using FluentAssertions;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #4191: the bot casts an Aura through the live definition and picks a
/// sensible target. Utopia Sprawl (EldraziRamp) goes on its own Forest, not
/// the opponent's. Pacifism (removal) goes on the opponent's creature.
/// </summary>
public class AuraTargetPickTests
{
    private static Majik.Core.Game.SpellDefinition Definition(BotTestScenario s, ScryfallCardFactory factory, string aura)
    {
        var card = factory.Create(aura, s.Self);
        return factory.LookupSpellDefinition(aura, s.Self, raw => raw, stack: null, card: card)!;
    }

    private static Permanent Put(ScryfallCardFactory factory, Majik.Core.Players.Player p, string name)
    {
        var c = factory.Create(name, p);
        p.Zones.Battlefield.AddCard(c);
        return (Permanent)c;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UtopiaSprawl_GoesOnTheBotsOwnForest(bool opponentFirst)
    {
        var s = new BotTestScenario();
        var players = opponentFirst ? new[] { s.Opponent, s.Self } : new[] { s.Self, s.Opponent };
        var factory = new ScryfallCardFactory(new EmbeddedCardRepository(), players: () => players);
        var theirs = Put(factory, s.Opponent, "Forest");
        var mine = Put(factory, s.Self, "Forest");

        var request = Definition(s, factory, "Utopia Sprawl").TargetRequests.Single();
        request.LegalCandidates.Should().Contain(theirs).And.Contain(mine, "both Forests are legal (Enchant Forest)");

        TargetPolicy.Pick(s.Context, s.Self, request).Should().Equal(mine);
    }

    [Fact]
    public void Pacifism_GoesOnTheOpponentsCreature()
    {
        var s = new BotTestScenario();
        var players = new[] { s.Self, s.Opponent };
        var factory = new ScryfallCardFactory(new EmbeddedCardRepository(), players: () => players);
        Put(factory, s.Self, "Grizzly Bears");
        var theirs = Put(factory, s.Opponent, "Grizzly Bears");

        var request = Definition(s, factory, "Pacifism").TargetRequests.Single();

        TargetPolicy.Pick(s.Context, s.Self, request).Should().Equal(theirs);
    }
}
