using System.Linq;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Blasphemous Edict (Modern Horizons 3, {3}{B}{B}).
///
/// Sorcery. Oracle text (verified against Scryfall):
///   "You may pay {B} rather than pay this spell's mana cost if there are
///    thirteen or more creatures on the battlefield.
///    Each player sacrifices thirteen creatures of their choice."
///
/// ## Why it gets its own factory
/// Blasphemous Edict combines two already-supported shapes:
/// - <b>Each-player forced sacrifice</b>: the symmetric edict body of
///   <see cref="SmallpoxFactory"/> / <see cref="SheoldredsEdictFactory"/>,
///   scaled from "a creature" to thirteen creatures per player. For every
///   player, in order (CR 608.2), that player sacrifices up to thirteen
///   creatures OF THEIR CHOICE (CR 701.16) — the affected player's agent
///   drives each pick (<see cref="BotIntent.Sacrifice"/>) with a deterministic
///   first-creature fallback. A player with fewer than thirteen creatures
///   sacrifices all of them (CR 608.2 — do as much as possible).
/// - <b>Conditional fixed-mana alternative cost (CR 118.9)</b>: pay {B} rather
///   than the printed {3}{B}{B} if there are thirteen or more creatures on the
///   battlefield, via <see cref="PayManaIfThirteenCreaturesAlternativeCost"/>
///   (the head-count analogue of <see cref="SpectacleAlternativeCost"/>). The
///   alt-cost's <c>CanCastFor</c> counts creatures across every battlefield
///   (CR 109.4) reading the live player set off
///   <see cref="GamePlayersRegistry"/>.
///
/// All primitives already ship — no new engine mechanic is required:
/// <see cref="Fx.Sacrifice"/> (CR 701.16) and the fixed-mana alt-cost plumbing
/// (<see cref="SpectacleAlternativeCost"/>) both pre-exist.
///
/// ## Rules citations
/// - CR 118.9 — alternative cost ("pay {B} rather than ... mana cost").
/// - CR 109.4 — "thirteen or more creatures on the battlefield" counts every
///   player's creatures (no controller qualifier).
/// - CR 701.16 — "sacrifices ... creatures of their choice."
/// - CR 608.2 — sequential each-player resolution; do as much as possible when
///   a player controls fewer than thirteen creatures.
/// - CR 109.5 / 800.4 — "each player" includes the spell's controller.
///
/// ## Deferred (v1 gaps)
/// - <b>Forced-sacrifice prompt UI</b>: each affected player's agent receives
///   the full eligible creature list; surfacing the choice to the portal
///   decision panel is deferred — same queue as <see cref="SmallpoxFactory"/> /
///   <see cref="SheoldredsEdictFactory"/>.
/// </summary>
[CardName("Blasphemous Edict")]
public static class BlasphemousEdictFactory
{
    public const string CardName = "Blasphemous Edict";
    public const string Slug = "blasphemous-edict";
    public const string PrintedManaCost = "{3}{B}{B}";

    /// <summary>CR 701.16 — each player sacrifices up to this many creatures.</summary>
    public const int SacrificeCount = 13;

    /// <summary>CR 118.9 — the alternative mana cost ({B}).</summary>
    public static ManaCost AlternativeManaCost => ManaCost.Parse("B");

    /// <summary>Build the card shape from the embedded JSON definition
    /// (Sorcery, {3}{B}{B}). This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.</summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var def = CardDefinitionLoader.FromEmbeddedResource(Slug);
        return (Sorcery)CardDefinitionFactory.Build(def, owner);
    }

    /// <summary>
    /// Build the "pay {B} rather than pay this spell's mana cost if there are
    /// thirteen or more creatures on the battlefield" alternative cost
    /// (CR 118.9). Callers supply it to the spell-cast flow; the alt-cost's
    /// <c>CanCastFor</c> gates on the global creature count.
    /// </summary>
    /// <param name="players">Optional explicit player list whose battlefields
    /// are counted (unit tests). Null reads the live player set off
    /// <see cref="GamePlayersRegistry"/> (production path).</param>
    public static PayManaIfThirteenCreaturesAlternativeCost BuildAlternativeCost(
        IReadOnlyList<Player>? players = null)
        => new(AlternativeManaCost, SacrificeCount, players);

    /// <summary>
    /// The live cast path's definition (<see cref="Majik.Core.CardData.NamedSpellDefinitions"/>):
    /// the game's own subsystems and players from the cast context.
    /// </summary>
    public static SpellDefinition Definition(Majik.Core.CardData.SpellTemplates.SpellBindContext ctx) =>
        BuildSpellDefinition();

    /// <summary>
    /// Build the <see cref="SpellDefinition"/> used when Blasphemous Edict
    /// resolves. No modes, no X, no target requests (CR 115.1a — "each player"
    /// is not a chosen target). The resolve body iterates every player from the
    /// LIVE resolution context (<c>ctx.Game.AllPlayers</c>) and, for each, makes
    /// that player sacrifice up to <see cref="SacrificeCount"/> creatures of
    /// their choice (CR 701.16). With no live game context the body no-ops
    /// (shape-only paths). Each affected player's "of their choice" picks read
    /// THAT player's agent from <see cref="AgentRegistry"/> at resolution (the
    /// optional <paramref name="agentSelector"/> overrides it for tests).
    /// </summary>
    public static SpellDefinition BuildSpellDefinition(
        Func<Player, IPlayerAgent?>? agentSelector = null)
    {
        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: _ => new IEffect[]
            {
                Fx.Inline(
                    $"{CardName}: each player sacrifices {SacrificeCount} creatures of their choice",
                    async ctx =>
                    {
                        await ResolveAsync(ctx, agentSelector).ConfigureAwait(false);
                    }),
            });
    }

    // -----------------------------------------------------------------------
    // Resolution body — CR 608.2 / CR 701.16. For each player, in order, that
    // player sacrifices up to SacrificeCount creatures of their choice.
    // -----------------------------------------------------------------------
    private static async ValueTask ResolveAsync(
        ResolutionContext rc,
        Func<Player, IPlayerAgent?>? agentSelector)
    {
        if (rc.Game is null) return; // shape path — no live game.

        // CR 101.4 — each player chooses in APNAP order, then every chosen
        // creature is sacrificed together. CR 608.2 — a player with thirteen
        // creatures or fewer has nothing to choose: all of them go.
        var all = new Dictionary<Player, IReadOnlyList<ICard>>(ReferenceEqualityComparer.Instance);
        foreach (var player in EachPlayer.Of(rc))
        {
            // CR 701.21a — every creature the player controls, whoever owns it.
            all[player] = SacrificeChoice.Eligible(player, SacrificeChoice.IsCreature).Cast<ICard>().ToList();
        }

        var chosen = await EachPlayer.ChooseAsync<IReadOnlyList<ICard>>(
            rc,
            all.Keys,
            (player, _) => all[player].Count > SacrificeCount
                ? new ChooseSome<ICard>(
                    player,
                    new DecisionContext(DecisionReason.Sacrifice, $"Choose {SacrificeCount} creatures to sacrifice")
                    {
                        View = rc.Game.AsSeenBy(player),
                        Intent = BotIntent.Sacrifice,
                    },
                    all[player],
                    SacrificeCount,
                    SacrificeCount)
                : null,
            agentSelector is null ? null : new Majik.Core.Decisions.AgentDecisions(agentSelector, rc.Decisions)).ConfigureAwait(false);

        var leaving = new List<ICard>();
        foreach (var player in EachPlayer.Of(rc))
        {
            var theirs = chosen.Where(c => ReferenceEquals(c.Player, player)).Select(c => c.Answer).FirstOrDefault()
                ?? all[player];
            foreach (var creature in theirs)
            {
                // CR 701.16 — sacrifice bypasses Indestructible / regeneration.
                if (creature.Zone == ZoneType.Battlefield) leaving.Add(creature);
            }
        }
        await Fx.SacrificeAsync(leaving, rc).ConfigureAwait(false);
    }
}
