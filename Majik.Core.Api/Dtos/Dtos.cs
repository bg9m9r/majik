using System.Text.Json;
using System.Text.Json.Serialization;
using Majik.Core.Api.Commands;

namespace Majik.Core.Api.Dtos;

/// <summary>Top-level read-only snapshot of a game suitable for JSON transport.</summary>
public sealed record GameStateDto(
    Guid GameId,
    int TurnNumber,
    string? Phase,
    Guid ActivePlayerId,
    IReadOnlyList<PlayerDto> Players,
    IReadOnlyList<StackObjectDto> Stack,
    Guid? YouPlayerId = null,
    // PLAN 04 — per-game monotonic sequence number. Equals the seq of the
    // last event folded into this snapshot (read-only: GetState does NOT
    // advance the counter). The portal drops a snapshot whose Seq is older
    // than its current state, and uses contiguity (event seq == current+1)
    // to detect dropped events. Defaults to 0 so any construction that
    // predates the seq plumbing (and any pre-deploy client) degrades to the
    // prior always-accept behaviour.
    long Seq = 0,
    // CR 117.1 / 117.3 — the player the engine is waiting on for a priority
    // decision. Null whenever the engine is doing anything else: checking
    // state-based actions and putting triggered abilities on the stack before
    // priority is granted (CR 117.5 — including while a trigger's controller
    // is prompted to order triggers or choose targets), applying the chosen
    // action, resolving (CR 117.4), during steps in which no player receives
    // priority (untap; usually cleanup, CR 514.3), before the game starts and
    // after it ends. Same value in every viewer's snapshot.
    // A prompt addressed to a seat is authoritative regardless of this field:
    // a client must answer a pending prompt for its seat even when this names
    // the other player or is null.
    Guid? PriorityPlayerId = null,
    // #4771 — the format the game is played in, by its GameFormat name
    // ("Modern", "Commander", ...). The same in every viewer's snapshot. Null
    // only from constructions predating this field.
    string? Format = null,
    // #4771 — CR 903.10a / 704.6c: the combat damage from one commander that
    // makes a player lose (21). Null in a game without commanders, where no
    // such rule applies. Compare it with CommanderDamageDto.Damage.
    int? LethalCommanderDamage = null,
    // CR 104.2a, 800.4 — the result of the game as it stands: every player's
    // place, who has left, how and on which turn, and the winner once there is
    // one. The same in every viewer's snapshot. Null only from a construction
    // that predates it.
    StandingDto? Standing = null);

/// <summary>
/// CR 104.2a, 800.4 — the standing of a game of two to five players. While the
/// game is played, the players still in it share place 1 and
/// <see cref="WinnerId"/> is null; once one player is left that player is the
/// winner. Null with nobody left is a draw (CR 104.4a).
/// </summary>
/// <param name="Rows">Every seated player, best place first; within a place, in seat order.</param>
public sealed record StandingDto(IReadOnlyList<StandingRowDto> Rows, Guid? WinnerId);

/// <summary>One player's row of a <see cref="StandingDto"/>.</summary>
/// <param name="Place">1 for the best place; players who left at the same time share one.</param>
/// <param name="Left">How the player left the game: <c>Lost</c> (CR 104.3),
/// <c>Conceded</c> (CR 104.3a) or <c>Draw</c> (CR 104.4); null while they are in it.</param>
/// <param name="LeftOnTurn">The turn they left on; null while they are in the game.</param>
public sealed record StandingRowDto(Guid PlayerId, int Place, string? Left, int? LeftOnTurn);

/// <summary>One player of the game. Every per-player value is here, in the
/// <see cref="GameStateDto.Players"/> entry with that player's
/// <see cref="Id"/>, and has the same shape for two players and for five.</summary>
public sealed record PlayerDto(
    Guid Id,
    string Name,
    int Life,
    bool HasLost,
    ManaPoolDto Mana,
    ZoneDto Hand,
    ZoneDto Battlefield,
    ZoneDto Graveyard,
    ZoneDto Library,
    ZoneDto Exile,
    // #4771 — CR 408.1: the player's command zone. Public (CR 400.2): every
    // viewer gets the same cards. In a Commander game it holds the player's
    // commanders while they are there (CR 903.6); a client draws it beside the
    // player's other zones. Empty in most other games; null only from
    // constructions predating this field.
    ZoneDto? Command = null,
    // #4771 — CR 903.3: the commanders this player began the game with, one,
    // or two with a partner ability (CR 702.124), in the order the deck named
    // them. Empty in a game without commanders; null only from constructions
    // predating this field.
    IReadOnlyList<CommanderDto>? Commanders = null,
    // #4771 — CR 903.10a: the combat damage each commander of the game has
    // dealt to THIS player, one entry per commander (every player's, this
    // player's own included: a commander can deal it to its owner), in the
    // order of GameStateDto.Players and of each player's Commanders. An entry
    // with no damage has Damage 0. A player who has taken
    // GameStateDto.LethalCommanderDamage or more from one commander loses
    // (CR 704.6c), whatever their life total. Empty in a game without
    // commanders; null only from constructions predating this field.
    IReadOnlyList<CommanderDamageDto>? CommanderDamage = null);

/// <summary>
/// #4771 — CR 903.3: one commander, on its owner's
/// <see cref="PlayerDto.Commanders"/>. Being a commander belongs to the card,
/// so the entry stays the same wherever the card is.
/// </summary>
/// <param name="CardId">The commander card's id: the
/// <see cref="CardSnapshotDto.InstanceId"/> its snapshot has in every zone the
/// viewer can see it in, and the key of <see cref="CommanderDamageDto.CommanderId"/>.</param>
/// <param name="Name">The card's name as the game began (public: it started
/// face up in the command zone, CR 903.6), so a client can name the commander
/// while the card is in a hidden zone.</param>
/// <param name="ColorIdentity">CR 903.4 — its colour identity, fixed as the
/// game began (CR 903.4a): "White", "Blue", "Black", "Red", "Green" in that
/// order; empty for a colourless identity.</param>
/// <param name="CastsFromCommandZone">CR 903.8 — how often its owner has cast
/// it from the command zone this game.</param>
/// <param name="CommandZoneCastTax">CR 903.8 — the additional cost its owner's
/// next cast of it from the command zone has, in brace form: <c>"{0}"</c>
/// before the first such cast, then <c>"{2}"</c>, <c>"{4}"</c>, ... It is
/// part of that cast's total cost, which the cast option carries
/// (<see cref="CastOptionDto.ManaCost"/>); shown here so the tax is readable
/// when no cast is offered.</param>
public sealed record CommanderDto(
    Guid CardId,
    string Name,
    IReadOnlyList<string> ColorIdentity,
    int CastsFromCommandZone,
    string CommandZoneCastTax);

/// <summary>
/// #4771 — CR 903.10a: the combat damage one commander has dealt to the player
/// whose <see cref="PlayerDto.CommanderDamage"/> lists it, over the whole game.
/// The total belongs to the card: it carries across zone changes and control
/// changes.
/// </summary>
/// <param name="CommanderId">The commander: <see cref="CommanderDto.CardId"/>.</param>
/// <param name="Damage">The total so far; 0 when it has dealt none.</param>
public sealed record CommanderDamageDto(Guid CommanderId, int Damage);

/// <summary>
/// CR 115 — a PLAYER offered as a legal target on a targets prompt (Lightning
/// Bolt "any target", "target player", "target opponent", …). Shipped on
/// <see cref="PromptDto.PlayerCandidates"/> alongside the card
/// <see cref="PromptDto.Candidates"/> so the portal can render a player's HUD
/// as a clickable target. The id is the engine <see cref="Players.Player.Id"/>
/// Guid the client echoes back in its <c>ChooseTargetsCommand.TargetInstanceIds</c>
/// (CandidateMatchesId matches it to the Player). Serialized as
/// <c>playerCandidates</c> (camelCase) on the wire.
/// </summary>
public sealed record PlayerCandidateDto(Guid Id, string Name, int Life);

/// <summary>
/// CR 115 — a SPELL on the stack offered as a clickable target on a targets
/// prompt (counterspell "target spell"). The <see cref="Id"/> is the engine
/// <see cref="Majik.Core.Spells.ISpell.Id"/> Guid (= the stack object id the
/// client already renders via <see cref="StackObjectDto.Id"/>); the client
/// echoes it back in its <c>ChooseTargetsCommand.TargetInstanceIds</c>
/// (CandidateMatchesId matches it to the ISpell). Serialized as
/// <c>stackCandidates</c> (camelCase) on the wire. Before this DTO, stack
/// spells in the resolved pool were silently dropped by the card+player-only
/// candidate snapshot, so a spell could never be chosen as a target in the UI.
/// </summary>
/// <summary>A spell or ability on the stack offered as a target. <c>CardName</c>
/// is the spell's name, or the ability's description as the stack shows it
/// ("Goblin Guide trigger"). <c>Kind</c> matches <see cref="StackObjectDto.Kind"/>:
/// "Spell", "TriggeredAbility" or "ActivatedAbility" (CR 115.1, 113.3).</summary>
public sealed record StackCandidateDto(Guid Id, string CardName, Guid ControllerId, string? Kind = null, CardSnapshotDto? Card = null);

/// <summary>Printed values at an ordinal in the physical card or captured copy definition.</summary>
public sealed record PrintedFaceDto(int Ordinal, string Name, string? ManaCost, string TypeLine,
    IReadOnlyList<string> Colors, string? Power, string? Toughness, int? Loyalty, int? Defense, string? OracleText,
    IReadOnlyList<string>? ColorIndicator = null);

/// <summary>Physical ordinals index the inspected print. Captured ordinals index the supplied faces.</summary>
public sealed record SelectionSourceDto(string Kind, string? DefinitionKey = null, IReadOnlyList<PrintedFaceDto>? Faces = null);

public sealed record FaceStatusDto(IReadOnlyList<string> ActiveNames, IReadOnlyList<int> SelectedOrdinals,
    SelectionSourceDto SelectionSource, int? UpFaceOrdinal = null, bool? IsFlipped = null,
    IReadOnlyList<int>? UnlockedDoorOrdinals = null);

public sealed record ZoneDto(IReadOnlyList<CardSnapshotDto> Cards);

public sealed record CardSnapshotDto(
    Guid InstanceId,
    string Name,
    string ManaCost,
    IReadOnlyList<string> Types,
    int? Power,
    int? Toughness,
    bool Tapped,
    bool SummoningSickness,
    IReadOnlyList<AbilityDto> Abilities,
    string ProducedManaColors = "",
    // PLAN 04 / PLAN 07 — counters on this permanent keyed by counter-type
    // name ("+1/+1", "Loyalty", "Charge", …) → count. Populated from
    // Permanent.Counters in StateSnapshotter.SnapshotCard so the snapshot
    // and the enriched CardMovedEvent / CounterAddedEvent payloads agree.
    // Empty for cards with no counters (and for non-permanents). Defaults
    // to an empty map so pre-seq constructions stay valid.
    IReadOnlyDictionary<string, int>? Counters = null,
    // CR 702.49 — cards exiled "with" this permanent (imprinted on it), as
    // nested shallow snapshots so a client can render them UNDER the permanent
    // (showing where any granted abilities come from, e.g. Agatha's Soul
    // Cauldron). Populated from Permanent.ImprintedCards in
    // StateSnapshotter.SnapshotCard. Non-empty only for battlefield permanents
    // that currently imprint cards; defaults to an empty list everywhere else
    // (and for non-permanents). NOT recursive — an imprinted card's own
    // ImprintedCards is left empty.
    IReadOnlyList<CardSnapshotDto>? ImprintedCards = null,
    // CR 708.2 — true for a face-down permanent (manifest, manifest dread,
    // cloak). To a player who may not look at it the DTO is only what the rules
    // allow: Name "Face-down permanent" (the same string the event payloads
    // use), no mana cost, Types ["Creature"], its P/T (normally 2/2, plus
    // whatever modifies it), no mana colours and only the abilities its
    // face-down state grants; tapped, counters and attachments stay visible.
    bool IsFaceDown = false,
    // CR 708.6 — for the face-down permanent's controller (and the all-revealed
    // spectator view) only: the card it represents, so the controller can look
    // at it. Null for everyone else, and for face-up cards.
    CardSnapshotDto? FaceDownCard = null,
    // CR 701.20 — a card in a hand that the viewer is entitled to see only
    // because it is revealed (or the viewer is looking at it). In another
    // player's hand: the card is snapshotted in full at its hand position,
    // every other card of that hand stays the "(hidden)" placeholder. In the
    // viewer's own hand: true when some other player can currently see the
    // card. False everywhere else, and in the spectator (null viewer) view.
    bool IsRevealed = false,
    // #3729 — the permanent's keyword abilities (CR 702) by their printed
    // names, as the layers compute them (CR 613.1f): printed and granted
    // ("Flying", "First strike", "Ward 2", "Protection from red"), without
    // those an effect removed and without the engine's internal marker
    // keywords. Empty for a card with none, for a face-down permanent to a
    // player who may not look at it beyond what its face-down state grants,
    // and null only from constructions predating this field.
    // #3963 — only the keywords a real-game test proves the engine enforces;
    // the card's other printed keywords are in UnprovenKeywords instead.
    IReadOnlyList<string>? Keywords = null,
    // #3963 — keywords the card prints with no proof that the engine
    // enforces them; they may work (Ward, Rebound, Living weapon, Exalted).
    // A client shows them as printed text, not as proven keywords. Empty when
    // every printed keyword is proven; null only from constructions
    // predating this field.
    IReadOnlyList<string>? UnprovenKeywords = null,
    // #4118 — the rest of the card's characteristics (CR 109.3), as the
    // layers currently have them on the battlefield (CR 613) and as printed
    // elsewhere: its colours ("White", "Blue", "Black", "Red", "Green"; empty
    // when colourless, CR 105.2c), its supertypes ("Legendary", "Basic", ...)
    // and subtypes ("Human", "Cleric", "Forest", ...), its mana value (CR
    // 202.3) and, for a planeswalker, its loyalty (CR 306.5b: the loyalty
    // counters on the battlefield, the printed loyalty elsewhere). Null only
    // from constructions predating these fields, and for a face-down
    // permanent to a player who may not look at it (CR 708.2).
    IReadOnlyList<string>? Colors = null,
    IReadOnlyList<string>? Supertypes = null,
    IReadOnlyList<string>? Subtypes = null,
    int? ManaValue = null,
    int? Loyalty = null,
    // #4142 — CR 614.12: the creature type chosen as this permanent entered
    // ("Elf", "Assembly-Worker"), for a permanent that chooses one (Plague
    // Engineer). Public: the choice is announced. Null when the permanent
    // chooses none, or off the battlefield.
    string? ChosenCreatureType = null,
    // #4156 — false when the engine does not implement the card, so it can't
    // be cast or played (a client greys it out). True for every other card.
    bool IsPlayable = true,
    // #4156 — why the card is refused ("Faithless Looting is not implemented
    // in full: ..."). Set only when IsPlayable is false; null otherwise.
    string? NotPlayableReason = null,
    // #3983 — the card name chosen as this permanent entered (Pithing Needle,
    // Meddling Mage, CR 614.12). Public: the choice is announced. Null when the
    // permanent chooses none, or off the battlefield.
    string? ChosenCardName = null,
    // zone fan (#4397) — CR 400.2: the zone a card is in (the ZoneType name:
    // "Library", "Hand", "Battlefield", "Graveyard", "Exile", "Stack",
    // "Command", "Sideboard") and its owner's player id. Both are public even
    // when the card itself is hidden, so a client can open the right pile.
    // Null only from constructions predating these fields (and OwnerId for a
    // card with no owner).
    string? Zone = null,
    Guid? OwnerId = null,
    // majik.client#52 — what the refused card is missing, in plain words for
    // a player, as one sentence that names neither the card nor an item
    // ("Dash is not supported yet."). A client shows it beside the card;
    // NotPlayableReason stays the full reason. Set only when IsPlayable is
    // false; null otherwise.
    string? NotPlayableSummary = null,
    // #4771 — CR 903.3: true when the card is a commander, in every zone the
    // viewer can see it in (command zone, battlefield, stack, graveyard,
    // exile, a hand the viewer may see). The designation belongs to the card,
    // so it follows it through zone changes and control changes; a copy of a
    // commander is not one. A face-down permanent or a card exiled face down
    // (and its FaceDownCard) is marked only for a player who may look at it
    // (CR 708.2, 406.3). False for a card the viewer may not look at, the
    // "(hidden)" placeholder included, and in a game without commanders.
    bool IsCommander = false,
    // #5351 — every keyword of Keywords and UnprovenKeywords once more, with where
    // it comes from: native (printed, or copied by a copy effect, CR 707.2) or
    // added by an effect (CR 613.1f). Same names, Keywords first, then
    // UnprovenKeywords. Additive: Keywords and UnprovenKeywords are unchanged
    // for older clients. Null only from constructions predating this field.
    IReadOnlyList<KeywordDto>? KeywordDetails = null,
    IReadOnlyList<PrintedFaceDto>? PrintedFaces = null,
    FaceStatusDto? FaceStatus = null,
    Guid? BattleProtectorId = null);

/// <summary>
/// #5351 — one keyword of a card and where it comes from (CR 613.1f, 707.2).
/// A keyword is native when it is one of the object's copiable values: printed
/// on the card, or copied by a copy effect. Anything else is added: a layer 6
/// effect (equipment, an aura, an anthem, "gains flying until end of turn", a
/// granting permanent such as Agatha's Soul Cauldron), a keyword counter (added
/// by the permanent that has it), or an exception of a copy effect (CR 707.9b).
/// A keyword that is printed and also granted is native.
/// </summary>
/// <param name="Name">The name as <see cref="CardSnapshotDto.Keywords"/> lists it
/// ("Flying", "Ward 2", "Protection from red").</param>
/// <param name="Added">True when an effect added it; false when it is native.</param>
/// <param name="AddedByCardId">The instance id of the object whose effect added
/// it: the permanent with the static ability (equipment, aura, anthem), the card
/// whose spell or ability created the effect, the permanent itself for a keyword
/// counter. Null when it is native, when no object is known for the effect, or
/// when the object is hidden from the viewer.</param>
/// <param name="AddedByCardName">That object's name; null in the same cases.</param>
/// <param name="Unproven">True for a keyword of <see cref="CardSnapshotDto.UnprovenKeywords"/>.</param>
public sealed record KeywordDto(
    string Name,
    bool Added = false,
    Guid? AddedByCardId = null,
    string? AddedByCardName = null,
    bool Unproven = false);

/// <summary>One ability of a card.</summary>
/// <param name="Kind">"Activated", "Loyalty", "Triggered", "Static", ….</param>
/// <param name="Description">A label. For an activated ability the object has
/// because another card's abilities are granted to it (#4350: Agatha's Soul
/// Cauldron, CR 613.1f / 607.2a) it is readable: "<see cref="Text"/> (from
/// <see cref="GrantedFromCardName"/>)". Otherwise unchanged (an activated
/// ability's type name, a loyalty ability's signed cost).</param>
/// <param name="Id">The ability id to echo back in
/// <c>ActivateAbilityCommand.AbilityId</c> / <c>ActivateLoyaltyAbilityCommand</c>.</param>
/// <param name="Text">#4350 — a granted ability's rules text as this object has
/// it: the printed line of the card it came from, with that card's name read as
/// this object's (CR 201.5): "Remove a +1/+1 counter from Badgermole Cub: It
/// deals 1 damage to any target." Null for an object's own abilities.</param>
/// <param name="Cost">#4350 — a granted ability's cost, the text before the
/// colon ("{4}", "Remove a +1/+1 counter from Badgermole Cub"). Null for an
/// object's own abilities.</param>
/// <param name="GrantedFromCardName">#4350 — the card a granted ability came
/// from ("Walking Ballista"). Null for an object's own abilities.</param>
/// <param name="GrantedFromCardId">#4350 — that card's instance id (an exiled
/// card, listed in the granting permanent's <c>ImprintedCards</c>).</param>
/// <param name="GrantedByCardId">#4350 — the instance id of the permanent whose
/// effect grants the ability (the Cauldron).</param>
/// <param name="Added">#5351 — true when an effect added the ability to the
/// object (CR 613.1f): an aura or equipment, an anthem, a granting permanent such
/// as Agatha's Soul Cauldron, "gains ... until end of turn", a granted keyword's
/// ward trigger. False when it is native: one of the object's copiable values,
/// printed or copied by a copy effect (CR 707.2). Holds for every kind of ability.</param>
/// <param name="AddedByCardId">#5351 — the instance id of the object whose effect
/// added the ability (the permanent with the static ability, the card whose spell
/// or ability created the effect). Null when it is native, when no object is known
/// for the effect, or when the object is hidden from the viewer.</param>
/// <param name="AddedByCardName">#5351 — that object's name; null in the same cases.</param>
public sealed record AbilityDto(
    string Kind,
    string Description,
    Guid? Id = null,
    string? Text = null,
    string? Cost = null,
    string? GrantedFromCardName = null,
    Guid? GrantedFromCardId = null,
    Guid? GrantedByCardId = null,
    bool Added = false,
    Guid? AddedByCardId = null,
    string? AddedByCardName = null);

/// <summary>One object on the stack. <see cref="GameStateDto.Stack"/> lists
/// them BOTTOM to TOP: the last element is the top of the stack, the object
/// that resolves next (CR 608.1).</summary>
public sealed record StackObjectDto(
    Guid Id,
    string Kind,
    Guid? ControllerId,
    string Description,
    // CR 601.2c / 603.3d / 115.1 — the object's chosen targets, in the order
    // they were announced (target slots in order, then each slot's picks).
    // Empty when it has no targets; null only from constructions predating
    // this field. CR 706 — a target card in a zone hidden from the viewer
    // (an opponent's hand, any library) is listed with Id = Guid.Empty, the
    // same placeholder hidden zones use; its Kind is still "Card".
    IReadOnlyList<TargetRefDto>? Targets = null,
    // CR 601.2a — true while this spell is still being cast: it moved to the
    // stack as the first step of casting and its caster is choosing modes,
    // X, targets or paying costs (CR 601.2b–h). Always the top entry. Its Id
    // is the id it keeps once the cast completes; Targets lists those chosen
    // so far. If the cast is cancelled or rewound (CR 732), it disappears
    // from the stack and the card is back in its owner's hand in the next
    // snapshot.
    bool IsBeingCast = false,
    // The InstanceId of the card this object comes from: for a spell, the card
    // being cast (CR 601.2a); for an activated or triggered ability, its source
    // (CR 113.7), a permanent or a card in another zone. Card ids are kept
    // across zone moves, so it is the id the client saw in the hand or on the
    // battlefield. Null when there is no source card, or when that card is in a
    // zone hidden from the viewer (CR 706: a library, another player's hand).
    Guid? SourceCardId = null,
    // CR 113.2 / 602.1 — an ability's own text: for an activated ability
    // "cost: effect" (costs in brace form), for a triggered ability its effect
    // text (the same Text TriggeredAbilityTriggeredPayload carries). The engine
    // keeps no printed trigger sentence, so this is the generated effect text.
    // Null for a spell (its card carries the oracle text), and when the source
    // is in a zone hidden from the viewer or is a face-down permanent the
    // viewer may not look at (CR 706, CR 708.2).
    string? RulesText = null,
    // The id of the ability this entry comes from. Triggered: the ability's
    // id, which TriggeredAbilityTriggeredPayload.AbilityId names (that event is
    // published when the ability triggers, before it is put on the stack,
    // CR 603.3, so it cannot carry the entry id; this field is the link).
    // Activated: the activated ability's id as listed on its card
    // (AbilityDto.Id), not the stack copy's. Null for a spell.
    Guid? AbilityId = null,
    // #4118 — a spell's card (CR 112.1, 601.2a): its characteristics on the
    // stack, as for any card. Null for an ability, and for a spell of a
    // face-down card to a player who may not look at it.
    CardSnapshotDto? Card = null)
{
    /// <summary>The X announced for an activated or loyalty ability (CR 602.2b), if any.</summary>
    public int? ChosenX { get; init; }
}

/// <summary>A reference to a chosen target. <see cref="Kind"/> is "Card"
/// (<see cref="Id"/> = the card's InstanceId), "Player" (the player id) or
/// "Spell" (the targeted stack object's <see cref="StackObjectDto.Id"/>): a
/// spell, or an activated or triggered ability on the stack (CR 115.1d, e.g.
/// Stifle's target). A target that is on the stack more than once (an ability
/// that triggered twice, CR 603.3) is listed once per entry, by each entry's
/// id: the engine targets the ability itself, and countering it removes every
/// entry.</summary>
public sealed record TargetRefDto(Guid Id, string Kind);

public sealed record ManaPoolDto(int Generic, int White, int Blue, int Black, int Red, int Green, int Colorless)
{
    public static readonly ManaPoolDto Empty = new(0, 0, 0, 0, 0, 0, 0);
}

/// <summary>Wire-format event. <see cref="Payload"/> holds type-specific data as raw JSON.
/// <para>PLAN 04 — <see cref="Seq"/> is the per-game monotonic sequence number
/// stamped on this event. All per-player masked variants of one engine event
/// share the same <see cref="Seq"/> (they already share <see cref="EventId"/>),
/// so gap-detection on the public seq never produces false positives across
/// seats. Defaults to 0 for any construction predating the seq plumbing.</para></summary>
public sealed record EventDto(Guid EventId, string Type, DateTime At, JsonElement Payload, long Seq = 0);

/// <summary>
/// Per-emission envelope grouping a public <see cref="EventDto"/> with
/// optional per-player variants. <see cref="PerPlayer"/> is null for
/// events whose payload is identical for every viewer (the common case);
/// non-null for CR 706 hidden-information events
/// (<see cref="Majik.Core.Events.CardMovedEvent"/>,
/// <see cref="Majik.Core.Events.CardDrawnEvent"/> when both zones are
/// hidden — e.g. a draw, or a return-to-library effect) so the bridge
/// can route a per-recipient broadcast instead of a group fan-out. Keys
/// in <see cref="PerPlayer"/> are engine <c>Player.Id</c> guids; values
/// are pre-masked <see cref="EventDto"/>s scoped to that viewer.
///
/// <see cref="Public"/> is the spectator / debug variant (full reveal)
/// and is always populated. The <see cref="GameFacade.Subscribe(Action{EventDto})"/>
/// legacy subscription hands subscribers <see cref="Public"/>; bridge
/// code uses <see cref="GameFacade.SubscribeEnvelopes"/> to access the
/// per-player dictionary.
///
/// <para><see cref="Spectator"/> (set whenever <see cref="PerPlayer"/> is) is
/// the variant for a recipient that is not a seated player: masked as for
/// someone who may look at no hidden card (CR 706: hand and library contents
/// hidden, CR 708.2 face-down names withheld). A non-player must never get
/// <see cref="Public"/> for a masked event.</para>
/// </summary>
public sealed record EventEnvelope(
    EventDto Public,
    IReadOnlyDictionary<Guid, EventDto>? PerPlayer,
    EventDto? Spectator = null);

/// <summary>
/// Server → client envelope signalling that the engine is awaiting a
/// command from <see cref="PlayerId"/>. The client renders the
/// appropriate UI and responds via POST /games/{id}/commands with a
/// command of one of the kinds in <see cref="ExpectedKinds"/>.
/// <para>
/// <see cref="Candidates"/> + <see cref="Label"/> are populated only for
/// prompts that carry an engine-pre-filtered card list the player picks
/// from (currently library-search via
/// <see cref="Majik.Core.Players.Agents.IPlayerAgent.ChooseLibraryPickAsync"/>).
/// Null on every other prompt kind. Including the candidate snapshot
/// here is necessary because the library is otherwise hidden in
/// <see cref="GameStateDto"/> (CR 706) — without it the portal has no
/// safe way to render the choice. Opponent visibility is unaffected
/// (opponents already know the searcher is thinking).
/// </para>
/// <para>
/// <see cref="LibraryView"/> is the cards the player looks at for a library
/// pick, top to bottom: the library searched (CR 701.23a;
/// <see cref="SearchedLibraryOf"/> says whose), or only the cards an effect
/// shows them (CR 701.20e). Never more than that: a library is hidden (CR
/// 401.2). Non-null only on library-pick prompts.
/// <c>Candidates.Select(c =&gt; c.InstanceId)</c> is the subset that may be
/// taken; the client mutes the rest.
/// Serialized as <c>libraryView</c> (camelCase) on the wire via
/// System.Text.Json default policy.
/// </para>
/// </summary>
public sealed record PromptDto(
    Guid GameId,
    Guid PlayerId,
    IReadOnlyList<string> ExpectedKinds,
    IReadOnlyList<CardSnapshotDto>? Candidates = null,
    string? Label = null,
    IReadOnlyList<CardSnapshotDto>? LibraryView = null,
    /// <summary>
    /// CR 701.42 — peeked top N of the searching player's library on a
    /// surveil prompt, in top-to-bottom order. The client surfaces each
    /// card with two choices ("to graveyard" vs "keep on top") and assembles
    /// a <c>ChooseSurveilCommand</c> partitioning the peeked set.
    /// Non-null only on surveil prompts; null on every other prompt kind.
    /// Privacy: shipped per-recipient like <see cref="LibraryView"/>, never
    /// broadcast to opponents or spectators.
    /// </summary>
    IReadOnlyList<CardSnapshotDto>? SurveilView = null,
    /// <summary>
    /// CR 117.x / 605.1 — Yes/No prompt envelope (e.g. shock-land
    /// "pay 2 life?" choice). Non-null only on Yes/No prompts; null on
    /// every other prompt kind. The portal renders a modal showing
    /// <see cref="YesNoViewDto.Question"/> (and, when present,
    /// <see cref="YesNoViewDto.SourceCardName"/> as the modal header so
    /// the player knows which permanent triggered the prompt), and
    /// dispatches a <c>ChooseYesNoCommand</c> with the bool answer on
    /// click.
    /// </summary>
    YesNoViewDto? YesNoView = null,
    /// <summary>
    /// CR 701.15 — payload for a reveal-and-choose prompt (Malevolent
    /// Rumble, Impulse, Sleight of Hand, See the Unwritten, …). Non-null
    /// only on <c>chooseFromRevealed</c> prompts; null on every other
    /// prompt kind. The portal renders every card in
    /// <see cref="RevealView.Revealed"/>; cards whose <c>InstanceId</c> is
    /// in <see cref="RevealView.EligibleInstanceIds"/> are clickable +
    /// highlighted, the rest are muted/non-clickable. A
    /// <see cref="ChooseFromRevealedCommand"/> with the picked InstanceId
    /// (or null when <see cref="RevealView.Optional"/> = true and the
    /// player declines) is dispatched on submit.
    /// </summary>
    RevealView? RevealView = null,
    /// <summary>
    /// CR 103.4 — number of cards the player must put on the bottom of their
    /// library after a London mulligan (equals the number of mulligans
    /// taken). Non-null only on <c>ChooseCardsToBottomCommand</c> prompts;
    /// null on every other prompt kind. The portal renders a "bottom N
    /// card(s)" label and gates submission to exactly this many picks. A
    /// matching <c>ChooseCardsToBottomCommand</c> carrying exactly
    /// <see cref="BottomCount"/> in-hand instance ids is dispatched on submit.
    /// </summary>
    int? BottomCount = null,
    /// <summary>
    /// CR 700.6 / 701.x — descriptor for a generic declarative choice surfaced
    /// via <see cref="Majik.Core.Players.Agents.IPlayerAgent.ChooseAsync"/>
    /// (the "Sacrifice another creature" cost on Yawgmoth / Thran Physician,
    /// Grist's −2 sacrifice, Sungold Sentinel, Serra's Emissary, the cast-gift
    /// recipient, …). Non-null only on <c>ChoiceCommand</c> prompts; null on
    /// every other prompt kind. The picking pool is shipped on the existing
    /// <see cref="Candidates"/> field (the engine-resolved legal candidates);
    /// the portal renders a PickOne/PickN grid over them, gated by
    /// <see cref="ChoiceViewDto.Min"/>..<see cref="ChoiceViewDto.Max"/>, and
    /// echoes <see cref="ChoiceViewDto.Kind"/> back in its
    /// <c>ChoiceCommand</c>. Without this descriptor (and the candidates) the
    /// portal had nothing to render and the game wedged holding the prompt.
    /// </summary>
    ChoiceViewDto? ChoiceView = null,
    /// <summary>
    /// CR 601.2d / CR 119.4 — per-prompt body for a "deals N damage divided as
    /// you choose among …" allocation prompt (Inferno Titan, Fury, Avacyn's
    /// Judgment, Arc Lightning, …). Non-null only on
    /// <c>ChooseDamageDivisionCommand</c> prompts; null on every other prompt
    /// kind. The portal renders one numeric input per
    /// <see cref="DamageDivisionViewDto.Targets"/> row (each labelled by name),
    /// gating submission so every target gets at least 1 and the amounts sum to
    /// exactly <see cref="DamageDivisionViewDto.TotalDamage"/> (CR 119.4), then
    /// dispatches a <c>ChooseDamageDivisionCommand</c> carrying one
    /// <see cref="DamageDivisionAllocationDto"/> per target. The engine still
    /// defensively normalises the returned split (clamps each ≥1, reconciles
    /// the total) so a misbehaving client can never deal the wrong amount.
    /// </summary>
    DamageDivisionViewDto? DamageDivisionView = null,
    /// <summary>
    /// CR 115 — players offered as legal targets on a targets prompt (Lightning
    /// Bolt "any target", "target player", "target opponent", …). Non-null only
    /// when the resolved target pool contains at least one player; null on every
    /// other prompt kind and on targets prompts that offer only permanents. The
    /// portal renders each player's HUD as a clickable target gated by this list,
    /// echoing the chosen <see cref="PlayerCandidateDto.Id"/> back in its
    /// <c>ChooseTargetsCommand.TargetInstanceIds</c>. Before this field, players
    /// in the pool were silently dropped by the card-only candidate snapshot, so
    /// a player could never be chosen as a target in the UI.
    /// </summary>
    IReadOnlyList<PlayerCandidateDto>? PlayerCandidates = null,
    /// <summary>
    /// CR 115 — spells on the stack offered as legal targets on a targets prompt
    /// (Counterspell "target spell", Negate, …). Non-null only when the resolved
    /// target pool contains at least one stack <see cref="Majik.Core.Spells.ISpell"/>;
    /// null on every other prompt kind and on targets prompts that offer no stack
    /// spells. The portal makes the already-rendered stack chip's matching items
    /// clickable, echoing the chosen <see cref="StackCandidateDto.Id"/> back in its
    /// <c>ChooseTargetsCommand.TargetInstanceIds</c>. Before this field, spells in
    /// the pool were silently dropped by the card+player-only candidate snapshot, so
    /// a spell could never be chosen as a target in the UI.
    /// </summary>
    IReadOnlyList<StackCandidateDto>? StackCandidates = null,
    /// <summary>
    /// CR 701.20 — peeked top N of the scrying player's library on a scry
    /// prompt, in top-to-bottom order. The client surfaces each card with two
    /// choices ("to bottom" vs "keep on top") and assembles a
    /// <c>ChooseScryCommand</c> partitioning the peeked set. Non-null only on
    /// scry prompts; null on every other prompt kind. Privacy: shipped
    /// per-recipient like <see cref="LibraryView"/> / <see cref="SurveilView"/>,
    /// never broadcast to opponents or spectators. Mirrors
    /// <see cref="SurveilView"/> exactly (scry's "bottom" replaces surveil's
    /// "graveyard").
    /// </summary>
    IReadOnlyList<CardSnapshotDto>? ScryView = null,
    /// <summary>
    /// CR 117 / 305 / 601 / 602 / 605 / 606 — the specific legal actions the
    /// prompted player can take at this priority window: lands they may play,
    /// cards they may cast, and abilities they may activate right now (see
    /// <see cref="LegalActionsDto"/>). Non-null only on priority prompts
    /// (<c>ExpectedKinds</c> contains <c>PassPriorityCommand</c>); null on every
    /// other prompt kind. Finer-grained than <see cref="ExpectedKinds"/>, which
    /// stays the coarse, permissive command-type list.
    /// </summary>
    LegalActionsDto? LegalActions = null,
    /// <summary>
    /// CR 508.1a — instance ids of the creatures the engine determined can be
    /// declared as attackers. Non-null only on declare-attackers prompts
    /// (empty when none can attack); null on every other prompt kind.
    /// </summary>
    IReadOnlyList<Guid>? EligibleAttackerIds = null,
    /// <summary>
    /// CR 509.1a — instance ids of the attacking creatures the defending player
    /// may block. Non-null only on declare-blockers prompts; null otherwise.
    /// </summary>
    IReadOnlyList<Guid>? AttackerIds = null,
    /// <summary>
    /// CR 509.1a — instance ids of the defending player's creatures the engine
    /// determined can be declared as blockers. Non-null only on
    /// declare-blockers prompts (empty when none can block); null otherwise.
    /// </summary>
    IReadOnlyList<Guid>? EligibleBlockerIds = null,
    /// <summary>
    /// CR 603.3b — the triggered abilities the player must order, in the
    /// engine's default order. <c>OrderTriggersCommand.StackObjectIdsInOrder</c>
    /// must list every <see cref="TriggerOptionDto.TriggerId"/> exactly once.
    /// Non-null only on order-triggers prompts; null on every other prompt kind.
    /// </summary>
    IReadOnlyList<TriggerOptionDto>? TriggerOptions = null,
    /// <summary>
    /// CR 107.3 / 601.2b — smallest legal value for <c>ChooseXCommand.X</c>
    /// (always 0: X can't be negative). Non-null only on choose-X prompts.
    /// </summary>
    int? MinX = null,
    /// <summary>
    /// Largest X the player could currently pay for, when the engine can tell:
    /// only for a spell being cast with {X} in its mana cost, computed as
    /// (floating mana + one activation of every untapped mana source − the rest
    /// of the effective cost) ÷ the number of {X} symbols. A hint for the UI,
    /// not enforced. Null when the engine knows no upper bound (X chosen during
    /// resolution, activated-ability X, …) and on every other prompt kind.
    /// </summary>
    int? MaxX = null,
    /// <summary>
    /// CR 700.2 — the modes of a modal spell or ability, in printed order.
    /// <see cref="ModeOptionDto.Index"/> is the value <c>ChooseModeCommand.ModeIndex</c>
    /// accepts on a choose-mode prompt. On a "choose one or more" prompt
    /// (answered with <c>ChoiceCommand</c>) each mode also appears on
    /// <see cref="ChoiceOptions"/> in the same order. Null on every other prompt kind.
    /// </summary>
    IReadOnlyList<ModeOptionDto>? ModeOptions = null,
    /// <summary>CR 700.2d / 700.2e — fewest modes to choose. Set whenever
    /// <see cref="ModeOptions"/> is.</summary>
    int? MinModes = null,
    /// <summary>CR 700.2d / 700.2e — most modes to choose. Set whenever
    /// <see cref="ModeOptions"/> is.</summary>
    int? MaxModes = null,
    /// <summary>
    /// Every option of a declarative choice prompt (<c>ExpectedKinds</c> contains
    /// <c>ChoiceCommand</c>), in the engine's order: cards, players, stack spells
    /// and value options (a colour, a card name, a mode) alike. Each
    /// <see cref="ChoiceOptionDto.Id"/> is what <c>ChoiceCommand.SelectedInstanceIds</c>
    /// accepts. Non-null on every choice prompt (empty for a plain yes/no); null
    /// on every other prompt kind. <see cref="Candidates"/> /
    /// <see cref="PlayerCandidates"/> keep carrying the card / player snapshots.
    /// </summary>
    IReadOnlyList<ChoiceOptionDto>? ChoiceOptions = null,
    /// <summary>
    /// CR 601.2g-h — what a mana payment prompt (<c>ChooseManaCommand</c>) pays
    /// for: a spell, or an activated ability (CR 602.2b). Non-null on a mana
    /// prompt; null on every other prompt kind.
    /// </summary>
    ManaPaymentViewDto? ManaPayment = null,
    /// <summary>
    /// CR 732.1 / 601.2 — why the engine reversed this player's last cast
    /// (an illegal cast it rewound itself, e.g. no mode of a modal spell had a
    /// legal target), shown once on the next prompt to that player. Null
    /// otherwise. A cast the player cancelled carries no notice.
    /// </summary>
    string? Notice = null,
    /// <summary>
    /// CR 508.1 — declare-attackers prompts only (null otherwise): one entry
    /// per creature in <see cref="EligibleAttackerIds"/>, in the same order.
    /// <para>
    /// A legal attack declaration (<c>DeclareAttackersCommand</c>):
    /// (1) names each attacker at most once, every one from this list, each
    /// attacking one of its own <see cref="AttackOptionDto.DefenderIds"/>;
    /// (2) breaks no restriction: a creature with
    /// <see cref="AttackOptionDto.CantAttackAlone"/> is never the only
    /// attacker (CR 506.5);
    /// (3) obeys at least <see cref="RequirementsToObey"/> requirements, where
    /// each attacker obeys the number
    /// <see cref="AttackOptionDto.RequirementsByDefender"/> gives for what it
    /// attacks (CR 508.1d). <see cref="RequirementsToObey"/> is the
    /// most any restriction-respecting declaration can obey, so it may be less
    /// than the number of <c>MustAttack</c> creatures (a lone must-attack
    /// creature that can't attack alone, with nothing able to attack beside it
    /// for free, may stay home), and when it equals that number with one such
    /// creature, another creature has to attack beside it.
    /// </para>
    /// <para>
    /// An attack on a defender under an attack tax (Ghostly Prison, CR
    /// 508.1g) is legal to declare: the engine then asks for the payment and
    /// removes an attacker whose tax is not paid. The engine refuses any other
    /// declaration with the reason and keeps the prompt open.
    /// </para>
    /// </summary>
    IReadOnlyList<AttackOptionDto>? AttackOptions = null,
    /// <summary>
    /// CR 509.1a / 509.1b — declare-blockers prompts only (null otherwise):
    /// for each creature in <see cref="EligibleBlockerIds"/> that can block at
    /// least one attacker, the attackers it may legally block. <b>A client
    /// must draw blocks from this list, not from <see cref="EligibleBlockerIds"/>
    /// × <see cref="AttackerIds"/></b>: a creature listed in
    /// <see cref="EligibleBlockerIds"/> is untapped and able to block in
    /// general, but has no entry here when no attacker is legal for it
    /// (flying without reach, protection, "can't be blocked" effects, "can
    /// block only creatures with flying"…).
    /// <para>
    /// A legal block declaration (<c>DeclareBlockersCommand</c>):
    /// (1) names distinct pairs from <see cref="BlockOptionDto.AttackerIds"/>
    /// up to each blocker's <see cref="BlockOptionDto.MaxAttackers"/>;
    /// (2) breaks no restriction: every attacker that is blocked at all has at
    /// least its <see cref="AttackerBlockRuleDto.MinBlockers"/> blockers, and
    /// a creature with <see cref="BlockOptionDto.CantBlockAlone"/> is never
    /// the only blocker (CR 506.5);
    /// (3) obeys at least <see cref="RequirementsToObey"/> requirements.
    /// For each pair use <see cref="BlockOptionDto.RequirementWeights"/> when present;
    /// otherwise a pair obeys one if its attacker has
    /// <see cref="AttackerBlockRuleDto.MustBeBlockedByAllAble"/> (CR 509.1c).
    /// </para>
    /// The engine refuses any other declaration with the reason and keeps the
    /// prompt open.
    /// </summary>
    IReadOnlyList<BlockOptionDto>? BlockOptions = null,
    /// <summary>
    /// CR 509.1b / 509.1c — declare-blockers prompts only (null otherwise):
    /// one entry per attacker in <see cref="AttackerIds"/>, in the same order.
    /// See <see cref="BlockOptions"/> for how the fields combine.
    /// </summary>
    IReadOnlyList<AttackerBlockRuleDto>? AttackerBlockRules = null,
    /// <summary>
    /// CR 508.1d / 509.1c — declare-attackers and declare-blockers prompts
    /// only (null otherwise): the number of requirements a legal declaration
    /// obeys, counted as described on <see cref="AttackOptions"/> (attacks)
    /// and <see cref="BlockOptions"/> (blocks). 0 when no requirement applies.
    /// </summary>
    int? RequirementsToObey = null,
    /// <summary>
    /// CR 115.1b / 601.2c / 602.2b — targets prompts only (<c>ExpectedKinds</c>
    /// contains <c>ChooseTargetsCommand</c>; null on every other prompt kind):
    /// how many targets this requirement takes and which of the spell's or
    /// ability's requirements it is. A <c>ChooseTargetsCommand</c> names
    /// between <see cref="TargetsViewDto.MinTargets"/> and
    /// <see cref="TargetsViewDto.MaxTargets"/> different candidates; "up to
    /// one target" has a minimum of 0, so answering with no target is legal.
    /// </summary>
    TargetsViewDto? TargetsView = null,
    /// <summary>
    /// #3983 — "choose a card name" prompts only (<c>ExpectedKinds</c> contains
    /// <c>ChooseCardNameCommand</c>; null on every other prompt kind): CR 201.3,
    /// the player may name any card. Answered with <c>ChooseCardNameCommand</c>;
    /// <see cref="Majik.Core.Api.GameFacade.SearchCardNames"/> searches the names.
    /// </summary>
    CardNameViewDto? CardNameView = null,
    /// <summary>
    /// Library-pick prompts only. Set when the pick is a search (CR 701.23a):
    /// the player whose library <see cref="LibraryView"/> shows, which under
    /// player control (CR 720.1) is not <see cref="PlayerId"/>. Null when the
    /// player only looks at the cards in <see cref="LibraryView"/> (CR
    /// 701.20e): a client must not word that as a search.
    /// </summary>
    Guid? SearchedLibraryOf = null,
    /// <summary>CR 509.1c — a free legal declaration for scripting. On a block prompt,
    /// null means an empty declaration is legal.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<BlockerDeclarationDto>? DefaultBlocks = null,
    /// <summary>Proposed selections on their declaration review. An empty list
    /// proposes no declarations. Null means no proposal for this command.</summary>
    IReadOnlyList<AttackerDeclarationDto>? ProposedAttackers = null,
    IReadOnlyList<BlockerDeclarationDto>? ProposedBlockers = null);

/// <summary>
/// #3983 — body of <see cref="PromptDto.CardNameView"/>: a "choose a card name"
/// question (Pithing Needle, Cabal Therapist, The Stone Brain, CR 201.3).
/// </summary>
/// <param name="Label">What is asked ("Pithing Needle: choose a card name").</param>
/// <param name="Suggested">Names the player has seen (an opponent's revealed hand,
/// permanents, graveyard and exile), most likely first: shown above the search.</param>
/// <param name="NonlandOnly">"a nonland card name": a land's name is refused.</param>
/// <param name="SourceCardName">The card asking.</param>
public sealed record CardNameViewDto(
    string Label,
    IReadOnlyList<string> Suggested,
    bool NonlandOnly,
    string? SourceCardName);

/// <summary>
/// Body of <see cref="PromptDto.TargetsView"/> (#4349). The engine asks for a
/// spell's or ability's targets one requirement at a time, in printed order
/// (CR 601.2c, 602.2b); each targets prompt is one requirement.
/// </summary>
/// <param name="MinTargets">Fewest targets a legal answer names: 0 for "up to
/// N" and "any number of" (CR 115.1b), else the printed number. An answer with
/// fewer makes a cast or activation illegal, and the engine reverses it (CR
/// 601.2c, 602.2b, 732.1).</param>
/// <param name="MaxTargets">Most targets a legal answer names; an answer with
/// more is refused and the prompt stays open. It may exceed the candidates
/// offered ("any number of" carries a large number): a client caps it at the
/// candidates.</param>
/// <param name="RequirementIndex">0-based position of this requirement among
/// the spell's or ability's target requirements.</param>
/// <param name="RequirementCount">How many target requirements the spell or
/// ability has (1 for a single one). A requirement with no legal choice may be
/// passed over without a prompt, so not every position is always asked. The
/// requirement's text stays on the prompt's <c>Label</c>.</param>
public sealed record TargetsViewDto(
    int MinTargets,
    int MaxTargets,
    int RequirementIndex,
    int RequirementCount);

/// <summary>Body of <see cref="PromptDto.AttackOptions"/>.</summary>
/// <param name="AttackerId">The creature.</param>
/// <param name="DefenderIds">The players, planeswalkers and battles this creature may
/// attack (CR 508.1b, 802.3a): a <c>PlayerDto.Id</c> or a planeswalker's
/// <c>InstanceId</c>. Each attacker is declared against one of its own; with
/// several players they may differ between attackers (CR 802.3).</param>
/// <param name="MustAttack">It has an attack requirement it can obey without
/// paying a cost (CR 508.1d): "attacks each combat if able", or one about whom
/// it attacks. How many it obeys is in
/// <paramref name="RequirementsByDefender"/>.</param>
/// <param name="CantAttackAlone">It can't be the only attacker (CR 506.5).</param>
/// <param name="RequirementsByDefender">One number per
/// <paramref name="DefenderIds"/>, in the same order: how many requirements
/// this creature obeys by attacking that one (CR 508.1d, 802.3a).</param>
public sealed record AttackOptionDto(
    Guid AttackerId,
    IReadOnlyList<Guid> DefenderIds,
    bool MustAttack,
    bool CantAttackAlone,
    IReadOnlyList<int>? RequirementsByDefender = null);

/// <summary>Body of <see cref="PromptDto.BlockOptions"/>.</summary>
/// <param name="BlockerId">The creature.</param>
/// <param name="AttackerIds">The attackers it may legally block, every
/// restriction between the two obeyed (CR 509.1b). Restrictions on the whole
/// declaration (minimum blockers, "can't block alone") are in
/// <see cref="AttackerBlockRuleDto.MinBlockers"/> and
/// <see cref="CantBlockAlone"/>.</param>
/// <param name="CantBlockAlone">It can't be the only blocker (CR 506.5).</param>
/// <param name="MaxAttackers">Maximum distinct attackers for this blocker in this offer.</param>
/// <param name="RequirementWeights">When present, the number of requirements each
/// pair obeys, in <paramref name="AttackerIds"/> order.</param>
/// <param name="TaxedAttackerIds">Pairs that require paying a cost. These pairs
/// do not contribute to the free maximum (CR 509.1c).</param>
public sealed record BlockOptionDto(
    Guid BlockerId,
    IReadOnlyList<Guid> AttackerIds,
    bool CantBlockAlone,
    int MaxAttackers = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? RequirementWeights = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? TaxedAttackerIds = null);

/// <summary>Body of <see cref="PromptDto.AttackerBlockRules"/>.</summary>
/// <param name="AttackerId">The attacking creature.</param>
/// <param name="MinBlockers">If it is blocked at all, the fewest creatures
/// that must block it: 1, 2 for menace, or N for "can't be blocked except by
/// N or more creatures" (CR 509.1b). Leaving it unblocked is always allowed
/// by this rule.</param>
/// <param name="MustBeBlockedByAllAble">"All creatures able to block this
/// creature do so" (Lure, Breaker of Armies; CR 509.1c): each blocker that
/// blocks it obeys one requirement. It is a requirement, not a restriction:
/// it binds only as far as <see cref="PromptDto.RequirementsToObey"/> says
/// (for example, not at all when fewer than <see cref="MinBlockers"/>
/// creatures can block it).</param>
public sealed record AttackerBlockRuleDto(
    Guid AttackerId,
    int MinBlockers,
    bool MustBeBlockedByAllAble);

/// <summary>Body of <see cref="PromptDto.ManaPayment"/>. Display only.</summary>
/// <remarks>The prompt pays for a spell or for an activated ability's mana
/// cost. For an ability, <c>StackEntryId</c> is null and the source is the
/// permanent whose ability is being activated. A <c>ChooseManaCommand</c>
/// whose sources cannot pay an ability's cost (too few, mana they may spend
/// only on spells, or the permanent the cost itself taps or sacrifices) is
/// refused with the reason and the prompt stays open (CR 601.2g, 106.4).</remarks>
/// <param name="StackEntryId">For a spell: the id the spell has on the stack
/// once cast. The mana prompt comes before the spell moves to the stack, so the
/// entry is not in a snapshot taken while the prompt is open; it appears under
/// this id. Null for an activated ability.</param>
/// <param name="SourceCardId">The spell's card (still in its origin zone), or
/// the permanent whose ability is being activated.</param>
/// <param name="SourceName">The spell's or the permanent's name.</param>
/// <param name="TotalCost">The full cost being paid, brace form (<c>{1}{R}</c>).</param>
/// <param name="RemainingCost">What the floating mana pool does not cover, brace
/// form; <c>{0}</c> when it covers everything.</param>
/// <param name="AutoPayAvailable">Whether a <c>ChooseManaCommand</c> with no
/// sources (auto-pay) pays the cost.</param>
/// <param name="PayableSources">#3916 — the permanents a <c>ChooseManaCommand</c>
/// may name: each makes mana this cost still needs through an ability whose
/// mana may be spent on it, and naming listed sources that pay together is
/// accepted. Naming any other permanent is refused with
/// <see cref="Majik.Core.Api.ManaPaymentRefusedException"/>. Light only these. Empty when no
/// named answer can pay. Null when the seat was not given the list.</param>
/// <param name="AutoPayUnavailableReason">#3916 — when <paramref name="AutoPayAvailable"/>
/// is false, why; null otherwise. An empty answer is then refused with it,
/// unless no source can pay at all (the cast is then reversed).</param>
/// <param name="PhyrexianPips">CR 107.4f — the cost's Phyrexian pips in brace
/// form (<c>{B/P}</c>), each payable with one mana of its colour or 2 life. A
/// <c>ChooseManaCommand</c> names the ones paid with life by index in
/// <c>PhyrexianLifePips</c>. Null when the cost has none.</param>
/// <param name="LifeTotal">The paying player's life total, for the life choice
/// (CR 119.4: N life can be paid only with N or more). Null when the cost has
/// no Phyrexian pip.</param>
/// <param name="AutoPayCosts">#4075 — when auto-pay is available but must use a
/// source with a cost beyond tapping (life, damage, mana), one line per such
/// source ("Auto-pay will pay 1 life for Sunbaked Canyon"), to show before the
/// player answers; empty when auto-pay uses only free sources. Null when the
/// seat was not given the list, and when auto-pay is unavailable.
/// <para>The principle behind it and <paramref name="AutoPayUnavailableReason"/>:
/// auto-pay never spends a person's life silently. Where the person has a real
/// choice between mana and life (a Phyrexian pip, #4042), auto-pay is
/// unavailable and the person chooses (<c>NeedsChoice</c>); where the only
/// alternative to paying a cost is not to pay (Sunbaked Canyon when nothing
/// else makes {R}), auto-pay is available and announces the cost here first.
/// When both apply, unavailable wins: this list is then null.</para></param>
/// <param name="Proposal">The plan the engine would pay with; a
/// <c>ChooseManaCommand</c> that returns it (or names no source) pays so.
/// Null when the engine has none.</param>
/// <param name="Units">The kinds of mana unit a plan can spend.</param>
/// <param name="Abilities">The mana abilities a plan can activate.</param>
public sealed record ManaPaymentViewDto(
    Guid? StackEntryId,
    Guid SourceCardId,
    string SourceName,
    string TotalCost,
    string RemainingCost,
    bool AutoPayAvailable,
    IReadOnlyList<ManaSourceOptionDto>? PayableSources = null,
    ManaPaymentProblemDto? AutoPayUnavailableReason = null,
    IReadOnlyList<string>? PhyrexianPips = null,
    int? LifeTotal = null,
    IReadOnlyList<string>? AutoPayCosts = null,
    PaymentPlanDto? Proposal = null,
    IReadOnlyList<ManaUnitDto>? Units = null,
    IReadOnlyList<ManaAbilityOptionDto>? Abilities = null);

/// <summary>
/// CR 601.2g-h — how a cost is paid, on the wire.
/// </summary>
/// <param name="Activations">The mana abilities activated, in order.</param>
/// <param name="Assignments">Each unit of mana spent and the symbol it pays.
/// Null: the engine chooses the units for the abilities named.</param>
/// <param name="PhyrexianLifePips">Zero-based indexes into the prompt's
/// <c>ManaPaymentViewDto.PhyrexianPips</c> of the pips paid with 2 life each
/// (CR 107.4f); null or empty: none.</param>
public sealed record PaymentPlanDto(
    IReadOnlyList<ManaAbilityUseDto> Activations,
    IReadOnlyList<UnitAssignmentDto>? Assignments = null,
    IReadOnlyList<int>? PhyrexianLifePips = null);

/// <summary>One mana ability of a plan.</summary>
/// <param name="PermanentId">Its source.</param>
/// <param name="Ability">Which of the source's mana abilities
/// (<c>ManaAbilityOptionDto.Ability</c>).</param>
public sealed record ManaAbilityUseDto(Guid PermanentId, int Ability);

/// <summary>One unit of mana of a plan and the symbol it pays.</summary>
/// <param name="Unit">The unit's key on the prompt (<c>ManaUnitDto.Key</c>);
/// named once for each such unit spent.</param>
/// <param name="Pays">The symbol: <c>{W}</c>, <c>{U}</c>, <c>{B}</c>,
/// <c>{R}</c>, <c>{G}</c>, <c>{C}</c>, or <c>{1}</c> for one generic mana.</param>
public sealed record UnitAssignmentDto(string Unit, string Pays);


/// <summary>A kind of mana unit a payment prompt's plan can spend (CR 106.6):
/// floating in the pool, or made by one of the prompt's
/// <see cref="ManaPaymentViewDto.Abilities"/>.</summary>
/// <param name="Key">What a <c>UnitAssignmentDto</c> names. Valid for this
/// prompt only.</param>
/// <param name="Mana">Its type, brace form (<c>{R}</c>, <c>{C}</c>).</param>
/// <param name="SourceId">The object that made it; null when unknown.</param>
/// <param name="Floating">How many such units are in the pool now.</param>
/// <param name="Restriction">What it may be spent on, when restricted
/// (CR 106.6); null: anything.</param>
/// <param name="Rider">What happens when it is spent, when something does
/// ("that spell can't be countered"); null: nothing.</param>
/// <param name="Snow">A snow source made it, so it can pay {S} (CR 107.4h).</param>
public sealed record ManaUnitDto(string Key, string Mana, Guid? SourceId, int Floating, string? Restriction, string? Rider,
    bool Snow = false);

/// <summary>A mana ability the player could activate for a payment prompt's
/// cost (CR 605.3a): a plan names it by permanent and number.</summary>
/// <param name="PermanentId">Its source.</param>
/// <param name="Ability">The option number to echo in a payment command. A
/// negative number identifies one particular output in this prompt.</param>
/// <param name="Produces">What it says it makes, brace form.</param>
/// <param name="UnitKeys">The <see cref="ManaUnitDto.Key"/> of each unit it
/// says it makes.</param>
/// <param name="SpendsPermanent">Activating it sacrifices or discards.</param>
public sealed record ManaAbilityOptionDto(
    Guid PermanentId, int Ability, string Produces, IReadOnlyList<string> UnitKeys, bool SpendsPermanent);


/// <summary>#3916 — a permanent a mana prompt accepts as a source
/// (<see cref="ManaPaymentViewDto.PayableSources"/>).</summary>
/// <param name="PermanentId">The id a <c>ChooseManaCommand</c> names.</param>
/// <param name="Name">The permanent's name.</param>
/// <param name="Produces">What each of its mana abilities that can help makes,
/// brace form (<c>{B}</c>, <c>{C}</c>); <c>{?}</c> for an ability whose amount
/// is known only when it is activated.</param>
/// <param name="SpendsPermanent">Paying with it sacrifices it (an Eldrazi
/// Spawn, a Treasure): mark it apart from a land.</param>
/// <param name="CostNote">What using it costs beyond tapping it, to show as it
/// is ("Sacrifices Eldrazi Spawn"); null when nothing more.</param>
public sealed record ManaSourceOptionDto(
    Guid PermanentId,
    string Name,
    IReadOnlyList<string> Produces,
    bool SpendsPermanent,
    string? CostNote);

/// <summary>#3916 — why auto-pay is unavailable, or why named sources were
/// refused (<see cref="Majik.Core.Api.ManaPaymentRefusedException.Problem"/>).</summary>
/// <param name="Kind">One of: <c>WouldSacrifice</c> (only a source that
/// sacrifices itself can pay), <c>WouldSacrificeOrDiscard</c> (only a source
/// whose ability sacrifices or discards something else), <c>RestrictedMana</c>
/// (the mana may not be spent on this, CR 106.4), <c>NeedsChoice</c> (a
/// Phyrexian pip: mana or 2 life, CR 107.4f), <c>SourceSpentByCost</c> (the
/// permanent the cost itself taps or sacrifices, CR 602.2b),
/// <c>TooFewSources</c>, <c>SourceCannotPay</c> (a named source cannot pay any
/// of this), <c>SourcesDoNotPay</c> (the named sources do not pay it all),
/// <c>LifeNotPayable</c> (the pips named to pay with life are not this cost's,
/// or that much life cannot be paid, CR 107.4f, 119.4).
/// New kinds may be added; show <paramref name="Text"/> for any kind.</param>
/// <param name="PermanentIds">The permanents it is about, to highlight; may be empty.</param>
/// <param name="Text">To show as it is.</param>
public sealed record ManaPaymentProblemDto(
    string Kind,
    IReadOnlyList<Guid> PermanentIds,
    string Text);

/// <summary>One mode on <see cref="PromptDto.ModeOptions"/>.</summary>
/// <param name="Index">Zero-based printed index; the value <c>ChooseModeCommand.ModeIndex</c> accepts.</param>
/// <param name="Text">The mode's text.</param>
/// <param name="IsChoosable">CR 700.2 — false when the mode can't be chosen
/// (a targeted mode with too few legal targets, CR 601.2c). An answer naming it
/// is rejected with <paramref name="UnavailableReason"/>.</param>
/// <param name="UnavailableReason">Why the mode can't be chosen; null when it can.</param>
public sealed record ModeOptionDto(int Index, string Text, bool IsChoosable = true, string? UnavailableReason = null);

/// <summary>One option on <see cref="PromptDto.ChoiceOptions"/>.</summary>
/// <param name="Id">Id to send in <c>ChoiceCommand.SelectedInstanceIds</c>: the card's
/// instance id, the player's id, the stack spell's id, or — for a value option, which
/// has no engine id — a synthetic id that is stable for this prompt.</param>
/// <param name="Kind"><c>"Card"</c>, <c>"Player"</c>, <c>"Spell"</c> or <c>"Value"</c>.</param>
/// <param name="Label">Human-readable label (card / player name, colour, mode text, …).</param>
public sealed record ChoiceOptionDto(Guid Id, string Kind, string Label);

/// <summary>
/// One triggered ability on <see cref="PromptDto.TriggerOptions"/>.
/// </summary>
/// <param name="TriggerId">The id <c>OrderTriggersCommand.StackObjectIdsInOrder</c>
/// accepts for this trigger (the ability's stack-object id).</param>
/// <param name="SourceInstanceId">Instance id of the card / permanent the trigger
/// comes from; null when the source is not a card (e.g. an emblem).</param>
/// <param name="SourceName">Name of the source, or "" when unknown.</param>
/// <param name="Text">Best human-readable description the engine has: the
/// trigger's effect text when present, otherwise "&lt;source name&gt; trigger".</param>
public sealed record TriggerOptionDto(Guid TriggerId, Guid? SourceInstanceId, string SourceName, string Text);

/// <summary>
/// The specific legal actions at a priority window, shipped on
/// <see cref="PromptDto.LegalActions"/>. Computed by
/// <see cref="Majik.Core.Api.PriorityLegalActions"/> from the engine's own
/// timing, cost and activation gates; a client may make exactly these clickable.
/// </summary>
/// <param name="PlayableLandIds">CR 305.1 / 305.2 — instance ids of the lands
/// the player may play now (own main phase, empty stack, land drop available).</param>
/// <param name="CastableCardIds">CR 307.1 / 601.2 — instance ids of the cards the
/// player may cast now, from any zone: every card with at least one entry in
/// <paramref name="CastOptions"/> (timing permits, and the chosen way's cost is
/// payable from the pool plus untapped sources).</param>
/// <param name="ActivatableAbilities">CR 602 / 605 / 606 — abilities of permanents
/// the player controls whose activation is legal and payable now.</param>
/// <param name="CastOptions">CR 601.2b / 118.9 — every way the player may cast
/// each castable card now (zone and cost): the printed cost, flashback, a pitch
/// cost, a cast from exile, and so on. A client shows the labels and echoes
/// the chosen <see cref="CastOptionDto.Id"/> in <c>CastSpellCommand.CastOptionId</c>.</param>
/// <param name="UnavailableAbilities">Majik-Gaming-LLC/majik.client#114 — the activated and
/// loyalty abilities of permanents the player controls that are NOT in
/// <paramref name="ActivatableAbilities"/> now, each with a short reason, so a
/// client can show them greyed out. Mana abilities are left out. Display only:
/// <paramref name="ActivatableAbilities"/> stays the one list of what may be
/// activated. Null from constructions predating this field.</param>
public sealed record LegalActionsDto(
    IReadOnlyList<Guid> PlayableLandIds,
    IReadOnlyList<Guid> CastableCardIds,
    IReadOnlyList<AbilityRefDto> ActivatableAbilities,
    IReadOnlyList<CastOptionDto>? CastOptions = null,
    IReadOnlyList<UnavailableAbilityDto>? UnavailableAbilities = null,
    IReadOnlyList<UnlockDoorOptionDto>? UnlockDoorOptions = null);

public sealed record UnlockDoorOptionDto(string Id, Guid PermanentInstanceId, int DoorOrdinal,
    string Label, string ManaCost);

/// <summary>
/// Majik-Gaming-LLC/majik.client#114 — one ability of a permanent the player controls
/// that can't be activated now, on <see cref="LegalActionsDto.UnavailableAbilities"/>.
/// </summary>
/// <param name="PermanentInstanceId">The permanent that has the ability.</param>
/// <param name="AbilityId">The ability's id (<see cref="AbilityDto.Id"/> on the
/// permanent's snapshot).</param>
/// <param name="Kind"><c>"Activated"</c> (CR 602) or <c>"Loyalty"</c> (CR 606).</param>
/// <param name="Reason">Why, in a few words: "Not enough mana", "Can't pay the
/// cost", "Tapped", "Summoning sick" (CR 302.6), "Only as a sorcery" (CR 307.5,
/// 606.3), "Loyalty ability already used this turn" (CR 606.3), "Not enough
/// loyalty" (CR 606.5), "No legal targets" (CR 602.2b), "Its condition isn't
/// met" (CR 602.5b), "Its abilities can't be activated" (CR 602.5c), else
/// "Can't activate now". More may be added; show the text.</param>
public sealed record UnavailableAbilityDto(
    Guid PermanentInstanceId,
    Guid AbilityId,
    string Kind,
    string Reason);

/// <summary>
/// One way to cast one card, on <see cref="LegalActionsDto.CastOptions"/>
/// (CR 601.2b: the player announces an alternative cost as they cast).
/// </summary>
/// <param name="Id">Opaque id; echo it in <c>CastSpellCommand.CastOptionId</c>
/// together with <paramref name="CardInstanceId"/>.</param>
/// <param name="CardInstanceId">The card to cast.</param>
/// <param name="Zone">Where the card is cast from, by its zone's name:
/// <c>"Hand"</c>, <c>"Graveyard"</c>, <c>"Exile"</c> or <c>"Library"</c> (its
/// top card), or <c>"Command"</c> (the player's commander, CR 903.8: the
/// commander tax is inside <paramref name="ManaCost"/>).</param>
/// <param name="Kind"><c>"Normal"</c> (printed cost), <c>"Flashback"</c>
/// (CR 702.34), <c>"Pitch"</c> (an alternative cost that exiles a card from
/// hand, CR 118.9), <c>"FromExile"</c> (a permission to cast it from exile),
/// <c>"BackFace"</c> (a modal double-faced card's back face),
/// <c>"Kicked"</c> (the kicker paid with the mana cost, CR 702.33;
/// <paramref name="ManaCost"/> is the total cost, kicker included),
/// <c>"Evoke"</c> (the evoke cost, CR 702.74: mana, or a card exiled from hand
/// that the label names), <c>"Spectacle"</c> (the spectacle cost, CR 702.118:
/// offered only while an opponent of the caster has lost life this turn),
/// <c>"Suspend"</c> (CR 702.62: pay the suspend cost and
/// exile the card with time counters; not a cast, and nothing goes on the
/// stack. The card is cast when its last time counter is removed at its
/// owner's upkeep), <c>"SplitHalf"</c> (one half of a split card, CR 709.3),
/// <c>"Fuse"</c> (both halves of a split card with fuse, CR 702.102) or
/// <c>"Adventure"</c> (an adventurer card's adventure, CR 715.3)./// More kinds may be added; show <paramref name="Label"/> for any kind.</param>
/// <param name="ManaCost">The mana to pay, e.g. <c>"{2}{R}"</c>; <c>"{0}"</c>
/// when the option costs no mana.</param>
/// <param name="Label">Human text for the option, e.g. <c>"Flashback {2}{R}"</c>.</param>
public sealed record CastOptionDto(
    string Id,
    Guid CardInstanceId,
    string Zone,
    string Kind,
    string ManaCost,
    string Label,
    IReadOnlyList<int>? FaceSelection = null);

/// <summary>
/// One activatable ability on <see cref="LegalActionsDto.ActivatableAbilities"/>.
/// </summary>
/// <param name="PermanentInstanceId">Instance id of the permanent carrying the ability.</param>
/// <param name="AbilityId">Ability id to echo back: <c>ActivateAbilityCommand.AbilityId</c>
/// for <c>"Activated"</c>, <c>ActivateLoyaltyAbilityCommand.LoyaltyAbilityId</c> for
/// <c>"Loyalty"</c>. Mana abilities are addressed on the wire by permanent + colour
/// (<c>ActivateManaAbilityCommand</c>) and have no engine id, so for <c>"Mana"</c>
/// this is <see cref="Guid.Empty"/> and there is one entry per permanent with at
/// least one activatable mana ability.</param>
/// <param name="Kind"><c>"Mana"</c> (CR 605), <c>"Activated"</c> (CR 602) or
/// <c>"Loyalty"</c> (CR 606).</param>
public sealed record AbilityRefDto(Guid PermanentInstanceId, Guid AbilityId, string Kind);

/// <summary>
/// CR 601.2d / CR 119.4 — per-prompt body for a divided-damage allocation
/// prompt surfaced on <see cref="PromptDto.DamageDivisionView"/>. The
/// caster already chose the <see cref="Targets"/> (CR 601.2c); the engine
/// now needs the per-target amounts. <see cref="Targets"/> is in the engine
/// slot order — the client must echo each target's id back in its
/// <c>ChooseDamageDivisionCommand</c> so the engine maps the amounts to the
/// right slot regardless of UI row order.
/// </summary>
/// <para>
/// #4125: also the combat damage division prompt (CR 510.1c-d, 702.19b),
/// with <see cref="Combat"/> true. The amounts sum to <see cref="TotalDamage"/>.
/// Each row has its own <see cref="DamageDivisionTargetDto.MinimumAmount"/> and
/// its suggested amount. The judge checks blocker lethal and planeswalker
/// loyalty across the step, including any assignments still to be made.
/// The prompt label explains why the judge reopened a division.
/// </para>
public sealed record DamageDivisionViewDto(
    string SourceCardName,
    int TotalDamage,
    IReadOnlyList<DamageDivisionTargetDto> Targets,
    bool Combat = false,
    bool Trample = false,
    int MinimumPerTarget = 1);

/// <summary>
/// One chosen damage-division target surfaced on
/// <see cref="DamageDivisionViewDto.Targets"/>. <see cref="TargetId"/> is the
/// target's instance id (a <c>Permanent.InstanceId</c>) or, for a player
/// target, the <c>Player.Id</c>. <see cref="Name"/> is the human-readable
/// label the portal renders next to the numeric input.
/// </summary>
/// On a combat prompt (#4125) <see cref="LethalDamage"/> is the damage lethal
/// to a creature target (CR 702.19b; deathtouch makes it 1), null for the
/// player, planeswalker or battle attacked, and <see cref="SuggestedAmount"/>
/// is the engine's default amount for this target. <see cref="MinimumAmount"/>
/// is the lowest amount it can be assigned. When absent, the view's
/// <see cref="DamageDivisionViewDto.MinimumPerTarget"/> applies.
public sealed record DamageDivisionTargetDto(
    Guid TargetId,
    string Name,
    int? LethalDamage = null,
    int? SuggestedAmount = null)
{
    public int? MinimumAmount { get; init; }
}

/// <summary>
/// CR 700.6 / 701.x — per-prompt body for a generic declarative choice
/// surfaced on <see cref="PromptDto.ChoiceView"/>. Mirrors
/// <see cref="Majik.Core.Players.Agents.ChoiceRequest"/> on the wire so a
/// client can render the right picker and respond with a
/// <c>ChoiceCommand</c>.
/// <list type="bullet">
/// <item><see cref="Kind"/> — the
///   <see cref="Majik.Core.Players.Agents.ChoiceKind"/> enum name (e.g.
///   "PickOne", "PickN"). The portal echoes this verbatim in its
///   <c>ChoiceCommand.Kind</c> so the engine resolves the picks against the
///   right policy.</item>
/// <item><see cref="Min"/> / <see cref="Max"/> — inclusive bounds on how many
///   of <see cref="PromptDto.Candidates"/> the player must pick (e.g. 1/1 for
///   PickOne). The portal gates submission to this range.</item>
/// </list>
/// </summary>
public sealed record ChoiceViewDto(
    string Kind,
    int Min,
    int Max,
    IReadOnlyList<LegendConflictDto>? Conflicts = null);

public sealed record LegendConflictDto(Guid First, Guid Second);

/// <summary>
/// CR 701.15 — per-prompt body for reveal-and-choose prompts surfaced on
/// <see cref="PromptDto.RevealView"/>. The engine peeked the top of the
/// caster's library (or any equivalent "reveal these cards" effect) and
/// shipped every revealed card via <see cref="Revealed"/>.
/// <see cref="EligibleInstanceIds"/> is the subset the player may pick
/// from (filtered by the calling effect — e.g. "permanent card" for
/// Malevolent Rumble, "creature card" for See the Unwritten). The
/// remaining revealed cards are visible-only and not picking targets.
/// <para>
/// <see cref="Optional"/> mirrors the oracle "you may". When <c>true</c>
/// the portal renders a Decline button alongside the picker; the player
/// may dispatch a <see cref="ChooseFromRevealedCommand"/> with a null
/// <c>InstanceId</c>. When <c>false</c> the player must pick from
/// <see cref="EligibleInstanceIds"/> if non-empty; the Decline button is
/// hidden. When the eligible set is empty the engine treats the prompt
/// as informational-only — even mandatory "put one of them" clauses
/// can't force a pick from an empty set, so Decline is always the only
/// legal action there.
/// </para>
/// <para>
/// <see cref="Label"/> is human-readable describing the choice
/// ("Permanent to put into hand", "Creature to put onto the
/// battlefield"); surfaced verbatim by the portal modal header.
/// </para>
/// </summary>
public sealed record RevealView(
    IReadOnlyList<CardSnapshotDto> Revealed,
    IReadOnlySet<Guid> EligibleInstanceIds,
    bool Optional,
    string Label);

/// <summary>
/// Per-prompt body for CR 117.x / 605.1 Yes/No prompts surfaced on
/// <see cref="PromptDto.YesNoView"/>. <see cref="YesLabel"/> /
/// <see cref="NoLabel"/> default to "Yes" / "No" for plain may-clause
/// prompts; callers (engine-side) may override when the wire UI benefits
/// from a card-specific phrasing ("Pay 2 life" / "Enter tapped").
/// <see cref="SourceCardName"/> is optional — set by binder-chain callers
/// that know the triggering permanent (e.g. shock-land replacement passes
/// the land's name), so the portal modal can be titled "Overgrown Tomb"
/// instead of just "Choose".
/// </summary>
public sealed record YesNoViewDto(
    string Question,
    string YesLabel = "Yes",
    string NoLabel = "No",
    string? SourceCardName = null);

/// <summary>
/// Per-viewer auto-pass policy. Mirrors the portal-side
/// <c>AutoPassDeps</c> contract so the engine can apply the SAME
/// "should I pass this dead priority window?" decision server-side and
/// skip the HTTP round-trip volley (Slice 5a).
///
/// <list type="bullet">
///   <item><see cref="FullControl"/> — when <c>true</c>, the user is
///     holding the Full Control modifier (Ctrl). Auto-pass is suppressed
///     for every priority window; the human MUST be prompted.</item>
///   <item><see cref="PhaseStops"/> — sparse map from wire phase label
///     ("Untap", "Upkeep", "PreCombatMain", "PostCombatMain", …) to the
///     side the stop applies to: <c>"mine"</c> (stop on the viewer's
///     own turn) or <c>"theirs"</c> (stop on the opponent's turn).
///     Keys/values match the portal's <c>PhaseStops</c> shape.</item>
/// </list>
///
/// <para>Defaults: <see cref="FullControl"/> = false,
/// <see cref="PhaseStops"/> = standard MTG-client opponent-turn stops
/// (<c>BeginningOfCombat</c> + <c>End</c>, both <c>"theirs"</c>). The
/// engine auto-passes every other window on the opponent's turn — the
/// user is woken up at the two windows where they realistically want to
/// respond (pre-attacker-declaration + end step). Own-turn windows have
/// no stops by default; the empty-action gate (PriorityKinds.IsPassOnly)
/// auto-passes any dead window and the user still drives every action
/// they actually have available.</para>
/// </summary>
public sealed record AutoPassPrefs(
    bool FullControl,
    IReadOnlyDictionary<string, string> PhaseStops)
    : Majik.Core.Game.IAutoPassPrefsView
{
    /// <summary>
    /// Default prefs: FullControl off, opponent-turn stops at
    /// <c>BeginningOfCombat</c> and <c>End</c>. Mirrors the default
    /// hold-priority pattern shipped by MTG Arena / MTGO when Full
    /// Control is off — the human is auto-passed everywhere except the
    /// two windows where they typically want to interact on the
    /// opponent's turn (cast an instant before attackers are declared,
    /// or before the turn ends).
    /// </summary>
    public static readonly AutoPassPrefs Default = new(
        FullControl: false,
        PhaseStops: new Dictionary<string, string>
        {
            [nameof(Majik.Core.StateMachine.StepStateType.BeginningOfCombat)] = "theirs",
            [nameof(Majik.Core.StateMachine.StepStateType.End)] = "theirs",
        });
}
