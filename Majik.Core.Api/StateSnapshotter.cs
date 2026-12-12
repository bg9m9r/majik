using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Definitions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Spells;
using Majik.Core.Stack;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Api;

/// <summary>
/// Pure transform from live engine state to <see cref="GameStateDto"/>.
/// Holds no state — safe to call on every "get state" request.
/// </summary>
public static class StateSnapshotter
{
    public static GameStateDto Snapshot(
        Guid gameId,
        int turnNumber,
        StepStateType? phase,
        Player activePlayer,
        IReadOnlyList<Player> players,
        Majik.Core.Stack.Stack stack,
        Player? viewer = null,
        PhaseStateType? turnState = null,
        // PLAN 04 — the per-game seq of the last event folded into this
        // snapshot. Threaded onto GameStateDto.Seq so the portal can drop
        // stale snapshots. Defaults to 0 for callers that don't track seq.
        long seq = 0,
        // CR 117.1 — who holds priority (null = nobody).
        Player? priorityPlayer = null)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(activePlayer);
        ArgumentNullException.ThrowIfNull(stack);

        var entryIds = EntryIdsByObject(stack);
        // One game seats every player; a player seated in none (a snapshot of
        // hand-made players) has no format and no commanders.
        var game = players.Select(p => p.Game).FirstOrDefault(g => g is not null);
        var commanders = game?.Commanders is { Commanders.Count: > 0 } state ? state : null;

        return new GameStateDto(
            GameId: gameId,
            TurnNumber: turnNumber,
            Phase: PhaseLabelResolver.Resolve(phase, turnState),
            ActivePlayerId: activePlayer.Id,
            Players: players.Select(p => SnapshotPlayer(p, viewer, stack.BeingCast, players, commanders)).ToList(),
            // CR 603.3 — one entry per stack object, keyed by its entry id (a
            // repeat firing of one triggered ability gets its own id).
            Stack: stack.GetAll().Zip(stack.GetEntryIds(),
                (o, id) => SnapshotStackObject(o, viewer, entryIds) with { Id = id })
                // CR 601.2a — a spell being cast is on the stack (top) while
                // its caster chooses targets / modes / X / costs, before the
                // engine pushes the Spell object.
                .Concat(stack.BeingCast.Select(c => SnapshotBeingCast(c, viewer, entryIds)))
                .ToList(),
            YouPlayerId: viewer?.Id,
            Seq: seq,
            PriorityPlayerId: priorityPlayer?.Id,
            Format: game?.Options.Format.ToString(),
            // CR 903.10a / 704.6c — the rule exists where commanders do.
            LethalCommanderDamage: commanders is null ? null : CommanderState.LethalCombatDamage,
            Standing: SnapshotStanding(
                game is not null
                    ? game.Standing
                    : Majik.Core.Game.GameStanding.Of(players, Array.Empty<Majik.Core.Game.Departure>())));
    }

    /// <summary>CR 104.2a, 800.4 — <paramref name="standing"/> for the wire.</summary>
    public static StandingDto SnapshotStanding(Majik.Core.Game.GameStanding standing)
    {
        ArgumentNullException.ThrowIfNull(standing);
        return new StandingDto(
            standing.Rows.Select(r => new StandingRowDto(r.Player.Id, r.Place, r.Left?.ToString(), r.LeftOnTurn)).ToList(),
            standing.Winner?.Id);
    }

    private static PlayerDto SnapshotPlayer(
        Player p, Player? viewer, IReadOnlyList<Majik.Core.Stack.CastInProgress> beingCast,
        IReadOnlyList<Player> players, CommanderState? commanders)
    {
        // CR 601.2a — a card being cast from the graveyard or exile is shown
        // on the stack (BeingCast), not also in the zone it is leaving.
        bool NotBeingCast(ICard card) => !beingCast.Any(c => ReferenceEquals(c.Card, card));
        // CR 706 — opponent hand + library are hidden information.
        // Viewer == p (or null = spectator-all-revealed) sees everything.
        var hideHidden = viewer != null && !ReferenceEquals(p, viewer);
        return new PlayerDto(
            Id: p.Id,
            Name: p.Name,
            Life: p.LifeTotal,
            HasLost: p.HasLost,
            Mana: SnapshotMana(p.ManaPool),
            Hand: SnapshotHand(p, viewer, hideHidden),
            Battlefield: SnapshotZone(p.Zones.Battlefield, viewer),
            Graveyard: SnapshotZone(p.Zones.Graveyard, viewer, NotBeingCast),
            Library: HiddenZone(p.Zones.Library),       // always hidden, even to owner
            Exile: SnapshotZone(p.Zones.Exile, viewer, NotBeingCast),
            // CR 400.2 — the command zone is public. A commander being cast
            // from it is shown on the stack (CR 601.2a), not also here.
            Command: SnapshotZone(p.Zones.Command, viewer, NotBeingCast),
            Commanders: commanders is null ? NoCommanders : CommandersOf(p, commanders),
            CommanderDamage: commanders is null ? NoCommanderDamage : CommanderDamageTo(p, players, commanders));
    }

    private static readonly IReadOnlyList<CommanderDto> NoCommanders = System.Array.Empty<CommanderDto>();
    private static readonly IReadOnlyList<CommanderDamageDto> NoCommanderDamage = System.Array.Empty<CommanderDamageDto>();

    private static readonly (ColorSet Color, string Name)[] IdentityOrder =
    {
        (ColorSet.White, nameof(ColorSet.White)), (ColorSet.Blue, nameof(ColorSet.Blue)),
        (ColorSet.Black, nameof(ColorSet.Black)), (ColorSet.Red, nameof(ColorSet.Red)),
        (ColorSet.Green, nameof(ColorSet.Green)),
    };

    /// <summary>CR 903.3 / 903.8 — <paramref name="owner"/>'s commanders, each
    /// with the tax its owner's next cast from the command zone has. All of it
    /// is public: the same for every viewer.</summary>
    private static IReadOnlyList<CommanderDto> CommandersOf(Player owner, CommanderState commanders) =>
        commanders.Of(owner).Select(c => new CommanderDto(
            CardId: c.Card,
            Name: c.Name,
            ColorIdentity: IdentityOrder.Where(i => (c.IdentityAtStart & i.Color) != 0).Select(i => i.Name).ToList(),
            CastsFromCommandZone: commanders.CastsFromCommandZone(c.Card, owner.Id),
            CommandZoneCastTax: "{" + commanders.CommandZoneCastTax(c.Card, owner.Id) + "}")).ToList();

    /// <summary>CR 903.10a — what each commander of the game has dealt to
    /// <paramref name="damaged"/> in combat: one entry per commander, in the
    /// order of the players and of each player's commanders.</summary>
    private static IReadOnlyList<CommanderDamageDto> CommanderDamageTo(
        Player damaged, IReadOnlyList<Player> players, CommanderState commanders) =>
        players.SelectMany(commanders.Of)
            .Select(c => new CommanderDamageDto(c.Card, commanders.CombatDamageDealt(c.Card, damaged.Id)))
            .ToList();

    /// <summary>CR 903.3 — whether <paramref name="card"/> is shown to
    /// <paramref name="viewer"/> as a commander: it is one, and the viewer may
    /// see which card it is. A face-down permanent or a card exiled face down
    /// is marked only for a player who may look at it (CR 708.2, 406.3).</summary>
    private static bool IsShownAsCommander(ICard card, Player? viewer)
    {
        if (card.Owner?.Game?.Commanders is not { Commanders.Count: > 0 } commanders) return false;
        if (!commanders.IsCommander(card)) return false;
        if (card is Card { IsExiledFaceDown: true } exiled) return exiled.MayLookAtFaceDownExile(viewer);
        return !IsFaceDown(card) || MayLookAt(card, viewer);
    }

    /// <summary>Zone whose contents are hidden — DTO carries only the count.</summary>
    private static ZoneDto HiddenZone(IZone zone) =>
        new(zone.GetCards().Select(HiddenCard).ToList());

    /// <summary>CR 400.2 — identity masked; the zone and owner of a hidden card are public.</summary>
    private static CardSnapshotDto HiddenCard(ICard hidden) => new(
        InstanceId: Guid.Empty,
        Name: "(hidden)",
        ManaCost: "",
        Types: System.Array.Empty<string>(),
        Power: null,
        Toughness: null,
        Tapped: false,
        SummoningSickness: false,
        Abilities: System.Array.Empty<AbilityDto>(),
        Zone: hidden.Zone.ToString(),
        OwnerId: hidden.Owner?.Id);

    /// <summary>CR 400.2 / CR 701.20 — a hand as <paramref name="viewer"/> sees
    /// it. Another player's hand: placeholders, except a card currently revealed
    /// to the viewer, snapshotted in full at its position with
    /// <see cref="CardSnapshotDto.IsRevealed"/>. The viewer's own hand: every
    /// card, flagged when another player can currently see it. The spectator
    /// (null viewer) sees every card, unflagged.</summary>
    private static ZoneDto SnapshotHand(Player p, Player? viewer, bool hideHidden)
    {
        if (viewer is null) return SnapshotZone(p.Zones.Hand, viewer);
        return new ZoneDto(p.Zones.Hand.GetCards().Select(c =>
            hideHidden
                ? HandReveals.IsVisibleTo(c, viewer) ? SnapshotCard(c, viewer) with { IsRevealed = true } : HiddenCard(c)
                : SnapshotCard(c, viewer) with { IsRevealed = HandReveals.IsSeenByAnotherPlayer(c) }).ToList());
    }

    private static ManaPoolDto SnapshotMana(ManaPool pool) => new(
        // Mana of no colour is colorless mana (CR 106.1b). The wire keeps its one
        // count for it under the name it has always had.
        Generic: pool.Colorless,
        White: pool.White,
        Blue: pool.Blue,
        Black: pool.Black,
        Red: pool.Red,
        Green: pool.Green,
        Colorless: 0);

    private static ZoneDto SnapshotZone(IZone zone, Player? viewer, Func<ICard, bool>? include = null) =>
        new(zone.GetCards().Where(c => include?.Invoke(c) ?? true).Select(c => SnapshotCard(c, viewer)).ToList());

    // ── CR 708 face-down permanents ──────────────────────────────────────

    /// <summary>CR 708.2 — the name a face-down permanent is shown with to a
    /// player who may not look at it (it has no name). Shared with the event
    /// payloads (EventPayloadBuilder.FaceDownName).</summary>
    internal const string FaceDownName = "Face-down permanent";

    /// <summary>CR 406.3 — the name a card exiled face down is shown with to a
    /// player the exiling effect does not let look at it.</summary>
    internal const string FaceDownExileName = "Face-down card";

    /// <summary>CR 406.3 — a card in exile face down (Bomat Courier, Vivien,
    /// Champion of the Wilds, Necropotence).</summary>
    internal static bool IsExiledFaceDown(ICard? card) => card is Card { IsExiledFaceDown: true };

    // CR 708.2 / 708.4 / 708.9 — a face-down permanent or spell: one that left
    // the battlefield or stack was revealed, and its card is face up in its new
    // zone.
    internal static bool IsFaceDown(ICard? card) =>
        card is Permanent { IsFaceDown: true, Zone: ZoneType.Battlefield or ZoneType.Stack };

    /// <summary>CR 708.5 / 406.3 — may <paramref name="viewer"/> look at this
    /// face-down object: the controller of a face-down permanent or spell, the
    /// players an exiling effect names for a card exiled face down. A null
    /// viewer is the all-revealed (spectator / debug) view.</summary>
    internal static bool MayLookAt(ICard card, Player? viewer) => viewer is null || card switch
    {
        Card { IsExiledFaceDown: true } exiled => exiled.MayLookAtFaceDownExile(viewer),
        Permanent p => ReferenceEquals(p.Controller ?? p.Owner, viewer),
        _ => false,
    };

    /// <summary>True when <paramref name="card"/> is a face-down object that
    /// <paramref name="viewer"/> may not look at: they get none of its identity.</summary>
    internal static bool IsFaceDownTo(ICard? card, Player? viewer) =>
        card is Card { FaceDownId: not null } && !MayLookAt(card, viewer);

    /// <summary>
    /// The id <paramref name="viewer"/> knows <paramref name="card"/> by: its
    /// <see cref="ICard.InstanceId"/>, or for a face-down object they may not
    /// look at, <see cref="Card.FaceDownId"/> (CR 708.2, 406.3). Every card id
    /// given to a player (snapshots, prompts, events) comes from here, and a
    /// player's command is looked up the same way.
    /// </summary>
    internal static Guid IdFor(ICard card, Player? viewer) =>
        card is Card { FaceDownId: { } hidden } && !MayLookAt(card, viewer) ? hidden : card.InstanceId;

    /// <summary>The card a face-down permanent is: a manifested / cloaked
    /// permanent is a wrapper around the card it represents (CR 708.2c).</summary>
    internal static ICard RepresentedCard(ICard card) => card is ManifestedCreature m ? m.UnderlyingCard : card;

    /// <summary>The name to show <paramref name="viewer"/> for <paramref name="card"/>:
    /// its name; for a face-down permanent or spell the represented card's name
    /// to whoever may look at it; for a face-down object they may not look at,
    /// <see cref="FaceDownName"/> or <see cref="FaceDownExileName"/>.</summary>
    internal static string DisplayName(ICard? card, Player? viewer)
    {
        if (card is null) return "";
        if (IsFaceDownTo(card, viewer)) return IsExiledFaceDown(card) ? FaceDownExileName : FaceDownName;
        return IsFaceDown(card) ? RepresentedCard(card).Name : card.Name;
    }

    /// <summary>Snapshot of <paramref name="card"/> as <paramref name="viewer"/>
    /// may see it (CR 708 face-down masking; null = all revealed).</summary>
    internal static CardSnapshotDto SnapshotCard(ICard card, Player? viewer) =>
        SnapshotCard(card, includeImprints: true, viewer);

    /// <summary>
    /// Single-card snapshot shared with prompt envelopes (e.g.
    /// <see cref="Majik.Core.Api.Dtos.PromptDto.Candidates"/> for
    /// library-search picks) so the wire shape is identical to what the
    /// portal already renders for in-zone cards. Internal — call sites
    /// outside this assembly must use the zone-level <see cref="Snapshot"/>
    /// entry point.
    /// </summary>
    internal static CardSnapshotDto SnapshotCard(ICard card) =>
        SnapshotCard(card, includeImprints: true, viewer: null);

    /// <param name="includeImprints">When true, populate
    /// <see cref="CardSnapshotDto.ImprintedCards"/> from
    /// <see cref="Permanent.ImprintedCards"/> (CR 702.49) — the cards exiled
    /// "with" this permanent, so a client renders them UNDER it. False on the
    /// nested pass so the snapshot stays SHALLOW (an imprinted card never
    /// carries its own imprints).</param>
    internal static CardSnapshotDto SnapshotCard(ICard card, bool includeImprints, Player? viewer) =>
        // Zone fan (#4397), CR 400.2: zone and owner are public, so every
        // snapshot (face-up, face-down, face-down exile) states them here.
        SnapshotCardCore(card, includeImprints, viewer) with
        {
            Zone = card.Zone.ToString(),
            OwnerId = card.Owner?.Id,
            IsCommander = IsShownAsCommander(card, viewer),
        };

    private static CardSnapshotDto SnapshotCardCore(ICard card, bool includeImprints, Player? viewer)
    {
        // CR 406.3 — same shape as a face-down permanent (CR 708.2): the object
        // has no characteristics; IsFaceDown; the real card (name + FaceDownCard)
        // only for a player the exiling effect lets look at it.
        if (card is Card { IsExiledFaceDown: true } exiledFaceDown)
        {
            var looks = exiledFaceDown.MayLookAtFaceDownExile(viewer);
            return new CardSnapshotDto(
                InstanceId: IdFor(card, viewer),
                Name: FaceDownExileName,
                ManaCost: "",
                Types: System.Array.Empty<string>(),
                Power: null,
                Toughness: null,
                Tapped: false,
                SummoningSickness: false,
                Abilities: System.Array.Empty<AbilityDto>(),
                IsFaceDown: true,
                FaceDownCard: looks ? SnapshotFaceUp(card, includeImprints: false, viewer) : null);
        }
        return SnapshotFaceUp(card, includeImprints, viewer);
    }

    private static CardSnapshotDto SnapshotFaceUp(ICard card, bool includeImprints, Player? viewer)
    {
        var f = BuildPermanentFields(card, viewer: viewer);
        var chars = CharacteristicsOf(card);

        // CR 702.49 — imprinted cards are exiled face up: visible to all.
        IReadOnlyList<CardSnapshotDto> imprinted = System.Array.Empty<CardSnapshotDto>();
        if (includeImprints && card is Permanent perm && perm.ImprintedCards.Count > 0)
        {
            imprinted = perm.ImprintedCards
                .Select(c => SnapshotCard(c, includeImprints: false, viewer))
                .ToList();
        }

        if (IsFaceDown(card))
            return SnapshotFaceDown((Permanent)card, f, imprinted, viewer);

        var keywords = KeywordsWithOrigins(card, viewer);
        var playable = CardPlayability.Of(card);
        var concrete = card as Card;
        var physical = concrete?.PrintedDefinition;
        var names = concrete?.IsExiledFaceDown == true ? SelectedFaces.Physical(concrete, true)?.Names ?? [concrete.PrintedName] : CardNames.Of(card);
        var copy = concrete is null ? null : SelectedFaces.CopyOn(concrete);
        var selected = concrete is null ? null : copy is null ? SelectedFaces.Physical(concrete, concrete.IsExiledFaceDown) : copy.Faces;
        var status = selected is null ? null : new FaceStatusDto(names, selected.Ordinals.ToArray(),
            copy is null ? new SelectionSourceDto("Physical") :
                new SelectionSourceDto("Captured", selected.Definition.DefinitionKey, Print(selected.Definition)),
            physical?.Layout is Layout.ModalDfc or Layout.Transform && card.Zone == ZoneType.Battlefield
                ? (concrete!.MdfcState?.IsBackFace == true ? 1 : 0) : null,
            IsFlipped: card is Permanent { Zone: ZoneType.Battlefield } flipped
                && (physical?.Layout == Layout.Flip || selected.IsFlip || flipped.IsFlipped) ? flipped.IsFlipped : null,
            UnlockedDoorOrdinals: card is Permanent { Zone: ZoneType.Battlefield } room && selected.IsRoom
                ? new SelectedFaces(selected.Definition, room.UnlockedDoors).Ordinals.ToArray() : null);
        return new CardSnapshotDto(
            IsPlayable: playable.IsPlayable,
            NotPlayableReason: playable.Reason,
            NotPlayableSummary: playable.Summary,
            InstanceId: card.InstanceId,
            Name: physical is null && copy is null ? card.Name : string.Join(" // ", names),
            ManaCost: copy is null ? WireMana.Cost(card) : copy.Values.ManaCost,
            PrintedFaces: physical is null ? null : Print(physical),
            FaceStatus: status,
            Types: EffectiveTypes(card).Select(t => t.ToString()).ToList(),
            Power: f.Power,
            Toughness: f.Toughness,
            Tapped: f.Tapped,
            SummoningSickness: f.SummoningSickness,
            Abilities: f.Abilities,
            ProducedManaColors: f.ProducedManaColors,
            Counters: f.Counters,
            ImprintedCards: imprinted,
            Keywords: keywords.Enforced,
            UnprovenKeywords: keywords.Unproven,
            KeywordDetails: keywords.Details,
            Colors: chars.Colors,
            Supertypes: chars.Supertypes,
            Subtypes: chars.Subtypes,
            ManaValue: chars.ManaValue,
            Loyalty: chars.Loyalty,
            ChosenCreatureType: card.Zone == ZoneType.Battlefield ? Majik.Core.Effects.CreatureTypes.ChosenFor(card) : null,
            ChosenCardName: card.Zone == ZoneType.Battlefield ? Majik.Core.CardData.CardNameChoice.ChosenFor(card) : null,
            BattleProtectorId: card is Permanent { Zone: ZoneType.Battlefield, IsFaceDown: false, IsBattle: true } battle
                ? battle.BattleProtectorId : null);
    }

    private static CardSnapshotDto ConcealedPrint(Permanent card)
    {
        var shape = SelectedFaces.Physical(card, inspectingConcealedPrint: true);
        var face = shape?.Printed.FirstOrDefault();
        // Rule 708.6. This authorized inspection reads the underlying print of a legacy card.
        var types = face?.Types.AsEnumerable() ?? card.TypesForPrintInspection;
        return new CardSnapshotDto(card.InstanceId, face?.Name ?? card.PrintedName, face?.ManaCost ?? card.ManaCost,
            types.Select(t => t.ToString()).ToArray(),
            face?.Power ?? card.PrintedPowerToughness?.Power, face?.Toughness ?? card.PrintedPowerToughness?.Toughness,
            false, false, [], PrintedFaces: shape is null ? null : Print(shape.Definition),
            FaceStatus: shape is null ? null : new FaceStatusDto(shape.Names, shape.Ordinals.ToArray(), new("Physical")));
    }

    private static IReadOnlyList<PrintedFaceDto> Print(CardDefinition definition) =>
        definition.Faces.Select((face, ordinal) =>
        {
            var p = face.Printed;
            var colors = p.PrintedColors?.AsEnumerable() ?? p.ToCharacteristics().Colors;
            return new PrintedFaceDto(ordinal, p.Name, string.IsNullOrEmpty(p.ManaCost) ? null : p.ManaCost,
                p.TypeLine ?? string.Join(" ", p.Types), colors.Select(c => c.ToString()).ToArray(),
                p.PrintedPower ?? p.Power?.ToString(), p.PrintedToughness ?? p.Toughness?.ToString(),
                p.Loyalty, p.Defense, p.OracleText, p.ColorIndicator.Select(c => c.ToString()).ToArray());
        }).ToArray();

    /// <summary>#4118 — a card's colours, supertypes, subtypes, mana value and
    /// loyalty: through the layers on the battlefield (CR 613), as printed
    /// elsewhere.</summary>
    internal sealed record Characteristics(
        IReadOnlyList<string> Colors, IReadOnlyList<string> Supertypes, IReadOnlyList<string> Subtypes,
        int ManaValue, int? Loyalty);

    private static readonly ManaColor[] ColorOrder = { ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green };

    internal static Characteristics CharacteristicsOf(ICard card)
    {
        var layered = card is Permanent { ActiveEffects: { } fx, Zone: ZoneType.Battlefield } perm ? fx.Compute(perm) : null;
        IEnumerable<ManaColor> colors = layered?.Colors ?? (IEnumerable<ManaColor>)Majik.Core.Cards.CardColors.GetColors(card);
        var colorSet = colors.ToHashSet();
        var supertypes = layered?.Supertypes.AsEnumerable() ?? card.Supertypes;
        var subtypes = layered?.Subtypes.AsEnumerable() ?? card.Subtypes;
        // A creature-front card transformed into a planeswalker carries its
        // loyalty too (CR 306.5b, 712.8e).
        int? loyalty = card is Planeswalker pw
            ? (card.Zone == ZoneType.Battlefield ? pw.Loyalty : pw.StartingLoyalty)
            : card is Permanent { Zone: ZoneType.Battlefield } walker ? walker.GetEffectiveLoyalty() : null;
        return new Characteristics(
            ColorOrder.Where(colorSet.Contains).Select(c => c.ToString()).ToList(),
            supertypes.Select(s => s.ToString()).ToList(),
            subtypes.Select(s => s.ToString()).ToList(),
            Rules.SpellManaValue.Of(card),
            loyalty);
    }

    /// <summary>
    /// CR 708.2 / 708.4 — what a face-down permanent or spell is: a 2/2
    /// creature with no name, text, subtypes, colour or mana cost. Every viewer
    /// gets the object's own state (its id as they know it, its computed P/T, tapped, summoning sickness, counters,
    /// attachments) and <see cref="CardSnapshotDto.IsFaceDown"/>. Whoever may
    /// look at it (CR 708.6: its controller; the spectator view) also gets the
    /// represented card's name, the permanent's real abilities (so it can be
    /// turned face up) and the card itself in <see cref="CardSnapshotDto.FaceDownCard"/>.
    /// Anyone else sees only the abilities its face-down state grants
    /// (e.g. cloak's ward {2}, CR 702.168a), never "turn face up" (which would
    /// tell them it is a creature card).
    /// </summary>
    private static CardSnapshotDto SnapshotFaceDown(
        Permanent perm, PermanentFields f, IReadOnlyList<CardSnapshotDto> imprinted, Player? viewer)
    {
        var looks = MayLookAt(perm, viewer);
        var represented = RepresentedCard(perm);
        // Off the battlefield the card's own lists are its printed ones, which
        // a face-down spell does not have (CR 708.2a).
        var onBattlefield = perm.Zone == ZoneType.Battlefield;
        var keywords = onBattlefield
            ? KeywordsWithOrigins(perm, viewer)
            : (Enforced: System.Array.Empty<string>(), Unproven: System.Array.Empty<string>(),
                Details: System.Array.Empty<KeywordDto>());
        return new CardSnapshotDto(
            InstanceId: IdFor(perm, viewer),
            Name: FaceDownName,
            ManaCost: "",
            Types: new[] { nameof(CardType.Creature) },
            Power: onBattlefield ? f.Power ?? 2 : 2,
            Toughness: onBattlefield ? f.Toughness ?? 2 : 2,
            Tapped: f.Tapped,
            SummoningSickness: f.SummoningSickness,
            Abilities: looks
                ? f.Abilities
                : SnapshotAbilities(perm, perm.EffectiveAbilities.Where(a => a is not FaceDownActivatedAbility), viewer),
            ProducedManaColors: "",
            Counters: f.Counters,
            ImprintedCards: imprinted,
            IsFaceDown: true,
            Keywords: keywords.Enforced,
            UnprovenKeywords: keywords.Unproven,
            KeywordDetails: keywords.Details,
            FaceDownCard: looks ? ReferenceEquals(represented, perm)
                ? ConcealedPrint(perm) : SnapshotCard(represented, includeImprints: false, viewer: null) : null);
    }

    /// <summary>
    /// CR 613.1c / 613.7b — the card's EFFECTIVE (layer-computed) card types,
    /// not its printed list. An animated land / manland (Earthbend'd Forest,
    /// Creeping Tar Pit, Karn-animated artifact, …) becomes a creature via a
    /// Layer-4 type-changing continuous effect, but its printed
    /// <see cref="ICard.CardTypes"/> still says only "Land"/"Artifact". The
    /// portal buckets a card to the creature row iff its <c>types</c> contains
    /// "Creature", so the snapshot must serialize the computed types or the
    /// animated land stays stuck in the land row and can never be shown as an
    /// attacker.
    ///
    /// This mirrors exactly what <see cref="Permanent.IsEffectivelyCreature"/>
    /// consults: for a <see cref="Permanent"/> with a non-null
    /// <see cref="Permanent.ActiveEffects"/> it returns
    /// <c>ActiveEffects.Compute(perm).Types</c>; otherwise (non-permanent, or a
    /// permanent whose layer service is not wired up — e.g. a cloned game) it
    /// falls back to the printed <see cref="ICard.CardTypes"/>. Type-changing
    /// effects only apply on the battlefield (the only zone where
    /// continuous effects function), so this battlefield-scoped computed path is
    /// both correct and minimal — non-battlefield cards have a null
    /// <c>ActiveEffects</c> and take the printed-types fallback unchanged.
    /// </summary>
    private static IEnumerable<CardType> EffectiveTypes(ICard card) =>
        card is Permanent { ActiveEffects: { } fx } perm
            ? fx.Compute(perm).Types
            : card.CardTypes;

    /// <summary>
    /// PLAN 04 — the live permanent/creature fields a snapshot and an
    /// enriched event payload must agree on. Shared by
    /// <see cref="SnapshotCard"/> and
    /// <c>EventPayloadBuilder.BuildCardMoved</c> (REVEALED branch only) so the
    /// reducer can patch an ETB in place instead of forcing a full GET /state.
    /// P/T are null for non-creatures; tapped / summoning-sickness false for
    /// non-permanents; <see cref="PermanentFields.Counters"/> is an empty map
    /// when the card carries no counters.
    /// </summary>
    /// <param name="zone">The zone the card is shown in (a move event passes
    /// its destination); defaults to the card's current zone. Counters are
    /// emitted only for the battlefield.</param>
    internal static PermanentFields BuildPermanentFields(
        ICard card, ZoneType? zone = null, Player? viewer = null)
    {
        int? power = null;
        int? toughness = null;
        bool tapped = false;
        bool summoningSickness = false;

        // CR 208.3 — on the battlefield only a creature has power and
        // toughness, whatever object class it is: a crewed Vehicle or animated
        // land does, an uncrewed Vehicle (or a copy of one) does not, and nor
        // does a planeswalker back face (CR 712.8e).
        // CR 604.3 / 113.6 — a card whose own ability gives it a body off the
        // battlefield (Grist, the Hunger Tide: a 1/1 Insect creature there).
        if (card is Card { OffBattlefieldPower: { } offPower, OffBattlefieldToughness: { } offToughness } && (zone ?? card.Zone) != ZoneType.Battlefield)
        {
            power = offPower;
            toughness = offToughness;
        }
        else if (card is Permanent body)
        {
            if ((zone ?? card.Zone) != ZoneType.Battlefield)
            {
                // The card's own: what it prints (a Vehicle card too).
                (power, toughness) = body.CardPowerAndToughness() is { } printed
                    ? (printed.Power, printed.Toughness)
                    : ((int?)null, (int?)null);
            }
            else if (body.IsEffectivelyCreature())
            {
                power = body.GetEffectivePower();
                toughness = body.GetEffectiveToughness();
            }
        }

        IReadOnlyDictionary<string, int> counters = EmptyCounters;
        if (card is Permanent perm)
        {
            tapped = perm.IsTapped;
            summoningSickness = perm.HasSummoningSickness;
            // CR 122.2 / 400.7 — counters are on permanents. A card that left
            // the battlefield is a new object with none; the engine keeps the
            // old values on it only for last-known information. No other zone
            // carries engine-placed counters in a live game, except a suspended
            // card's time counters (below).
            if ((zone ?? perm.Zone) == ZoneType.Battlefield) counters = SnapshotCounters(perm);
        }
        // CR 702.62b — a suspended card in exile shows its time counters.
        if (card is Card { IsSuspended: true, SuspendTimeCounters: { } time } && (zone ?? card.Zone) == ZoneType.Exile)
        {
            counters = new Dictionary<string, int> { [Majik.Core.Counters.CounterType.Time.Name] = time };
        }

        return new PermanentFields(
            Power: power,
            Toughness: toughness,
            Tapped: tapped,
            SummoningSickness: summoningSickness,
            Abilities: SnapshotAbilities(card, card.Abilities, viewer),
            ProducedManaColors: ComputeProducedManaColors(card),
            Counters: counters);
    }

    private static readonly IReadOnlyDictionary<string, int> EmptyCounters =
        new Dictionary<string, int>();

    /// <summary>Project <see cref="Permanent.Counters"/> into a
    /// name→count map keyed by <see cref="Majik.Core.Counters.CounterType.Name"/>.
    /// Zero / negative buckets are dropped (CounterCollection already prunes
    /// to zero on removal, but defended against here too).</summary>
    private static IReadOnlyDictionary<string, int> SnapshotCounters(Permanent perm)
    {
        var all = perm.Counters.All;

        // CR 306.5c — loyalty is the loyalty counters, so it is already in the
        // bag; the effective loyalty is written under the "Loyalty" key too so
        // the client's pip reads one value for every planeswalker shape.
        var effectiveLoyalty = perm.IsEffectivePlaneswalker()
            ? perm.GetEffectiveLoyalty()
            : null;

        if (all.Count == 0 && effectiveLoyalty is not > 0) return EmptyCounters;

        var map = new Dictionary<string, int>(all.Count + 1);
        foreach (var kv in all)
        {
            if (kv.Value > 0) map[kv.Key.Name] = kv.Value;
        }
        if (effectiveLoyalty is int loyalty && loyalty > 0) map["Loyalty"] = loyalty;
        return map;
    }

    /// <summary>Shared permanent-field bundle — see
    /// <see cref="BuildPermanentFields"/>.</summary>
    internal readonly record struct PermanentFields(
        int? Power,
        int? Toughness,
        bool Tapped,
        bool SummoningSickness,
        IReadOnlyList<AbilityDto> Abilities,
        string ProducedManaColors,
        IReadOnlyDictionary<string, int> Counters);

    /// <summary>
    /// CR 605 — derive the WUBRG/C colour string from the card's actual
    /// <see cref="IManaAbility"/> instances so the client can render a
    /// "tap for mana" affordance without round-tripping oracle text.
    /// Order is fixed WUBRG then C. Hybrid / generic / X / Snow are
    /// excluded from v1; only the five colours plus pure {C} are emitted.
    /// </summary>
    private static string ComputeProducedManaColors(ICard card)
    {
        var w = false; var u = false; var b = false; var r = false; var g = false; var c = false;
        foreach (var ma in card.Abilities.OfType<IManaAbility>())
        {
            var mc = ma.ManaGenerated;
            if (mc == null) continue;
            if (mc.White > 0) w = true;
            if (mc.Blue > 0) u = true;
            if (mc.Black > 0) b = true;
            if (mc.Red > 0) r = true;
            if (mc.Green > 0) g = true;
            // {C} is parsed into Generic with no colour pips set.
            if (mc.Generic > 0 && mc.White == 0 && mc.Blue == 0
                && mc.Black == 0 && mc.Red == 0 && mc.Green == 0)
            {
                c = true;
            }
        }
        return string.Concat(
            w ? "W" : "",
            u ? "U" : "",
            b ? "B" : "",
            r ? "R" : "",
            g ? "G" : "",
            c ? "C" : "");
    }

    /// <summary>
    /// #3729 — <paramref name="card"/>'s keyword abilities (CR 702) by their
    /// printed names. On the battlefield the layers decide (CR 613.1f): printed
    /// and granted keywords, minus any an effect removed. Elsewhere the printed
    /// keyword markers. A numeric argument is taken from the marker that
    /// carries it ("Ward 2"); protection from a quality is listed as
    /// "Protection from …" (CR 702.16). Engine marker keywords are left out.
    /// </summary>
    internal static IReadOnlyList<string> SnapshotKeywords(ICard card) => SplitKeywords(card).Enforced;

    /// <summary>
    /// #3963 — <paramref name="card"/>'s keywords split in two: those an
    /// engine mechanism is proven to enforce for this card
    /// (<see cref="KeywordEnforcement.EnforcedBy"/>, each mechanism with a
    /// real-game test per keyword), and the rest: no proof that the engine
    /// enforces them; they may work. A client shows the second list as text,
    /// not as a proven keyword.
    /// </summary>
    internal static (IReadOnlyList<string> Enforced, IReadOnlyList<string> Unproven) SplitKeywords(ICard card)
    {
        var (enforced, unproven, _) = KeywordsWithOrigins(card, viewer: null);
        return (enforced, unproven);
    }

    /// <summary>
    /// <see cref="SplitKeywords"/> and, for every keyword in either list, where it
    /// comes from (#5351): native (printed, or copied, CR 707.2) or added by an
    /// effect, with the object the effect came from (CR 613.1f). The origin is the
    /// layer pass's (<see cref="Majik.Core.Effects.ContinuousEffectsService.OriginsOf"/>),
    /// one answer for every way a keyword is added.
    /// </summary>
    internal static (IReadOnlyList<string> Enforced, IReadOnlyList<string> Unproven, IReadOnlyList<KeywordDto> Details)
        KeywordsWithOrigins(ICard card, Player? viewer)
    {
        var abilities = card.Abilities;
        var printed = abilities.OfType<KeywordAbility>().ToList();
        var unproven = new List<string>();
        bool LabelOnly(string name) => KeywordEnforcement.EnforcedBy(card, name) is null;
        var origins = OriginsOf(card);
        IEnumerable<string> names = card is Permanent { ActiveEffects: { } fx, Zone: ZoneType.Battlefield } perm
            ? fx.Compute(perm).Keywords
            : abilities.Select(KeywordAbility.NameOf).OfType<string>();
        var result = new List<string>();
        var details = new Dictionary<string, KeywordDto>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, AbilityOrigin? origin)
        {
            if (result.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
            result.Add(name);
            details[name] = KeywordDtoOf(name, origin, unproven: false, viewer);
        }
        foreach (var name in names)
        {
            if (!KeywordNames.TryCanonical(name, out var shown)) continue;
            var arg = printed.FirstOrDefault(k => k.Arg is not null
                && string.Equals(k.Keyword, name, StringComparison.OrdinalIgnoreCase))?.Arg;
            var display = arg is int n ? $"{shown} {n}" : shown;
            var origin = origins.OfKeyword(name);
            if (LabelOnly(name))
            {
                if (!unproven.Contains(display, StringComparer.OrdinalIgnoreCase))
                {
                    unproven.Add(display);
                    details[display] = KeywordDtoOf(display, origin, unproven: true, viewer);
                }
            }
            else Add(display, origin);
        }
        foreach (var p in card.Abilities.OfType<ProtectionAbility>().Where(p => p.IsCurrentlyActive))
        {
            // A printed "Protection from black and from red" (#3839) already
            // names the qualities its protection abilities carry.
            if (result.Any(r => r.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase)
                    && r.Contains(p.Quality, StringComparison.OrdinalIgnoreCase))) continue;
            if (KeywordNames.TryCanonical("Protection from " + p.Quality, out var shown)) Add(shown, origins.Of(p));
        }
        unproven.RemoveAll(n => result.Contains(n, StringComparer.OrdinalIgnoreCase));
        var listed = result.Concat(unproven).Select(n => details[n]).ToList();
        return (result, unproven, listed);
    }

    /// <summary>#5351 — the layer pass's answer for a permanent on the battlefield;
    /// every other card has only what it prints, native.</summary>
    private static AbilityOrigins OriginsOf(ICard card) =>
        card is Permanent { ActiveEffects: { } fx, Zone: ZoneType.Battlefield } perm ? fx.OriginsOf(perm) : AbilityOrigins.None;

    private static KeywordDto KeywordDtoOf(string name, AbilityOrigin? origin, bool unproven, Player? viewer)
    {
        if (origin is null) return new KeywordDto(name, Unproven: unproven);
        var (id, by) = OriginIdentity(origin, viewer);
        return new KeywordDto(name, Added: true, AddedByCardId: id, AddedByCardName: by, Unproven: unproven);
    }

    /// <summary>#5351 — the id and name of the object an ability was added by, as
    /// <paramref name="viewer"/> may know them: none for a face-down object they may
    /// not look at (CR 708.2), and for a card in a zone hidden from them (CR 706).</summary>
    internal static (Guid? Id, string? Name) OriginIdentity(AbilityOrigin origin, Player? viewer)
    {
        if (origin.By is not { } by) return (null, null);
        if (by is Card { FaceDownId: not null } && IsFaceDownTo(by, viewer)) return (null, null);
        if (IsHiddenFrom(by, viewer)) return (null, null);
        return (IdFor(by, viewer), DisplayName(by, viewer));
    }

    /// <summary>#5351 — every ability of <paramref name="card"/> as a DTO, each saying
    /// whether it is native or added and by what (<see cref="AbilityOrigin"/>).</summary>
    private static IReadOnlyList<AbilityDto> SnapshotAbilities(
        ICard card, IEnumerable<IAbility> abilities, Player? viewer)
    {
        var origins = OriginsOf(card);
        return abilities.Select(a => SnapshotAbility(a, (card as Card)?.SelfGrantOf(a)?.GrantedText, origins.Of(a), viewer)).ToList();
    }

    private static AbilityDto SnapshotAbility(IAbility ability, string? grantedText, AbilityOrigin? origin, Player? viewer)
    {
        var dto = SnapshotAbility(ability);
        if (grantedText is not null) dto = dto with { Description = grantedText, Text = grantedText };
        if (origin is null) return dto;
        var (id, by) = OriginIdentity(origin, viewer);
        return dto with { Added = true, AddedByCardId = id, AddedByCardName = by };
    }

    private static AbilityDto SnapshotAbility(IAbility ability) => ability switch
    {
        // #4350 — CR 613.1f / 607.2a: an ability granted from another card
        // (Agatha's Soul Cauldron) is labelled with its own text and the card it
        // came from; the bearer's printed text does not describe it.
        ActivatedAbility { GrantedFrom: { } g } a => new AbilityDto(
            "Activated",
            $"{g.Text} (from {g.FromCardName})",
            a.Id,
            Text: g.Text,
            Cost: GrantedCost(g.Text),
            GrantedFromCardName: g.FromCardName,
            GrantedFromCardId: g.FromCardId,
            GrantedByCardId: g.GrantedById),
        ActivatedAbility { Label: { } label } a => new AbilityDto("Activated", label, a.Id),
        IActivatedAbility a => new AbilityDto("Activated", a.GetType().Name, a.Id),
        // CR 606 — loyalty abilities are their own shape (not IActivatedAbility).
        // Surface them with a distinct "Loyalty" kind, the signed cost as the
        // Description ("+1" / "-2" / "-5"), and the ability's stable Id so the
        // portal can list each one, render the loyalty-cost sign/amount, gate on
        // affordability, and echo the Id back in ActivateLoyaltyAbilityCommand.
        LoyaltyAbility la => new AbilityDto("Loyalty", la.Description, la.Id),
        ITriggeredAbility => new AbilityDto("Triggered", "triggered ability"),
        ConditionalSelfGrant grant => new AbilityDto("Static", grant.Text, Text: grant.Text),
        IStaticAbility => new AbilityDto("Static", "static ability"),
        _ => new AbilityDto(ability.GetType().Name, ability.ToString() ?? ""),
    };

    /// <summary>CR 602.1a — the cost of a granted ability: its text before the colon.</summary>
    private static string? GrantedCost(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? text[..colon].Trim() : null;
    }

    /// <summary>CR 603.3 — every stack entry id of each object on the stack,
    /// bottom to top (an ability that triggered twice has two).</summary>
    private static IReadOnlyDictionary<IStackObject, List<Guid>> EntryIdsByObject(Majik.Core.Stack.Stack stack)
    {
        var map = new Dictionary<IStackObject, List<Guid>>(ReferenceEqualityComparer.Instance);
        foreach (var (obj, id) in stack.GetAll().Zip(stack.GetEntryIds()))
        {
            if (!map.TryGetValue(obj, out var ids)) map[obj] = ids = new List<Guid>(1);
            ids.Add(id);
        }
        return map;
    }

    private static StackObjectDto SnapshotStackObject(IStackObject obj, Player? viewer,
        IReadOnlyDictionary<IStackObject, List<Guid>>? entryIds) =>
        SnapshotStackObjectCore(obj, viewer) with
        {
            Targets = SnapshotTargets(obj, viewer, entryIds),
            SourceCardId = SourceCardId(obj switch
            {
                Majik.Core.Spells.Spell { IsCopy: true } => null,
                ISpell s => s.Card,
                ITriggeredAbility t => t.Source as ICard,
                IActivatedAbility a => a.Source as ICard,
                _ => null,
            }, viewer),
            RulesText = StackRulesText(obj, viewer),
            AbilityId = obj switch
            {
                ITriggeredAbility t => t.Id,
                ActivatedAbility a => a.ActivatedFromId ?? a.Id,
                IActivatedAbility a => a.Id,
                _ => null,
            },
        };

    /// <summary>C20 — the ability's own text (see StackObjectDto.RulesText),
    /// null for a spell and when the source is hidden from the viewer.</summary>
    internal static string? StackRulesText(IStackObject obj, Player? viewer)
    {
        var source = obj switch
        {
            ITriggeredAbility t => t.Source,
            IActivatedAbility a => a.Source,
            _ => null,
        };
        if (obj is ISpell) return null;
        if (source is ICard c && (IsHiddenFrom(c, viewer) || IsFaceDownTo(c, viewer))) return null;
        return obj switch
        {
            ITriggeredAbility t => EventPayloadBuilder.TriggerText(t),
            IActivatedAbility a => ActivatedText(a),
            _ => null,
        };
    }

    private static string ActivatedText(IActivatedAbility a)
    {
        // #4350 — a granted ability reads as its printed text (CR 201.5).
        if (a is ActivatedAbility { GrantedFrom: { } granted }) return granted.Text;
        var costs = string.Join(", ", a.Costs
            .Select(c => c is Majik.Core.Costs.ManaCostCost m ? WireMana.Amount(m.Cost) : c.Description)
            .Where(d => !string.IsNullOrWhiteSpace(d)));
        var effects = string.Join(" ", ((a as ActivatedAbility)?.Effects ?? Array.Empty<Majik.Core.Abilities.IEffect>())
            .Select(e => e.Description)
            .Where(d => !string.IsNullOrWhiteSpace(d)));
        return costs.Length > 0 ? $"{costs}: {effects}" : effects;
    }

    /// <summary>The source card's id as <paramref name="viewer"/> knows it
    /// (<see cref="IdFor"/>), or null when there is none or it is in a zone
    /// hidden from them (CR 706): the id would let that player track the hidden
    /// card.</summary>
    private static Guid? SourceCardId(ICard? card, Player? viewer) =>
        card is null || (!IsFaceDownTo(card, viewer) && IsHiddenFrom(card, viewer)) ? null : IdFor(card, viewer);

    // Same shape as a pushed spell (SnapshotStackObjectCore), flagged.
    private static StackObjectDto SnapshotBeingCast(Majik.Core.Stack.CastInProgress cast, Player? viewer,
        IReadOnlyDictionary<IStackObject, List<Guid>>? entryIds)
    {
        var card = IsHiddenFrom(cast.Card, viewer) ? null : SnapshotCard(cast.Card, includeImprints: false, viewer);
        if (card is { IsFaceDown: false } && cast.AnnouncedManaValue is int value)
            card = card with { ManaValue = value };
        return new(Id: cast.Id,
            Kind: "Spell",
            ControllerId: cast.Caster.Id,
            Description: DisplayName(cast.Card, viewer),
            Targets: TargetRefs(cast.Targets.SelectMany(s => s), viewer, entryIds),
            IsBeingCast: true,
            Card: card,
            SourceCardId: SourceCardId(cast.Card, viewer));
    }

    // CR 601.2c / 603.3d — the object's chosen targets in announcement order.
    private static IReadOnlyList<TargetRefDto> SnapshotTargets(IStackObject obj, Player? viewer,
        IReadOnlyDictionary<IStackObject, List<Guid>>? entryIds)
    {
        IEnumerable<object> raw = obj switch
        {
            Majik.Core.Spells.Spell { AnnouncedTargets: { } slots } => slots.SelectMany(s => s),
            Majik.Core.Spells.Spell s => s.ChosenTargets,
            TriggeredAbility t => t.ChosenTargets.SelectMany(s => s),
            ActivatedAbility a => a.ChosenTargets.SelectMany(s => s),
            _ => Array.Empty<object>(),
        };
        return TargetRefs(raw, viewer, entryIds);
    }

    /// <param name="entryIds">The stack's entry ids per object. A target that names
    /// one entry (a StackEntry: an ability, Stack.TargetableEntries) is referenced by
    /// that entry's id (StackObjectDto.Id). A bare stack-object target is referenced
    /// by its entry id(s), one ref per entry. Null, or an object not on the stack:
    /// its own id (the entry id of a first push).</param>
    internal static IReadOnlyList<TargetRefDto> TargetRefs(IEnumerable<object> raw, Player? viewer,
        IReadOnlyDictionary<IStackObject, List<Guid>>? entryIds = null)
    {
        var refs = new List<TargetRefDto>();
        foreach (var target in raw)
        {
            switch (target)
            {
                case Player p:
                    refs.Add(new TargetRefDto(p.Id, "Player"));
                    break;
                // CR 115.1d — a spell, or an activated or triggered ability on
                // the stack (Stifle's target). Same "Spell" kind: a stack-object ref.
                // One entry of an ability on the stack (Stack.TargetableEntries).
                case Majik.Core.Stack.StackEntry entry:
                    refs.Add(new TargetRefDto(entry.EntryId, "Spell"));
                    break;
                case IStackObject so:
                    if (entryIds != null && entryIds.TryGetValue(so, out var ids))
                        foreach (var id in ids) refs.Add(new TargetRefDto(id, "Spell"));
                    else
                        refs.Add(new TargetRefDto(so.Id, "Spell"));
                    break;
                case ICard c:
                    refs.Add(new TargetRefDto(SourceCardId(c, viewer) ?? Guid.Empty, "Card"));
                    break;
            }
        }
        return refs;
    }

    // CR 706 — mirrors SnapshotPlayer: a library is hidden from everyone, a
    // hand from everyone but its owner; a null viewer is the all-revealed view.
    internal static bool IsHiddenFrom(ICard card, Player? viewer)
    {
        if (viewer is null) return false;
        return card.Zone switch
        {
            ZoneType.Library => true,
            ZoneType.Hand => !ReferenceEquals(card.Owner, viewer),
            // CR 406.3 — exiled face down, and this viewer may not look at it.
            ZoneType.Exile => card is Card c && !c.MayLookAtFaceDownExile(viewer),
            _ => false,
        };
    }

    private static CardSnapshotDto SnapshotSpellCard(ISpell spell, Player? viewer)
    {
        var snapshot = SnapshotCard(spell.Card, includeImprints: false, viewer);
        return snapshot.IsFaceDown ? snapshot : snapshot with { ManaValue = Rules.SpellManaValue.Of(spell) };
    }

    internal static StackObjectDto SnapshotStackObjectCore(IStackObject obj, Player? viewer) => obj switch
    {
        // CR 113.7 — one entry of an ability on the stack: that ability, under
        // the entry's id (the id the stack snapshot gives that entry).
        Majik.Core.Stack.StackEntry entry => SnapshotStackObjectCore(entry.Object, viewer) with { Id = entry.EntryId },
        Majik.Core.Spells.Spell { IsCopy: true, CopiedAppearance: CardObservation observation } copy
            when observation.For(viewer) is { } captured => new StackObjectDto(copy.Id, "Spell", copy.Controller.Id,
                captured.Name, Card: captured with
                {
                    InstanceId = copy.Id,
                    ManaValue = captured.IsFaceDown ? 0 : Rules.SpellManaValue.Of(copy),
                }),
        ISpell spell => new StackObjectDto(
            Id: spell.Id,
            Kind: "Spell",
            ControllerId: spell.Controller.Id,
            Description: DisplayName(spell.Card, viewer),
            // #4118 — the spell's card, with its characteristics on the stack
            // (a face-down spell's are the face-down 2/2's, CR 708.4).
            Card: SnapshotSpellCard(spell, viewer)),
        ITriggeredAbility t => new StackObjectDto(
            Id: t.Id,
            Kind: "TriggeredAbility",
            ControllerId: t.Controller.Id,
            Description: DisplayName(t.Source as ICard, viewer) + " trigger"),
        IActivatedAbility a => new StackObjectDto(
            Id: a.Id,
            Kind: "ActivatedAbility",
            ControllerId: a.Controller.Id,
            // Surface a human-readable description matching the triggered-
            // ability case above: "<source card name>: <first effect text>".
            // Falls back to the source name alone (then to "ability") when
            // the wrapper carries no effects, so a half-built stub still
            // produces something more useful than the generic "ability"
            // label clients saw before. CR 708.2 — an ability of a face-down
            // permanent is not described to a player who may not look at it
            // (its text could name the card, e.g. "Turn face up: restore X").
            Description: IsFaceDownTo(a.Source as ICard, viewer)
                ? DisplayName(a.Source as ICard, viewer) + " ability"
                : BuildActivatedAbilityDescription(a, viewer)) { ChosenX = (a as StackActivation)?.ChosenX },
        _ => new StackObjectDto(obj.Id, obj.GetType().Name, null, obj.GetType().Name),
    };

    internal static string BuildActivatedAbilityDescription(IActivatedAbility a, Player? viewer)
    {
        var sourceName = a.Source is ICard src ? DisplayName(src, viewer) : null;
        // IActivatedAbility does not expose Effects on the interface; the
        // concrete ActivatedAbility does. Cast and read the first effect's
        // description when present.
        var firstEffect = (a as ActivatedAbility)?.Effects?.FirstOrDefault()?.Description;
        if (!string.IsNullOrWhiteSpace(firstEffect))
        {
            // Effect descriptions like FetchLandCycleFactory's "Windswept
            // Heath: search library for Forest or Plains, put onto
            // battlefield" already lead with the card name; avoid stuttering
            // by using the effect text directly when it starts with the
            // source's name, otherwise prepend "Name: ".
            if (!string.IsNullOrWhiteSpace(sourceName) &&
                !firstEffect.StartsWith(sourceName!, StringComparison.OrdinalIgnoreCase))
            {
                return $"{sourceName}: {firstEffect}";
            }
            return firstEffect!;
        }
        return sourceName is { Length: > 0 } ? $"{sourceName} ability" : "ability";
    }
}
