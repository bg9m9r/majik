using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>Rules 406, 611.2a. Exile the top cards of your library. You may play them this turn.</summary>
    public sealed record ExileTopForPlay(int Count) : EffectDef
    {
        internal override async ValueTask Resolve(EffectContext context)
        {
            var controller = context.Controller;
            var resolution = context.Resolution;
            var zones = ResolvingGame.Zones(resolution, null) ?? controller.Game?.Services.Zones
                ?? throw new InvalidOperationException("Exile needs the resolving game's zones.");
            var cards = controller.Zones.Library.GetCards().Take(Count).OfType<Card>().ToArray();
            await zones.MoveCardsToAsync(cards.Select(card => new Services.ZoneMove(card, ZoneType.Exile)).ToArray(),
                resolution).ConfigureAwait(false);
            foreach (var card in cards)
            {
                if (card.Zone != ZoneType.Exile) continue;
                var exiled = card.Ref;
                var revoke = ExilePlayPermission.Grant(card, controller, card.ManaCostValue);
                ExilePlayPermission.ScheduleRevocation(controller, ExilePlayExpiry.EndOfTurn,
                    ResolvingGame.EventBus(resolution, null), () =>
                    {
                        if (card.Ref == exiled) revoke();
                    });
            }
        }
    }
}
