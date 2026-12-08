using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4396 — a card taken from outside the game is revealed exactly when the printed text says "reveal"
/// (CR 701.20, 400.11b). Every card built on <c>WishTutorEffect</c>.
/// </summary>
public class WishRevealTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    // Nobody answers for Alice: the wish takes its card with no agent.
    public WishRevealTests() => AgentRegistry.Remove(_alice);

    public void Dispose() => _game.Dispose();

    private static ICard Eligible(string wish) => wish switch
    {
        "Burning Wish" => new Sorcery("Pyroclasm", "{1}{R}"),
        "Cunning Wish" => new Instant("Counterspell", "{U}{U}"),
        "Living Wish" => new Creature("Grizzly Bears", "{1}{G}", 2, 2),
        "Glittering Wish" => new Instant("Lightning Helix", "{R}{W}"),
        _ => new Artifact("Sol Ring", "{1}"),
    };

    private SpellDefinition Definition(string wish) => wish switch
    {
        "Burning Wish" => BurningWishFactory.BuildDefinition(_alice),
        "Cunning Wish" => CunningWishFactory.BuildDefinition(_alice),
        "Living Wish" => LivingWishFactory.BuildDefinition(_alice),
        "Glittering Wish" => GlitteringWishFactory.BuildDefinition(_alice),
        "Death Wish" => DeathWishFactory.BuildDefinition(_alice),
        "Wish" => WishFactory.BuildDefinition(_alice),
        _ => MastermindsAcquisitionFactory.BuildDefinition(_alice),
    };

    [Theory]
    [InlineData("Burning Wish", true)]
    [InlineData("Cunning Wish", true)]
    [InlineData("Living Wish", true)]
    [InlineData("Glittering Wish", true)]
    [InlineData("Death Wish", false)]
    [InlineData("Wish", false)]
    [InlineData("Mastermind's Acquisition", false)]
    public void ACardFromOutsideTheGame_IsRevealedOnlyWhenThePrintedTextSaysSo(string wish, bool reveals)
    {
        var seen = _game.Record<CardRevealedEvent>();
        var card = _game.Place(_alice, (Card)Eligible(wish), ZoneType.Sideboard);

        var chosen = new ChosenSpellParams(
            ModeIndex: wish == "Mastermind's Acquisition" ? MastermindsAcquisitionFactory.ModeWishboard : null,
            X: null,
            Targets: Array.Empty<IReadOnlyList<object>>(),
            Mana: PaymentPlan.Empty,
            AllPlayers: _game.Players);
        foreach (var effect in Definition(wish).EffectFactory(chosen)) effect.Execute();

        _alice.Zones.Hand.GetCards().Should().Contain(card);
        seen.Select(e => e.Card).Should().BeEquivalentTo(reveals ? new ICard[] { card } : Array.Empty<ICard>());
    }
}
