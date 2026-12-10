using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>CR 701.27 and 701.28. The battlefield transition for both actions.</summary>
public static class Transforming
{
    public static bool Transform(ResolutionContext rc, Permanent permanent) =>
        Resolve(rc, permanent, FaceChangeKind.Transform);

    public static bool Convert(ResolutionContext rc, Permanent permanent) =>
        Resolve(rc, permanent, FaceChangeKind.Convert);

    private static bool Resolve(ResolutionContext rc, Permanent permanent, FaceChangeKind kind)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(permanent);
        return Turn([permanent], kind, rc, DayNightDesignation.Neither);
    }

    // CR 702.145c/f. Select and commit the entire group before emitting any of its events.
    internal static bool ForDayNight(IEnumerable<Permanent> permanents, DayNightDesignation designation) =>
        Turn(permanents, FaceChangeKind.Transform, null, designation);

    private static bool Turn(IEnumerable<Permanent> permanents, FaceChangeKind kind,
        ResolutionContext? instruction, DayNightDesignation designation)
    {
        var turns = new List<(Permanent Permanent, MdfcState Faces, Game.Game? Game,
            IEventBus? Bus, ICardObservation? Before)>();
        foreach (var permanent in permanents)
        {
            if (!CanTurn(permanent, instruction, designation, out var faces)) continue;
            var game = permanent.Controller?.Game ?? permanent.Owner?.Game;
            var bus = game?.Services.EventBus ?? EventBusRegistry.Get(permanent.Controller ?? permanent.Owner);
            turns.Add((permanent, faces, game, bus, game?.ObserveCard?.Invoke(permanent, ZoneType.Battlefield)));
        }

        // CR 712.20 — use the destination's replacement effects while turning,
        // before the new face is observable. Build the committed set first.
        turns.RemoveAll(t => t.Game?.Services.Replacements is { } replacements
            && replacements.Apply(new FaceTurnIntent(t.Permanent, kind, !t.Faces.IsBackFace)) is null);
        foreach (var (permanent, faces, _, _, _) in turns)
        {
            faces.Turn();
            permanent.StampFaceChange();
        }

        foreach (var (permanent, _, _, _, _) in turns)
            permanent.SyncFaceRegistrations();

        foreach (var game in turns.Select(t => t.Game).Distinct())
            game?.Services.Effects.SyncAbilityGrants();

        var committed = turns.Select(t => (t.Bus, Event: new PermanentFaceChanged(t.Permanent, kind, t.Before,
            t.Game?.ObserveCard?.Invoke(t.Permanent, ZoneType.Battlefield)))).ToArray();
        foreach (var (bus, @event) in committed) bus?.Publish(@event);
        return turns.Count > 0;
    }

    private static bool CanTurn(Permanent permanent, ResolutionContext? instruction,
        DayNightDesignation designation, out MdfcState faces)
    {
        faces = permanent.MdfcState!;
        if (permanent.Zone != ZoneType.Battlefield || permanent.IsFaceDown || faces is null) return false;
        var print = permanent.PrintedDefinition;
        if (faces.BackFaceCharacteristics is null && print?.Layout is not (Layout.Transform or Layout.ModalDfc)) return false;
        if (print?.Faces.Count == 2 && print.Faces[faces.IsBackFace ? 0 : 1].Printed.Types
            .Any(t => t is CardType.Instant or CardType.Sorcery)) return false;

        if (instruction is null)
            return designation == DayNightDesignation.Night && !faces.IsBackFace && DayboundNightbound.HasDaybound(permanent)
                || designation == DayNightDesignation.Day && faces.IsBackFace && DayboundNightbound.HasNightbound(permanent);

        if (DayboundNightbound.HasDaybound(permanent) || DayboundNightbound.HasNightbound(permanent)) return false;
        if (!ReferenceEquals(instruction.Source, permanent)) return true;

        // CR 400.7, 701.27f and 701.28e. One count for both actions; an old
        // instruction stays stale even when the same face is showing again.
        if (instruction.SourceObject is { } self && permanent.Ref != self) return false;
        return (instruction.SourceTransformsWhenActivated ?? instruction.SourceTransformsWhenTriggered) is not { } then
            || then == faces.TransformCount;
    }
}
