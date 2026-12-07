using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Bot.Tests.Helpers;

/// <summary>
/// A <see cref="TestGame"/> seen from the bot: <see cref="Self"/> is the first
/// seat, on their turn 1 in the precombat main phase, and
/// <see cref="Context"/> is what the game gives them with priority. The Add
/// helpers place hand-made cards as a starting position.
/// </summary>
public sealed class BotTestScenario
{
    public TestGame Game { get; }
    public Player Self => Game.Alice;
    public Player Opponent => Game.Bob;
    public GameContext Context { get; }
    public IEventBus Bus => Game.Services.EventBus;
    public Majik.Core.Stack.Stack Stack => Game.Services.Stack;

    public BotTestScenario(int selfLife = 20, int oppLife = 20)
    {
        Game = new TestGame(alice: new(Life: selfLife), bob: new(Life: oppLife));
        Context = Game.Context(Self);
    }

    public Creature AddCreatureToBattlefield(Player p, string name, int power, int toughness)
    {
        var c = new Creature(name, manaCost: string.Empty, power: power, toughness: toughness);
        c.ChangeOwner(p);
        return Game.Place(p, c);
    }

    public Land AddLandToBattlefield(Player p, string name)
    {
        var l = new Land(name);
        l.ChangeOwner(p);
        l.ChangeController(p);
        // #3673 — the bot reads the engine's offer, whose payment search uses
        // real mana abilities: a test land taps for its basic type's colour
        // by name ("Mountain2" -> {R}), else for {C}.
        var produced = new[] { ("Plains", "{W}"), ("Island", "{U}"), ("Swamp", "{B}"), ("Mountain", "{R}"), ("Forest", "{G}") }
            .FirstOrDefault(t => name.StartsWith(t.Item1, StringComparison.Ordinal)).Item2 ?? "{C}";
        l.AddAbility(new Majik.Core.Abilities.ManaAbility(
            source: l, controller: p, manaGenerated: Majik.Core.ValueObjects.ManaCost.Parse(produced)));
        return Game.Place(p, l);
    }

    public void AddCardToHand(Player p, Card card)
    {
        card.ChangeOwner(p);
        Game.Place(p, card, ZoneType.Hand);
    }

    public Planeswalker AddPlaneswalkerToBattlefield(Player p, string name, int loyalty)
    {
        var pw = new Planeswalker(name, manaCost: string.Empty, startingLoyalty: loyalty);
        pw.ChangeOwner(p);
        return Game.Place(p, pw);
    }
}
