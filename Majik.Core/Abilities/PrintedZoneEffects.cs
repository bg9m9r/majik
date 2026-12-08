using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>Where "return (or put) this card from your graveyard …" puts it.</summary>
public enum SelfDestination { Hand, Battlefield, Library }

/// <summary>
/// "Return this card from your graveyard to your hand / to the battlefield
/// (tapped) (with counters on it)." and "Put this card from your graveyard on
/// top of / into your library Nth from the top." It moves only the object whose
/// ability was activated, still in the graveyard (CR 400.7).
/// </summary>
public sealed class MoveThisCardFromGraveyardEffect(
    string description,
    SelfDestination destination,
    bool tapped = false,
    (CounterType Type, int Amount)? counters = null,
    int libraryIndex = 0) : IEffect
{
    public string Description => description;

    public SelfDestination Destination => destination;

    public bool Tapped => tapped;

    public (CounterType Type, int Amount)? Counters => counters;

    /// <summary>For a library: 0 is the top, 2 the third card from it.</summary>
    public int LibraryIndex => libraryIndex;

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (((Card?)ctx.Source ?? ctx.SourceCard as Card) is not { } card || ctx.Controller is not { } controller) return;
        if (card.Zone != ZoneType.Graveyard || ctx.SourceHasLeft(card)) return;
        if (ResolvingGame.Zones(ctx, ZoneServiceRegistry.Get(controller)) is not { } zones) return;

        switch (destination)
        {
            case SelfDestination.Hand:
                zones.MoveCard(card, ZoneType.Graveyard, ZoneType.Hand, controller);
                break;
            case SelfDestination.Library:
                zones.MoveCard(card, ZoneType.Graveyard, ZoneType.Library, controller);
                // CR 401.7 — a library with too few cards takes it on the bottom.
                if (card.Zone != ZoneType.Library || card.Owner is not { } owner) break;
                owner.Zones.Library.RemoveCard(card);
                owner.Zones.Library.InsertCardAt(libraryIndex, card);
                break;
            default:
                // CR 110.4a — only a permanent card goes onto the battlefield.
                if (card is not Permanent) break;
                if (counters?.Type == CounterType.Finality && ResolvingGame.Replacements(ctx) is { } bus)
                    FinalityCounterReplacement.Register(bus);
                await zones.MoveCardAsync(card, ZoneType.Graveyard, ZoneType.Battlefield, ctx, controller, tapped, counters)
                    .ConfigureAwait(false);
                break;
        }
    }
}

/// <summary>
/// The effect text of a printed activated ability, run by the spell template
/// that reads the whole of it: the same verbs a spell of that text would use.
/// It is read again as the ability resolves, from the services of the game that
/// is resolving it, with the ability's targets and X.
/// </summary>
public sealed class PrintedEffectTextEffect : IEffect
{
    private readonly CardEntity _text;
    private readonly ICard _card;

    private PrintedEffectTextEffect(CardEntity text, ICard card)
    {
        _text = text;
        _card = card;
    }

    public string Description => _text.OracleText ?? string.Empty;

    /// <summary>
    /// The effect and the targets of <paramref name="effectText"/>, or null when
    /// no template reads all of it, or reads it with modes, a damage division or
    /// an additional cost (an ability announces none of those here).
    /// </summary>
    public static (PrintedEffectTextEffect Effect, SpellDefinition Definition)? Read(
        CardEntity card, ICard source, Player controller, GameServices services, string effectText)
    {
        var text = new CardEntity
        {
            Name = card.Name,
            TypeLine = "Instant",
            ManaCost = card.ManaCost,
            Colors = card.Colors,
            OracleText = effectText,
        };
        return Bind(text, source, controller, services) is { Modes.Count: 0, DamageDivision: null } definition
            && definition.AdditionalCostsOrEmpty.Count == 0
            ? (new PrintedEffectTextEffect(text, source), definition)
            : null;
    }

    private static SpellDefinition? Bind(CardEntity text, ICard source, Player controller, GameServices services) =>
        OracleSpellBinder.Registry.TryBind(
            SpellBindContext.For(text, controller, static target => target, services, source), allowPartial: false);

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.Controller is not { } controller) return;
        var source = (ICard?)ctx.Source ?? ctx.SourceCard ?? _card;
        if ((ResolvingGame.Services(ctx) ?? controller.Game?.Services) is not { } services) return;
        if (Bind(_text, source, controller, services) is not { } definition) return;
        var chosen = new ChosenSpellParams(
            null, ctx.ChosenX, ctx.ChosenTargets, PaymentPlan.Empty,
            ctx.Game?.AllPlayers ?? services.Players(), Caster: controller);
        foreach (var effect in definition.EffectFactory(chosen))
            await effect.ExecuteAsync(ctx).ConfigureAwait(false);
    }
}
