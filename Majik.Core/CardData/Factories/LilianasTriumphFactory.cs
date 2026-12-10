using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Liliana's Triumph (War of the Spark, {1}{B}).
///
/// Instant. Oracle text (Scryfall, verified):
///   "Each opponent sacrifices a creature of their choice. If you control a
///    Liliana planeswalker, each opponent also discards a card."
///
/// ## Implemented (v1)
/// - Instant shape, mana cost {1}{B}, black.
/// - No targets (the card affects "each opponent", not a chosen target), so the
///   <see cref="SpellDefinition.TargetRequests"/> list is empty and there is no
///   modal choice. The opponent set is read from
///   <see cref="ChosenSpellParams.AllPlayers"/> (mirroring
///   <see cref="SheoldredsEdictFactory"/>).
/// - <b>Sacrifice half</b> — each opponent of the caster (CR 102.1) sacrifices
///   one creature "of their choice". This mirrors
///   <see cref="DiabolicEdictFactory"/> / <see cref="SheoldredsEdictFactory"/>:
///     1. Pre-filter the opponent's battlefield to creatures.
///     2. The affected player's agent drives the pick
///        (<see cref="IPlayerAgent.ChooseFromBattlefieldAsync"/>, intent
///        <see cref="BotIntent.Sacrifice"/>); a null / illegal pick falls back
///        deterministically to the first creature in battlefield order.
///     3. CR 701.16 — "sacrifice" moves the permanent battlefield → owner's
///        graveyard, bypassing Indestructible / regeneration. An opponent with
///        no creature sacrifices nothing (no-op); the spell still resolves.
/// - <b>Discard rider</b> — "If you control a Liliana planeswalker, each
///   opponent also discards a card." CR 608.2 — the condition is checked as the
///   spell resolves (it is part of the resolution, not an intervening-if
///   trigger). "Liliana planeswalker" = a permanent the caster controls with
///   <see cref="CardType.Planeswalker"/> and the
///   <see cref="CardSubtype.Liliana"/> subtype (CR 205.3j). When the condition
///   holds, each opponent discards one card of their own choice (CR 701.8a —
///   the discarding player chooses), mirroring <see cref="MindRotFactory"/>:
///     - The affected player's agent drives the pick
///       (<see cref="IPlayerAgent.ChooseFromHandAsync"/>, intent
///       <see cref="BotIntent.Discard"/>); a null / illegal pick falls back to
///       the first card in hand order.
///     - An opponent with an empty hand discards nothing (CR 701.8b — can't
///       discard what you don't have).
///
/// ## Why a named factory
/// The "each opponent sacrifices a creature of their choice" body is the
/// <see cref="SheoldredsEdictFactory"/> edict shape (agent-driven pick over the
/// "each opponent" iteration); the conditional discard rider reuses the
/// <see cref="MindRotFactory"/> agent-driven discard. No new engine mechanic is
/// introduced — planeswalker subtype detection
/// (<see cref="Card.HasSubtype"/>), <see cref="OracleSpellBinder.MoveToGraveyard"/>
/// with <see cref="ZoneMoveReason.Sacrifice"/>, and Hand → Graveyard discard all
/// pre-exist.
///
/// ## Deferred (v1 gaps)
/// - <b>Forced sacrifice / discard prompt UI</b>: the affected player's agent
///   receives the full candidate list; surfacing the choice to the portal
///   decision panel is deferred (same queue as Diabolic Edict / Mind Rot).
/// </summary>
[CardName("Liliana's Triumph")]
public static class LilianasTriumphFactory
{
    public const string CardName = "Liliana's Triumph";
    public const string Slug = "lilianas-triumph";
    public const string PrintedManaCost = "{1}{B}";

    /// <summary>
    /// Build the Liliana's Triumph instant from the embedded JSON definition
    /// (<c>lilianas-triumph.json</c>) via
    /// <see cref="CardDefinitionLoader.FromEmbeddedResource(string)"/> +
    /// <see cref="CardDefinitionFactory"/> (matching
    /// <see cref="SuddenEdictFactory"/>). Card shape only — the resolve-time
    /// sacrifice/discard body is built on demand via
    /// <see cref="BuildDefinition"/>.
    /// </summary>
    public static Instant Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var def = CardDefinitionLoader.FromEmbeddedResource(Slug);
        return (Instant)CardDefinitionFactory.Build(def, owner);
    }

    /// <summary>
    /// Build the <see cref="SpellDefinition"/> used when Liliana's Triumph is
    /// cast. No target requests and no modal choice (the card is "each
    /// opponent" / "of their choice"); the opponent set comes from
    /// <see cref="ChosenSpellParams.AllPlayers"/>.
    /// </summary>
    /// <param name="caster">The spell's controller — excluded from the "each
    /// opponent" iteration, and the player whose battlefield is checked for a
    /// Liliana planeswalker (the discard-rider condition).</param>
    /// <param name="allPlayers">All players in turn order (used to find the
    /// caster's opponents at resolution). Falls back to
    /// <see cref="ChosenSpellParams.AllPlayers"/> when the runtime supplies a
    /// fresher list at resolution time.</param>
    /// <param name="agent">Optional agent used to drive each affected player's
    /// "of their choice" sacrifice and discard picks. When null, the pick falls
    /// back deterministically to the first matching card in zone order
    /// (matches <see cref="SheoldredsEdictFactory"/> / <see cref="MindRotFactory"/>).</param>
    /// <param name="eventBus">Optional event bus. When supplied, each affected
    /// opponent's forced sacrifice publishes a
    /// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) so aristocrat
    /// payoffs fire on the Liliana's Triumph path.</param>
    public static SpellDefinition BuildDefinition(
        Player caster,
        IReadOnlyList<Player> allPlayers,
        IPlayerAgent? agent,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(allPlayers);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: p => new IEffect[]
            {
                new Effect(
                    $"{CardName}: each opponent sacrifices a creature; if you control a Liliana planeswalker, each also discards a card",
                    async rc =>
                    {
                        // Prefer the resolution-time player list when the runtime
                        // supplies it; otherwise use the cast-time list.
                        var players = p.AllPlayers is { Count: > 0 } fresh ? fresh : allPlayers;
                        if (players == null) return;

                        // CR 102.1, 800.4a — the caster's opponents still in the game.
                        var opponents = players.Where(pl => pl is { HasLost: false } && !ReferenceEquals(pl, caster)).ToList();
                        var asked = agent is null ? null : Majik.Core.Decisions.AgentDecisions.Of(agent);

                        // --- Sacrifice half: each opponent sacrifices a creature
                        // of their choice (CR 701.16). CR 101.4 — they choose in
                        // APNAP order, then the creatures are sacrificed together.
                        // CR 701.21a — every creature they control, whoever owns
                        // it; with none, that opponent sacrifices nothing. With a
                        // bus, each sacrifice publishes a PermanentSacrificedEvent
                        // crediting the affected opponent (CR 701.16a). ---
                        await EachPlayer.SacrificeAsync(
                            rc, opponents, SacrificeChoice.IsCreature, "Choose a creature to sacrifice", eventBus, asked)
                            .ConfigureAwait(false);

                        // --- Discard rider: "If you control a Liliana
                        // planeswalker, each opponent also discards a card."
                        // CR 608.2 — checked as the spell resolves. ---
                        var controlsLiliana = caster.Zones.Battlefield.GetCards()
                            .Any(c => c.HasType(CardType.Planeswalker)
                                      && c.HasSubtype(CardSubtype.Liliana));
                        if (!controlsLiliana) return;

                        // CR 701.8a — the discarding player chooses; CR 101.4 —
                        // in APNAP order, then the cards are discarded together.
                        // CR 701.8b — an empty hand discards nothing.
                        var discards = await EachPlayer.ChooseAsync<ICard?>(
                            rc, opponents, (pl, _) => EachPlayer.DiscardDecision(rc, pl), asked).ConfigureAwait(false);
                        foreach (var (pl, discardPick) in discards)
                        {
                            if (discardPick is null || discardPick.Zone != ZoneType.Hand) continue;
                            pl.Zones.Hand.RemoveCard(discardPick);
                            pl.Zones.Graveyard.AddCard(discardPick);
                            discardPick.SetZone(ZoneType.Graveyard);
                        }
                    }),
            });
    }
}
