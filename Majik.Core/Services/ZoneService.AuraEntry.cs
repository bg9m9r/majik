using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>Rule 303.4f/i. An instruction can specify even an undefined host, or narrow the choice.</summary>
public abstract record AuraEntry
{
    public sealed record Attached(HeldTarget? Host) : AuraEntry;
    public sealed record Restricted(TargetSpec To) : AuraEntry;
    public static Attached AttachedTo(object? host) => new(host is null ? null : HeldTarget.Take(host));
}

public partial class ZoneService
{
    private readonly record struct PreparedMove(PendingMove Move, HeldTarget? Host);

    private static void ReleaseReplacedEntry(ZoneMoveIntent original, ZoneMoveIntent? result)
    {
        if (original.ToZone == ZoneType.Battlefield && result?.ToZone != ZoneType.Battlefield
            && original.Card is Permanent permanent)
            CopyGifts.AbandonEntry(permanent);
    }

    private PreparedMove? Prepare(PendingMove move)
    {
        if (move.Intent.ToZone != ZoneType.Battlefield || move.From == ZoneType.Battlefield
            || move.Card is not Permanent aura || aura.IsFaceDown) return new(move, null);

        // Rules 614.12, 616.1 and 707.5. The winning copy determines the entering face.
        var winner = aura.ActiveEffects is { } effects ? CopyGifts.Latest(effects, aura, asEntering: true) : null;
        var copy = (winner?.Def.Parts[0] as LayerPart.Copy)?.Spec;
        if (!(copy?.Values.Subtypes.Contains(CardSubtype.Aura) ?? CurrentTypes.HasSubtype(aura, CardSubtype.Aura)))
            return new(move, null);

        var you = move.Intent.Controller ?? aura.Owner;
        var spec = AuraEnchant.Reading(aura, copy);
        var creature = copy?.Values.Types.Contains(CardType.Creature) ?? CurrentTypes.HasType(aura, CardType.Creature);
        if (you is not null && spec is not null && !creature)
        {
            var source = new ProtectionQuality.Entering(aura, you, copy);
            bool Legal(object host) => AuraEnchant.Allows(aura, spec, host, you, source, entering: true);
            var instruction = move.Intent.AuraEntry;
            if (move.From == ZoneType.Stack && CurrentTypes.HasSubtype(aura, CardSubtype.Aura))
                instruction = AuraEntry.AttachedTo(aura.Enchanted); // Rule 608.3c, including a target that is gone.

            if (instruction is AuraEntry.Attached specified)
            {
                if (specified.Host?.Current is { } host && Legal(host)) return new(move, specified.Host);
            }
            else
            {
                var seats = you.Game?.Players ?? [you];
                var category = TargetCandidateService.Classify(spec.Description);
                IEnumerable<object> candidates = category switch
                {
                    TargetCategory.Player or TargetCategory.Opponent => seats,
                    TargetCategory.GraveyardCard => seats.SelectMany(p => p.Zones.Graveyard.CardsView),
                    _ => seats.SelectMany(p => p.Zones.Battlefield.CardsView),
                };
                var legal = candidates.Where(Legal).Where(host => instruction is not AuraEntry.Restricted limit
                    || TargetCandidateService.MatchesPhrase(host, limit.To.Description, you)).ToArray();
                if (legal.Length != 0)
                {
                    var host = category is TargetCategory.Player or TargetCategory.Opponent
                        ? (object)ChooseHost(move.Decisions, aura, you, legal.Cast<Player>().ToArray(), DecisionReason.Player)
                        : ChooseHost(move.Decisions, aura, you, legal.Cast<ICard>().ToArray(), DecisionReason.FromPile);
                    return new(move, HeldTarget.Take(host));
                }
            }
        }

        // Rules 303.4g/i. Keep the old object, or abandon a proposed token entirely.
        CopyGifts.AbandonEntry(aura);
        if (move.From != ZoneType.Stack) return null;
        var grave = BuildIntent(aura, move.From, ZoneType.Graveyard, controller: null);
        var redirect = _replacements is null ? grave : _replacements.Apply(grave);
        return redirect is null ? null : new(move with { Intent = redirect }, null);
    }

    /// <summary>Rules 701.12a/d/e and 702.65. Both cards must be exchangeable,
    /// including the incoming Aura enchanting the object named by the exchange.</summary>
    public void SwapAura(Permanent outgoing, Permanent incoming, Player you)
    {
        if (outgoing.Zone != ZoneType.Battlefield || outgoing.Controller != you || outgoing.Owner != you
            || incoming.Zone != ZoneType.Hand || incoming.Owner != you || outgoing.IsToken
            || !CurrentTypes.HasSubtype(outgoing, CardSubtype.Aura) || !CurrentTypes.HasSubtype(incoming, CardSubtype.Aura)) return;
        using var together = Simultaneously();
        _simultaneous!.RequireExchange(outgoing, incoming);
        MoveCard(incoming, ZoneType.Hand, ZoneType.Battlefield, you, auraEntry: AuraEntry.AttachedTo(outgoing.Enchanted));
        MoveCardTo(outgoing, ZoneType.Hand);
    }

    private T ChooseHost<T>(IDecisions? decisions, Permanent aura, Player you, T[] hosts, DecisionReason reason) where T : class
    {
        var chosen = hosts[0];
        if (hosts.Length > 1)
        {
            var question = new ChooseOne<T>(you,
                new DecisionContext(reason, $"Choose what {aura.Name} will enchant") { Chooser = you, SourceName = aura.Name },
                hosts);
            _replacements?.AskNow?.Invoke(async ct =>
            {
                chosen = await (decisions ?? PlayerDecisions.Of(you)).Ask(question, ct).ConfigureAwait(false) ?? hosts[0];
                return true;
            });
        }
        return chosen;
    }
}
