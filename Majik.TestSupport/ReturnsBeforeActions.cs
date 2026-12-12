using System.Diagnostics;
using System.Reflection;
using Majik.Core.Game;

namespace Majik.TestSupport;

/// <summary>
/// CR 610.3 (#5516): a card exiled "until this leaves" returns immediately after the departure,
/// so no game action starts while that return is owed. Reports each one that does, with the
/// engine method that made the departure. A test that moves a permanent itself is no finding:
/// the game it arranged settles the return at its next check.
/// </summary>
public static class ReturnsBeforeActions
{
    // What carries a departure out, not what asked for it.
    private static readonly HashSet<string> Carriers =
    [
        "ZoneService", "ZoneManager", "TriggerManager", "EventBus", "Fx", "OracleSpellBinder", "SacrificeCostHelper",
    ];

    // The places MJKB14 lets move a permanent because the game's next check settles the return.
    private static readonly HashSet<string> SettledByTheNextCheck = ["Game.LeaveWithEverything", "ControlGrant.Settle"];

    /// <summary>Watch <paramref name="game"/>; <paramref name="report"/> gets each finding.</summary>
    public static void Observe(Game game, Action<string> report)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(report);
        game.Services.Triggers.ActionBeforeReturn += (action, departure) =>
        {
            if (Origin(departure) is { } origin)
                report($"{action} before the return owed by {origin}'s departure (CR 610.3)");
        };
    }

    private static string? Origin(StackTrace? departure)
    {
        foreach (var frame in departure?.GetFrames() ?? [])
        {
            if (frame.GetMethod() is not { DeclaringType: { } declared } method) continue;
            var type = declared;
            var name = method.Name;
            // A lambda or an async body belongs to the method it was written in.
            while (type.DeclaringType is { } outer && type.Name.Contains('<'))
            {
                if (type.Name.IndexOf('>') is > 1 and var end) name = type.Name[1..end];
                type = outer;
            }
            if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true || Carriers.Contains(type.Name)
                || type.DeclaringType == typeof(Majik.Core.Services.ZoneService)) continue;
            if (type.Assembly != typeof(Game).Assembly) return null;
            var origin = $"{type.Name}.{name}";
            return SettledByTheNextCheck.Contains(origin) ? null : origin;
        }
        return null;
    }
}
