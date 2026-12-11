using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>CR 310.8, 310.11a. The entry designation and its legal seat choices.</summary>
internal static class BattleProtection
{
    internal static Player? Protector(Permanent battle) =>
        (battle.Controller ?? battle.Owner)?.Game?.Players.FirstOrDefault(p => p.Id == battle.BattleProtectorId);

    internal static IReadOnlyList<Player> Candidates(Player controller, bool siege, IReadOnlyList<Player> players) =>
        siege ? players.Where(p => p != controller && !p.HasLost).ToArray()
            : controller.HasLost ? [] : [controller];

    internal static async ValueTask<ZoneMoveIntent> BeforeEntryAsync(ZoneMoveIntent intent, ResolutionContext ctx)
    {
        var candidates = EnteringCandidates(intent);
        if (candidates.Count <= 1) return WithProtector(intent, candidates.Count == 1 ? candidates[0] : null);
        var controller = intent.Controller ?? intent.Card.Controller ?? intent.Card.Owner!;
        var chosen = await ctx.Decisions.ChooseOpponent(controller, candidates, Question(intent.Card),
            ctx.Game?.AsSeenBy(controller), source: intent.Card, ct: ctx.Ct).ConfigureAwait(false);
        return WithProtector(intent, chosen);
    }

    internal static ZoneMoveIntent BeforeEntry(ZoneMoveIntent intent)
    {
        if (intent.BattleProtectorId is not null) return intent;
        var candidates = EnteringCandidates(intent);
        if (candidates.Count > 1)
            throw new UnsupportedGameActionException($"Choosing a protector for {intent.Card.Name} requires an awaited battlefield entry.");
        return WithProtector(intent, candidates.Count == 1 ? candidates[0] : null);
    }

    internal static string Question(ICard battle) => $"Choose a protector for {battle.Name}";

    private static ZoneMoveIntent WithProtector(ZoneMoveIntent intent, Player? player) =>
        player is null ? intent : intent with { BattleProtectorId = player.Id };

    private static IReadOnlyList<Player> EnteringCandidates(ZoneMoveIntent intent)
    {
        if (intent.ToZone != ZoneType.Battlefield || intent.FromZone == ZoneType.Battlefield ||
            intent.Card is not Permanent { IsFaceDown: false } permanent ||
            (intent.Controller ?? permanent.Controller ?? permanent.Owner) is not { } controller) return [];
        var values = EntryCounters.EnteringCopy(permanent)?.ActiveValues?.Spec.Values;
        var printed = permanent.PrintedDefinition?.Faces[intent.EnteringFaceOrdinal].Printed;
        var types = values?.Types.AsEnumerable() ?? printed?.Types.AsEnumerable() ?? CurrentTypes.Types(permanent);
        if (!types.Contains(CardType.Battle)) return [];
        var subtypes = values?.Subtypes.AsEnumerable() ?? printed?.Subtypes.AsEnumerable() ?? CurrentTypes.Subtypes(permanent);
        return Candidates(controller, subtypes.Contains(CardSubtype.Siege), controller.Game?.Players ?? []);
    }
}
