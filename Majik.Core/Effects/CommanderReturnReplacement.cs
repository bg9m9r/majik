using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 903.9b — if a commander would be put into its owner's hand or library
/// from anywhere, its owner may put it into the command zone instead. A
/// replacement effect of the game's rules, one for each commander card
/// (<see cref="Register"/>), on the game's <see cref="ReplacementBus"/> like
/// any card's: it takes its turn in the order of CR 616.1.
/// <list type="bullet">
/// <item>It follows the card, not the object (CR 903.3): a face-down permanent
/// or a back face that is the commander is covered, a copy of it is not
/// (<see cref="CommanderState.Of(Cards.ICard)"/>).</item>
/// <item>The owner answers, whoever controls the object, and is always asked
/// (<see cref="AsksOnEveryPath"/>): there is no answer the game gives for
/// them.</item>
/// <item>It may apply more than once to one event, the stated exception to
/// CR 614.5 (<see cref="MayApplyMoreThanOnce"/>): declined for the hand, it is
/// offered again if another replacement then sends the card to the library.</item>
/// </list>
/// A graveyard or exile is not replaced: the commander goes there first, and a
/// state-based action lets it go on (CR 903.9a,
/// <see cref="Rules.Sba.Checks.CommanderReturnCheck"/>).
/// </summary>
public sealed class CommanderReturnReplacement : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    private readonly ReplacementBus _bus;
    private readonly CommanderState _commanders;
    private readonly CommanderInfo _commander;

    private CommanderReturnReplacement(ReplacementBus bus, CommanderState commanders, CommanderInfo commander)
    {
        _bus = bus;
        _commanders = commanders;
        _commander = commander;
    }

    /// <summary>Register the replacement of every commander of
    /// <paramref name="game"/> on its bus. A game is given them once, as it is
    /// built: a live game and a simulated copy alike.</summary>
    internal static void Register(Game.Game game)
    {
        foreach (var commander in game.Commanders.Commanders)
            game.Services.Replacements.Register(
                new CommanderReturnReplacement(game.Services.Replacements, game.Commanders, commander));
    }

    /// <summary>The commander card this is the replacement of.</summary>
    public Guid Commander => _commander.Card;

    public bool OneShot => false;
    public object? Tag => null;
    public bool RequiresChoice => true;
    public bool AsksOnEveryPath => true;
    public bool MayApplyMoreThanOnce => true;

    /// <summary>What a player ordering replacements reads (CR 616.1).</summary>
    public string? SourceName => "Commander (CR 903.9b)";

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent.ToZone is ZoneType.Hand or ZoneType.Library
        && intent.FromZone != intent.ToZone
        && _commanders.Of(intent.Card) is { } moving && moving.Card == _commander.Card
        && CommandZoneReturn.OwnerOf(_commander, intent.Card) is not null;

    // A move with no context to await through: the game asks and its thread
    // waits for the owner, as it does for an order of replacements (CR 616.1).
    // With no game running nobody can be asked, and nothing is replaced.
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        _bus.AskNow is { } ask && ask(ct => OwnerWantsItAsync(intent, ct).AsTask())
            ? InCommandZone(intent)
            : intent;

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(
        ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx) =>
        await OwnerWantsItAsync(intent, ctx.Ct).ConfigureAwait(false) ? InCommandZone(intent) : intent;

    /// <summary>Not known before the owner answers; an order is never tried
    /// through it (<see cref="ReplacementBus.Orders{TIntent}"/>).</summary>
    public ZoneMoveIntent? Preview(ZoneMoveIntent intent, IReadOnlyList<object> history) => intent;

    public string? Instead(ZoneMoveIntent intent) => "its owner may put it into the command zone instead";

    private ValueTask<bool> OwnerWantsItAsync(ZoneMoveIntent intent, CancellationToken ct)
    {
        var owner = CommandZoneReturn.OwnerOf(_commander, intent.Card);
        if (owner is null) return ValueTask.FromResult(false);
        var question = CommandZoneReturn.QuestionInsteadOf(CommandZoneReturn.NameOf(intent.Card), intent.ToZone);
        return CommandZoneReturn.AskOwnerAsync(owner, intent.Card, question, ct);
    }

    /// <summary>The move, ending in the command zone: nothing of an entry onto
    /// the battlefield is left on it.</summary>
    private static ZoneMoveIntent InCommandZone(ZoneMoveIntent intent) =>
        intent with { ToZone = ZoneType.Command, Controller = null, EntersTapped = false };
}
