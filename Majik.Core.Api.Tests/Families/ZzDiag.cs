using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

public sealed class ZzDiag(ITestOutputHelper output)
{
    [Fact]
    public async Task Mantle()
    {
        using var game = new TestGame();
        var card = (Permanent)game.Place(game.Alice, "Paradise Mantle");
        var first = (Permanent)game.Place(game.Alice, "Siege Mastodon");
        var second = (Permanent)game.Place(game.Alice, "Scaled Wurm");
        foreach (var p in new[] { card, first, second })
            output.WriteLine($"{p.Name}: tapped={p.IsTapped} abilities={string.Join(", ", p.Abilities.Select(a => a.GetType().Name))}");
        var equip = card.Abilities.OfType<EquipActivatedAbility>().Single();
        output.WriteLine($"costs={string.Join(", ", equip.Costs.Select(c => c.GetType().Name + ":" + c))} provider={equip.CostProvider(card)}");
        var ok = await game.ActivateAsync(game.Alice, equip, first);
        output.WriteLine($"ok={ok} stack={game.Services.Stack.GetAll().Count} pool empty={game.Alice.ManaPool.IsEmpty}");
        foreach (var p in new[] { card, first, second })
            output.WriteLine($"{p.Name}: tapped={p.IsTapped} abilities={string.Join(", ", p.Abilities.Select(a => a.GetType().Name))}");
    }
}
