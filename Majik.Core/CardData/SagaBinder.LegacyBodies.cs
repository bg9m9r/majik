using System.Collections.Frozen;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData;

public static partial class SagaBinder
{
    private sealed record BodyContext(Permanent Source, ContinuousEffectsService? Effects, ZoneService? Zones,
        TriggerManager? Triggers, IEventBus? Events, Func<int>? RummageChoice, Func<ManaColor>? ColorChoice);

    // #3845 replaces these bodies with chapters read from their printed text.
    private static readonly FrozenDictionary<string, Func<BodyContext, Func<int, ResolutionContext, ValueTask>>> LegacyBodies =
        new Dictionary<string, Func<BodyContext, Func<int, ResolutionContext, ValueTask>>>(StringComparer.Ordinal)
        {
            ["Urza's Saga"] = static c => MakeUrzasSagaChapterHandler(c.Effects, c.Zones),
            ["Fable of the Mirror-Breaker"] = static c => MakeFableChapterHandler(c.Source, c.Zones, c.Triggers, c.Events, c.RummageChoice),
            ["The Legend of Roku"] = static c => MakeRokuChapterHandler(c.Source, c.Zones, c.Triggers, c.Events, c.ColorChoice),
            ["The Restoration of Eiganjo"] = static c => MakeEiganjoChapterHandler(c.Source, c.Zones, c.Triggers, c.Events),
            ["The Huntsman's Redemption"] = static c => MakeHuntsmansRedemptionChapterHandler(c.Zones, c.Effects),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static IEnumerable<string> LegacyBodyNames => LegacyBodies.Keys;
}
