using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>CR 702.145 and 730. Entry and designation for daybound and nightbound.</summary>
public static class DayboundNightbound
{
    public const string DayboundKeyword = "Daybound";
    public const string NightboundKeyword = "Nightbound";

    public static bool HasDaybound(Card card) => HasKeyword(card, DayboundKeyword);
    public static bool HasNightbound(Card card) => HasKeyword(card, NightboundKeyword);

    private static bool HasKeyword(Card card, string keyword) =>
        card is Permanent { Zone: ZoneType.Battlefield } permanent
            ? permanent.HasEffectiveKeyword(keyword)
            : card.Abilities.OfType<KeywordAbility>()
                .Any(k => string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase));

    public static void OnDayNightChanged(IEnumerable<Card> permanents, DayNightDesignation designation) =>
        Transforming.ForDayNight(permanents.OfType<Permanent>(), designation);

    /// <summary>CR 702.145b. At night a daybound card enters back face up.</summary>
    public static void OnEnter(Card card, DayNightDesignation designation)
    {
        if (EntersBackFace(card, designation)) card.MdfcState!.TurnBackFaceUpToEnter();
    }

    internal static bool EntersBackFace(Card card, DayNightDesignation designation) =>
        designation == DayNightDesignation.Night && card is Permanent { IsFaceDown: false,
            MdfcState: { IsBackFace: false, BackFaceCharacteristics: not null } } && HasDaybound(card);

    public static DayNightDesignation EntryDesignation(Card card, DayNightDesignation current)
    {
        if (current != DayNightDesignation.Neither) return current;
        if (HasDaybound(card)) return DayNightDesignation.Day;
        if (HasNightbound(card)) return DayNightDesignation.Night;
        return current;
    }

    // CR 702.145c/d/f/g. Also check when continuous effects can have changed
    // the effective keywords, independently of changes to the designation.
    internal static void Reconcile(Game.Game game, bool designationChanged = false)
    {
        var permanents = Services.ApnapOrdering.By(game.Players
            .SelectMany(player => player.Zones.Battlefield.GetCards()).OfType<Permanent>(),
            card => card.Controller, game.Players, game.Services.Effects.ActivePlayer).ToList();
        var state = game.DayNight;
        if (state.IsNeither)
        {
            if (permanents.Any(HasDaybound)) state.BecomeDay();
            else if (permanents.Any(HasNightbound)) state.BecomeNight();
            return;
        }

        Transforming.ForDayNight(permanents, state.Designation);
        if (designationChanged) game.Services.EventBus.Publish(new DayNightChangedEvent(state.Designation));
    }
}

/// <summary>CR 702.145b, 616.1d. Check daybound after any incoming copy has been chosen.</summary>
internal sealed class DayboundEntry : IReplacementEffect<ZoneMoveIntent>
{
    internal static readonly DayboundEntry Instance = new();
    public ReplacementStep Step => ReplacementStep.EnterBackFaceUp;
    public bool OneShot => false;
    public object Tag => this;

    public bool Applies(ZoneMoveIntent move, IReadOnlyList<object> history) =>
        move is { ToZone: ZoneType.Battlefield, FromZone: not ZoneType.Battlefield, EnteringFaceOrdinal: 0,
            Card: Permanent { IsFaceDown: false, MdfcState: { IsBackFace: false, BackFaceCharacteristics: not null } } card }
        && (move.Controller ?? card.Owner)?.Game?.DayNight.Designation == DayNightDesignation.Night
        && (Layers.Legacy.LegacyBoard.EntryCharacteristics(move, Layers.CharacteristicSet.Abilities)?.HasKeyword(DayboundNightbound.DayboundKeyword)
            ?? DayboundNightbound.HasDaybound(card));

    public ZoneMoveIntent Replace(ZoneMoveIntent move, IReadOnlyList<object> history) =>
        move with { EntersTransformed = true };

    public ZoneMoveIntent Preview(ZoneMoveIntent move, IReadOnlyList<object> history) => Replace(move, history);
}
