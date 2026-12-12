using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>Rules 701.20, 608.2c. Look at your top card. You may reveal it. If the revealed
    /// card has a named type and meets the mana value requirement, follow the next instruction.</summary>
    public sealed record RevealTopIf(Seq<CardType> Types, EffectDef Then, int MinimumManaValue = 0) : EffectDef
    {
        internal override IEnumerable<LinkDef> Links => Then.Links;

        internal override async ValueTask Resolve(EffectContext context)
        {
            var controller = context.Controller;
            if (controller.Zones.Library.GetCards().FirstOrDefault() is not { } top) return;
            var rc = context.Resolution;
            if (!await rc.Decisions.MayAsync(controller, rc.Game, $"Reveal {top.Name} from the top of your library?",
                    BotIntent.None, context.Source?.Name).ConfigureAwait(false)) return;
            using var showing = HiddenZoneReveals.Show([top], ZoneType.Library);
            ResolvingGame.EventBus(rc, null)?.Publish(new CardRevealedEvent(top, controller, ZoneType.Library, context.Source?.Name ?? "Reveal"));
            if (Types.Any(type => CurrentTypes.HasType(top, type)) && SpellManaValue.With(top, x: 0) >= MinimumManaValue)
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

    /// <summary>CR 710.4. Flip this battlefield object once.</summary>
    public sealed record FlipSelf : EffectDef
    {
        internal override ValueTask Resolve(EffectContext context)
        {
            if (!context.SourceHasLeft && context.Source is { Zone: ZoneType.Battlefield, IsFlipped: false } source)
                source.Flip();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Rule 701.28. Convert this permanent if it is still the source object.</summary>
    public sealed record ConvertSelf : EffectDef
    {
        internal override ValueTask Resolve(EffectContext context)
        {
            if (context.Source is { } source && !context.SourceHasLeft)
                Primitives.Transforming.Convert(context.Resolution, source);
            return ValueTask.CompletedTask;
        }
    }
}
