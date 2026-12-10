using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4396 — the bot weighs the whole wish choice (outside the game and face-up exile, Karn, the Great
/// Creator's -2), not the first card listed.
/// </summary>
public class WishPickTests
{
    private readonly TestGame _game = new();
    private Player _bot => _game.Alice;

    private ICard Put(string name, ZoneType zone)
    {
        return _game.Place(_bot, name, zone);
    }

    private async Task<ICard?> TakeAsync()
    {
        for (var i = 0; i < 6; i++) Put("Wastes", ZoneType.Battlefield);
        var tutor = new WishTutorEffect(WishTutorEffect.Predicates.ArtifactCard, includeFaceUpExile: true);
        return await tutor.ResolveAsync(
            _bot, Majik.Core.Decisions.AgentDecisions.Of(new BotPlayerAgent(_bot, new BotConfig("EldraziTron"))), game: null);
    }

    [Fact]
    public async Task TheBetterCardInExile_IsTakenOverAWorseSideboardCard()
    {
        var needle = Put("Pithing Needle", ZoneType.Sideboard);
        var engine = Put("Wurmcoil Engine", ZoneType.Exile);

        (await TakeAsync()).Should().BeSameAs(engine);

        engine.Zone.Should().Be(ZoneType.Hand);
        needle.Zone.Should().Be(ZoneType.Sideboard);
    }

    [Fact]
    public async Task TheBetterSideboardCard_IsTakenOverAWorseExiledCard()
    {
        Put("Pithing Needle", ZoneType.Exile);
        var engine = Put("Wurmcoil Engine", ZoneType.Sideboard);

        (await TakeAsync()).Should().BeSameAs(engine);
    }

    [Fact]
    public async Task WithNothingInExile_TheDecksSideboardOrderStands()
    {
        // Sideboard lists put the card to wish for first (RubyStorm's Grapeshot).
        var first = Put("Pithing Needle", ZoneType.Sideboard);
        Put("Wurmcoil Engine", ZoneType.Sideboard);

        (await TakeAsync()).Should().BeSameAs(first);
    }
}
