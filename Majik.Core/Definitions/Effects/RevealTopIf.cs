using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>Rules 701.16, 608.2c. Look at your top card. You may reveal it. If it has one
    /// of the named types and was revealed this way, follow the next instruction.</summary>
    public sealed record RevealTopIf(Seq<CardType> Types, EffectDef Then) : EffectDef
    {
        internal override IEnumerable<LinkDef> Links => Then.Links;

        internal override async ValueTask Resolve(EffectContext context)
        {
            var controller = context.Controller;
            if (controller.Zones.Library.GetCards().FirstOrDefault() is not { } top) return;
            var rc = context.Resolution;
            if (!await rc.Decisions.MayAsync(controller, rc.Game, $"Reveal {top.Name} from the top of your library?",
                    BotIntent.None, context.Source?.Name).ConfigureAwait(false)) return;
            ResolvingGame.EventBus(rc, null)?.Publish(new CardRevealedEvent(top, controller, ZoneType.Library, context.Source?.Name ?? "Reveal"));
            if (Types.Any(type => CurrentTypes.HasType(top, type)))
                await Then.Resolve(context).ConfigureAwait(false);
        }
    }

    /// <summary>Rule 701.27. Transform this permanent if it is still the source object.</summary>
    public sealed record TransformSelf : EffectDef
    {
        internal override ValueTask Resolve(EffectContext context)
        {
            if (context.Source is { } source && !context.SourceHasLeft)
                Primitives.Transforming.Transform(context.Resolution, source);
            return ValueTask.CompletedTask;
        }
    }
}
