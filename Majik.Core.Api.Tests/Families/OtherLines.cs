using Majik.Core.CardData;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// A family's proof plays every card that prints the family's line, and a
/// card's other lines may ask its controller something on the way (a target
/// for what it does as it enters, or as it is tapped for mana). The answers
/// here let the game go on; what those other lines do is their own proof's.
/// </summary>
internal static class OtherLines
{
    public static void Answer(TestGame game, CardEntity row) => Answer(game, row, game.Alice, game.Bob);

    /// <summary>Queues <paramref name="you"/>'s answers for the prompts of <paramref name="row"/>'s
    /// other lines: the opponent for a line that targets a player, and a
    /// creature card in your graveyard for one that targets such a card.</summary>
    public static void Answer(TestGame game, CardEntity row, Player you, Player opponent)
    {
        var text = row.OracleText ?? "";
        if (text.Contains("target opponent", StringComparison.Ordinal) || text.Contains("target player", StringComparison.Ordinal))
        {
            for (var i = 0; i < 3; i++) game.Script(you).QueueTargets([opponent]);
        }
        else if (text.Contains("card from your graveyard", StringComparison.Ordinal))
        {
            var bears = game.Place(you, "Grizzly Bears", ZoneType.Graveyard);
            game.Script(you).QueueYesNo(true);
            game.Script(you).QueueTargets([bears]);
        }
    }
}
