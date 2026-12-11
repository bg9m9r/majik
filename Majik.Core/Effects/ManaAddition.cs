using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Effects;

/// <summary>CR 106.3 and 616.1. Preview and commit the same order on the same addition.</summary>
internal sealed record ManaAddition(Player Player, Player? Controller, object? Source, ManaCost Mana) : IReplaceableEvent
{
    public Player AffectedPlayer => Player;
    public string Outcome => Mana.ToBraceString();
    public string CancelledOutcome => "No mana added";
    internal int Colored => Mana.White + Mana.Blue + Mana.Black + Mana.Red + Mana.Green;
    public int Preference => Mana.Generic + Colored;

    internal IReadOnlyList<ReplacementOrder<ManaAddition>> Orders(ReplacementBus bus) =>
        bus.Orders(this, maxOrders: null);
}

// False Dawn's resolving spell fixes the affected player and replacement color for the turn.
internal sealed class ReplaceColoredMana(Player player, ManaColor color) :
    IReplacementEffect<ManaAddition>, IEndOfTurnExpirable
{
    internal ManaColor Color => color;
    internal Player Controller => player;
    public override string ToString() => $"Add {color} mana";
    public bool OneShot => false;
    public object Tag => this;
    public bool ExpiresAtEndOfTurn => true;
    public bool Applies(ManaAddition intent, IReadOnlyList<object> history) =>
        intent.Controller == player && intent.Source is ICard && intent.Colored > 0;

    public ManaAddition Replace(ManaAddition intent, IReadOnlyList<object> history)
    {
        var mana = intent.Mana;
        var colored = intent.Colored;
        var output = ManaCost.FromPool(new ManaCounts(
            White: color == ManaColor.White ? colored : 0, Blue: color == ManaColor.Blue ? colored : 0,
            Black: color == ManaColor.Black ? colored : 0, Red: color == ManaColor.Red ? colored : 0,
            Green: color == ManaColor.Green ? colored : 0, Colorless: mana.Generic));
        return intent with { Mana = output };
    }
}
