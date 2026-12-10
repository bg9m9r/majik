using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// The helpers each scenario of line-shape proof design 4.6 needs, so a family's cells say only
/// what is particular to the node: a control change (<see cref="ControlledNotOwned"/>), a game of
/// three seats, a source that leaves before resolution, a stock replacement effect and a copy of
/// a spell. Every one goes through the engine's own moves, casts and resolutions.
/// </summary>
public static class ScenarioKit
{
    /// <summary>Distinct cards from the top, so a test can say which card went where.</summary>
    public static readonly string[] Library =
    [
        "Mountain", "Island", "Swamp", "Forest", "Plains", "Grizzly Bears", "Hill Giant", "Lightning Bolt",
        "Shock", "Mountain", "Island", "Swamp", "Forest", "Plains", "Mountain", "Island", "Swamp", "Forest",
        "Plains", "Mountain", "Island", "Swamp",
    ];

    /// <summary>A stock enchantment that doubles the life its controller gains (CR 614, 119.6).</summary>
    public const string LifeGainReplacement = "Boon Reflection";

    /// <summary>A stock enchantment that exiles what would go to a graveyard (CR 614).</summary>
    public const string GraveyardReplacement = "Rest in Peace";

    /// <summary>A stock card that copies an instant or sorcery spell (CR 707.10).</summary>
    public const string SpellCopier = "Reverberate";

    /// <summary>CR 108.3, 109.5, 110.2 — <paramref name="owner"/>'s card is put onto the battlefield under
    /// <paramref name="controller"/>'s control.</summary>
    public static Permanent Steal(TestGame game, Player owner, Player controller, string name) =>
        ControlledNotOwned.Put(game, owner, controller, name);

    /// <summary>CR 113.7a, 608.2h — <paramref name="card"/> leaves the battlefield while what it caused is on the stack.</summary>
    public static void Leave(TestGame game, ICard card, ZoneType to = ZoneType.Graveyard)
    {
        using var scope = game.Game.EnterScope();
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, to);
    }

    /// <summary>A stock replacement effect: the card enters under <paramref name="player"/>'s control and is in force.</summary>
    public static async Task<Card> PutReplacement(TestGame game, Player player, string name)
    {
        var card = await game.EnterAsync(player, name);
        await game.ResolveAsync();
        return card;
    }

    public static async Task<Card> Cast(TestGame game, Player player, string name, string mana, params object[] targets)
    {
        var card = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, mana);
        (await game.CastAsync(player, card, targets)).Should().BeTrue($"{name} is cast");
        return card;
    }

    /// <summary>CR 707.10 — the spell is cast, copied with the same targets, and both resolve.</summary>
    public static async Task CastAndCopy(TestGame game, string name, string mana, params object[] targets)
    {
        await Cast(game, game.Alice, name, mana, targets);
        var spell = game.Services.Stack.GetAll().Single();
        var copier = game.Place(game.Alice, SpellCopier, ZoneType.Hand);
        game.AddMana(game.Alice, "RR");
        // The copier's target, then "you may choose new targets for the copy": the same ones.
        game.Script(game.Alice).QueueTargets([spell]);
        foreach (var target in targets) game.Script(game.Alice).QueueTargets([target]);
        (await game.CastAsync(game.Alice, copier)).Should().BeTrue("the spell is copied");
        await game.ResolveAsync();
    }

    /// <summary>CR 102.3, 800.4 — what a seat holds is what it held: the node touched only the seats it names.</summary>
    public static void Unchanged(Snapshot before, Snapshot after, params int[] seats)
    {
        foreach (var seat in seats) after[seat].Should().BeEquivalentTo(before[seat], $"seat {seat} is not named by the node");
    }
}
