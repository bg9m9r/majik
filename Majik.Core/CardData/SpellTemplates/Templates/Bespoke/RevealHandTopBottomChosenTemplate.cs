using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// Psychotic Episode pattern: "Target player reveals their hand and the top
/// card of their library. You choose a card revealed this way. That player puts
/// the chosen card on the bottom of their library."
///
/// Distinct from the Duress family (<see cref="RevealHandThenDiscardTemplate"/>)
/// in three ways the deferral
/// <c>reveal-hand-opponent-bottoms-chosen-card</c> called out:
/// <list type="bullet">
///   <item>the reveal pile includes the TOP CARD OF THE LIBRARY, not just the
///   hand;</item>
///   <item>the CHOOSER is the spell's controller (the target player's
///   OPPONENT, CR 608.2g), resolved here through the controller's agent
///   (the resolution's decisions for <see cref="SpellBindContext.Caster"/>),
///   not the target player's;</item>
///   <item>the chosen card moves to the BOTTOM OF THE LIBRARY (CR 701.21),
///   not the graveyard.</item>
/// </list>
///
/// <see cref="ResolveAsync"/> is the one resolution body: a card's own
/// definition of this text calls it too.
/// </summary>
public sealed class RevealHandTopBottomChosenTemplate : ISpellTemplate
{
    // The normalized oracle text keeps a trailing " Madness {1}{B}" keyword
    // line (the parenthesized reminder is stripped, the keyword is not), so the
    // pattern is NOT anchored at end-of-string.
    private static readonly Regex Pattern = new(
        @"^target\s+player\s+reveals\s+their\s+hand\s+and\s+the\s+top\s+card\s+of\s+their\s+library\.\s*you\s+choose\s+(?:a|an)\s+card\s+revealed\s+this\s+way\.\s*that\s+player\s+puts\s+the\s+chosen\s+card\s+on\s+the\s+bottom\s+of\s+their\s+library\.",
        RegexOptions.IgnoreCase);

    public int Priority => 95;
    public string Name => "RevealHandTopBottomChosen";
    public BotIntent Intent => BotIntent.Discard | BotIntent.HandHate;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success ? new Dictionary<string, string>() : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var resolver = ctx.Resolver;
        var caster = ctx.Caster;
        var eventBus = ctx.EventBus;
        return new SpellDefinition(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Player()) },
            EffectFactory: p =>
            {
                var target = resolver(p.Targets[0][0]);
                // CR 608.2g — "you" = the spell's CONTROLLER (the resolving
                // context's controller), asked through its seat (#3795).
                return new IEffect[] { new Effect("reveal-hand-top-bottom-chosen",
                    ctx => ResolveAsync(target, ctx, ctx.Controller ?? caster, eventBus, ctx.SourceCard?.Name ?? Name)) };
            });
    }

    /// <summary>
    /// The resolution: the target player reveals their hand and the top card of
    /// their library, <paramref name="chooser"/> (the spell's controller, CR
    /// 608.2g; <see cref="ResolutionContext.Controller"/> when null) chooses one
    /// of them, and it goes to the bottom of its owner's library.
    /// <paramref name="sourceName"/> names the source in the reveal and the prompt.
    /// </summary>
    internal static async ValueTask ResolveAsync(
        object? target, ResolutionContext ctx, Player? chooser, IEventBus? eventBus, string sourceName)
    {
        // CR 608.2b — a single illegal target → the spell does nothing.
        if (target is not Player victim) return;

        // CR 701.16 — "Target player reveals their hand and the top card of
        // their library." Reveal the whole hand…
        using var revealedHand = RevealHelper.RevealHand(eventBus, victim, sourceName);

        // …and the top card of the library (library index 0 is the top).
        var top = victim.Zones.Library.GetCards().FirstOrDefault();
        using var showing = HiddenZoneReveals.Show(top is null ? [] : [top], ZoneType.Library);
        if (top is not null)
        {
            eventBus?.Publish(new CardRevealedEvent(top, victim, ZoneType.Library, sourceName));
        }

        // CR 700.2 — "You choose a card revealed this way." The candidate pile
        // is the hand ∪ {top of library}; any card qualifies (no filter).
        var candidates = victim.Zones.Hand.GetCards().ToList();
        if (top is not null) candidates.Add(top);
        if (candidates.Count == 0) return;

        // CR 608.2g — "you" = the spell's CONTROLLER (the target player's
        // opponent): the controller's seat is shown every revealed card and
        // chooses one (the shared hand choice; a pick outside them takes the
        // first, hand order then the library top).
        var pick = await RevealAndChoose.ChooseAmongRevealedAsync(ctx, chooser ?? ctx.Controller, candidates, candidates,
            optional: false, $"{sourceName}: choose a revealed card to put on the bottom of its owner's library").ConfigureAwait(false);
        if (pick is null) return;

        // CR 701.21 — "That player puts the chosen card on the bottom of their
        // library." Pull it from wherever it was revealed (hand or library
        // top) and append to the library (AddCard appends = bottom).
        if (pick.Zone == ZoneType.Hand)
        {
            victim.Zones.Hand.RemoveCard(pick);
        }
        else
        {
            victim.Zones.Library.RemoveCard(pick);
        }
        victim.Zones.Library.AddCard(pick);
    }
}
