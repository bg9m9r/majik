using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Game.Offering;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api;

public sealed partial class GameFacade
{
    private IReadOnlyList<ReplayOperand> BindOperands(GameCommand command, RemoteAgent agent)
    {
        var bindings = new List<ReplayOperand>();
        RewriteOperands(command, (id, field, index) =>
        {
            if (agent.ReplayCard(id) is Card card && _game.ReplayInstances.For(card) is { } key)
                bindings.Add(new(field, index, key, card.Ref.Incarnation));
            return id;
        });
        return bindings;
    }

    private sealed record ReferenceOption(string Wire, string Kind, Card? Source);

    private static IEnumerable<ReferenceOption> ReferenceOptions(string field, RemoteAgent agent)
    {
        var p = agent.PendingPayload;
        Card? Source(Guid? id) => id is { } value ? agent.ReplayCard(value) as Card : null;
        return field switch
        {
            "AbilityId" => (p?.LegalActions?.ActivatableAbilities ?? []).Select(a =>
                new ReferenceOption(a.AbilityId.ToString(), a.Kind, Source(a.PermanentInstanceId))),
            "TargetInstanceIds" or "SelectedInstanceIds" => (p?.StackCandidates ?? []).Select(s =>
                new ReferenceOption(s.Id.ToString(), $"{s.Kind}/{s.CardName}", Source(s.Card?.InstanceId))),
            "StackObjectIdsInOrder" => (p?.TriggerOptions ?? []).Select(t =>
                new ReferenceOption(t.TriggerId.ToString(), t.Text, Source(t.SourceInstanceId))),
            "Plan.Assignments" => (p?.ManaPayment?.Units ?? []).Select(u =>
                new ReferenceOption(u.Key, $"{u.Mana}/{u.Floating}/{u.Restriction}/{u.Rider}", Source(u.SourceId))),
            _ => [],
        };
    }

    private IReadOnlyList<ReplayReference>? BindReferences(GameCommand command, RemoteAgent agent)
    {
        List<ReplayReference>? bindings = null;
        string Capture(string wire, string field, int position)
        {
            var choices = ReferenceOptions(field, agent).ToList();
            if (choices.SingleOrDefault(o => o.Wire == wire) is { } option)
            {
                var equal = choices.Where(o => o.Kind == option.Kind && o.Source == option.Source);
                (bindings ??= []).Add(new(field, position, option.Kind, option.Source is null ? null : _game.ReplayInstances.For(option.Source),
                    option.Source?.Ref.Incarnation, equal.TakeWhile(o => o.Wire != wire).Count()));
            }
            return wire;
        }
        RewriteReferences(command, Capture);
        return bindings;
    }

    private static GameCommand RewriteReferences(GameCommand command, Func<string, string, int, string> map)
    {
        Guid Id(Guid id, string field, int index = 0) => Guid.Parse(map(id.ToString(), field, index));
        return command switch
        {
            ActivateAbilityCommand c => c with { AbilityId = Id(c.AbilityId, "AbilityId") },
            ActivateLoyaltyAbilityCommand c => c with { LoyaltyAbilityId = Id(c.LoyaltyAbilityId, "AbilityId") },
            ChooseTargetsCommand c => c with { TargetInstanceIds = c.TargetInstanceIds.Select((id, i) => Id(id, "TargetInstanceIds", i)).ToArray() },
            ChoiceCommand c => c with { SelectedInstanceIds = c.SelectedInstanceIds.Select((id, i) => Id(id, "SelectedInstanceIds", i)).ToArray() },
            OrderTriggersCommand c => c with { StackObjectIdsInOrder = c.StackObjectIdsInOrder.Select((id, i) => Id(id, "StackObjectIdsInOrder", i)).ToArray() },
            ChooseManaCommand { Plan.Assignments: { } assignments } c => c with { Plan = c.Plan with
                { Assignments = assignments.Select((a,i) => a with { Unit = map(a.Unit, "Plan.Assignments", i) }).ToArray() } },
            _ => command,
        };
    }

    private GameCommand RebindForReplay(LoggedCommand action, PromptDto prompt,
        IReadOnlyDictionary<Guid, Player> seats, IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, ReplayInstanceKey>? keys, Dictionary<Guid, Guid> legacyBindings)
    {
        var seat = _seatsById[prompt.PlayerId];
        if (seats.TryGetValue(action.Command.PlayerId, out var expected) && expected != seat.Player)
            throw new InvalidOperationException("The next prompt belongs to another seat.");

        Guid Bind(Guid original, string field, int position)
        {
            if (seats.TryGetValue(original, out var player)) return player.Id;
            var binding = action.Operands?.SingleOrDefault(b => b.Field == field && b.Position == position);
            var key = binding?.Key ?? keys?.GetValueOrDefault(original);
            var name = names.GetValueOrDefault(original);
            if (key is null && name is null) return original; // seat, stack entry, or ID-identical replay
            var offered = Offered(field)?.ToHashSet();
            IEnumerable<Card> choices = offered is null
                ? Seats.SelectMany(p => Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None)
                    .SelectMany(z => p.Zones.GetZone(z).GetCards())).OfType<Card>()
                : offered.Select(seat.Remote.ReplayCard).OfType<Card>();
            var candidates = choices.Distinct().ToList();
            if (key is not null)
                candidates = candidates.Where(c => _game.ReplayInstances.For(c) == key &&
                    (binding is null || c.Ref.Incarnation == binding.ZoneChangeCount)).ToList();
            else
            {
                if (keys is not null) throw new InvalidOperationException($"Missing recovery key for {field}[{position}].");
                var prior = legacyBindings.GetValueOrDefault(original, original);
                var exact = candidates.FirstOrDefault(c => c.InstanceId == prior);
                candidates = exact is null ? candidates.Where(c => Named(c, name!)).ToList() : [exact];
            }
            if (candidates.Count != 1)
                throw new InvalidOperationException($"{field}[{position}] ({name ?? key?.ToString()}) has {candidates.Count} legal matches.");
            var match = candidates[0];
            legacyBindings[original] = match.InstanceId;
            return StateSnapshotter.IdFor(match, seat.Player);
        }

        IEnumerable<Guid>? Offered(string field) => field switch
        {
            "LandInstanceId" => prompt.LegalActions?.PlayableLandIds,
            "CardInstanceId" => prompt.LegalActions?.CastableCardIds,
            "TargetInstanceIds" when action.Command is ChooseTargetsCommand => (prompt.Candidates ?? []).Select(c => c.InstanceId),
            "SelectedInstanceIds" => prompt.Candidates?.Select(c => c.InstanceId),
            "PermanentInstanceId" when action.Command is UnlockDoorCommand =>
                prompt.LegalActions?.UnlockDoorOptions?.Select(o => o.PermanentInstanceId),
            "PermanentInstanceId" => prompt.LegalActions?.ActivatableAbilities.Select(a => a.PermanentInstanceId),
            "SourceInstanceIds" or "Plan.Activations" => prompt.ManaPayment?.PayableSources?.Select(s => s.PermanentId),
            "SelectedInstanceId" => prompt.LibraryView?.Select(c => c.InstanceId),
            "InstanceId" => prompt.RevealView?.EligibleInstanceIds,
            "AttackerInstanceId" => action.Command is DeclareBlockersCommand ? prompt.AttackerIds : prompt.EligibleAttackerIds,
            "BlockerInstanceId" => prompt.EligibleBlockerIds,
            "ToBottomInstanceIds" => prompt.ScryView?.Select(c => c.InstanceId),
            "ToGraveyardInstanceIds" => prompt.SurveilView?.Select(c => c.InstanceId),
            "TopOrderInstanceIds" => (prompt.ScryView ?? prompt.SurveilView)?.Select(c => c.InstanceId),
            "Allocations" => prompt.DamageDivisionView?.Targets.Select(t => t.TargetId),
            "CardInstanceIds" when action.Command is ChooseCardsToBottomCommand => seat.Player.Zones.Hand.GetCards().Select(c => c.InstanceId),
            _ => null,
        };

        var rebound = RewriteOperands(action.Command with { PlayerId = prompt.PlayerId }, Bind);
        if (action.References is { Count: > 0 } references)
            rebound = RewriteReferences(rebound, (id, field, i) =>
            {
                if (references.SingleOrDefault(r => r.Field == field && r.Position == i) is not { } bound) return id;
                var fresh = ReferenceOptions(field, seat.Remote).Where(o => o.Kind == bound.Kind
                    && (o.Source is null ? null : _game.ReplayInstances.For(o.Source)) == bound.Source
                    && o.Source?.Ref.Incarnation == bound.Incarnation).ElementAtOrDefault(bound.Ordinal);
                return fresh?.Wire ?? throw new InvalidOperationException($"{field}[{i}] has no matching {bound.Kind} offer.");
            });
        if (action.OfferedChoice is not { } choice) return rebound;
        string[] offers = rebound switch
        {
            UnlockDoorCommand u => (prompt.LegalActions?.UnlockDoorOptions ?? [])
                .Where(o => choice.Kind == "UnlockDoor" && o.PermanentInstanceId == u.PermanentInstanceId
                    && o.DoorOrdinal == choice.Ordinal && o.ManaCost == choice.Cost).Select(o => o.Id).ToArray(),
            CastSpellCommand c => (prompt.LegalActions?.CastOptions ?? [])
                .Where(o => o.CardInstanceId == c.CardInstanceId && o.Kind == choice.Kind && o.Zone == choice.Zone
                    && o.ManaCost == choice.Cost && (o.FaceSelection is [var ordinal] ? (int?)ordinal : null) == choice.Ordinal)
                .Where(o => c.CastOptionId?.StartsWith(CastOptions.PitchIdPrefix, StringComparison.Ordinal) != true &&
                            c.CastOptionId?.StartsWith(CastOptions.EvokeIdPrefix, StringComparison.Ordinal) != true || o.Id == c.CastOptionId).Select(o => o.Id).ToArray(),
            _ => [],
        };
        if (offers.Length != 1)
            throw new InvalidOperationException($"OfferedChoice {choice.Kind} has {offers.Length} legal matches.");
        return rebound switch
        {
            UnlockDoorCommand u => u with { OptionId = offers[0] },
            CastSpellCommand c => c with { CastOptionId = offers[0] },
            _ => throw new InvalidOperationException("Unknown recovery offer."),
        };
    }

    private static bool Named(Card card, string saved)
    {
        string canonical = CardNameAliases.Resolve(saved);
        bool Matches(string? name) => name is not null && CardNameAliases.Resolve(name) == canonical;
        return Matches(card.Name) || Matches(card.MdfcState?.FrontFaceName) || Matches(card.MdfcState?.BackFaceName)
            || card.PrintedDefinition?.Faces.Any(f => Matches(f.Printed.Name)) == true;
    }

    // The trusted log and the reader walk exactly the same field paths, including repeated operands.
    private static GameCommand RewriteOperands(GameCommand command, Func<Guid, string, int, Guid> map)
    {
        Guid One(Guid id, string field) => map(id, field, 0);
        Guid? Optional(Guid? id, string field) => id is { } value ? One(value, field) : null;
        Guid[] Many(IReadOnlyList<Guid> ids, string field) => ids.Select((id, i) => map(id, field, i)).ToArray();
        string? Option(string? id)
        {
            foreach (var prefix in new[] { CastOptions.PitchIdPrefix, CastOptions.EvokeIdPrefix })
                if (id?.StartsWith(prefix, StringComparison.Ordinal) == true && Guid.TryParse(id[prefix.Length..], out var card))
                    return prefix + One(card, "CastOptionId");
            return id;
        }
        return command switch
        {
            UnlockDoorCommand c => c with { PermanentInstanceId = One(c.PermanentInstanceId, nameof(c.PermanentInstanceId)) },
            PlayLandCommand c => c with { LandInstanceId = One(c.LandInstanceId, nameof(c.LandInstanceId)) },
            CastSpellCommand c => c with { CardInstanceId = One(c.CardInstanceId, nameof(c.CardInstanceId)),
                TargetInstanceIds = Many(c.TargetInstanceIds, nameof(c.TargetInstanceIds)), CastOptionId = Option(c.CastOptionId) },
            ChooseTargetsCommand c => c with { TargetInstanceIds = Many(c.TargetInstanceIds, nameof(c.TargetInstanceIds)) },
            ChooseManaCommand c => c with { SourceInstanceIds = Many(c.SourceInstanceIds, nameof(c.SourceInstanceIds)),
                Plan = c.Plan is { } p ? p with { Activations = p.Activations.Select((a, i) =>
                    a with { PermanentId = map(a.PermanentId, "Plan.Activations", i) }).ToArray() } : null },
            ActivateManaAbilityCommand c => c with { PermanentInstanceId = One(c.PermanentInstanceId, nameof(c.PermanentInstanceId)) },
            ActivateAbilityCommand c => c with { PermanentInstanceId = One(c.PermanentInstanceId, nameof(c.PermanentInstanceId)) },
            ActivateLoyaltyAbilityCommand c => c with { PermanentInstanceId = One(c.PermanentInstanceId, nameof(c.PermanentInstanceId)) },
            ChooseCardsToBottomCommand c => c with { CardInstanceIds = Many(c.CardInstanceIds, nameof(c.CardInstanceIds)) },
            ChooseLibraryPickCommand c => c with { SelectedInstanceId = Optional(c.SelectedInstanceId, nameof(c.SelectedInstanceId)) },
            ChooseSurveilCommand c => c with { ToGraveyardInstanceIds = Many(c.ToGraveyardInstanceIds, nameof(c.ToGraveyardInstanceIds)),
                TopOrderInstanceIds = Many(c.TopOrderInstanceIds, nameof(c.TopOrderInstanceIds)) },
            ChooseScryCommand c => c with { ToBottomInstanceIds = Many(c.ToBottomInstanceIds, nameof(c.ToBottomInstanceIds)),
                TopOrderInstanceIds = Many(c.TopOrderInstanceIds, nameof(c.TopOrderInstanceIds)) },
            ChooseFromRevealedCommand c => c with { InstanceId = Optional(c.InstanceId, nameof(c.InstanceId)) },
            ChoiceCommand c => c with { SelectedInstanceIds = Many(c.SelectedInstanceIds, nameof(c.SelectedInstanceIds)) },
            DeclareAttackersCommand c => c with { Attackers = c.Attackers.Select((a, i) => a with
                { AttackerInstanceId = map(a.AttackerInstanceId, nameof(a.AttackerInstanceId), i),
                  DefenderId = map(a.DefenderId, nameof(a.DefenderId), i) }).ToArray() },
            DeclareBlockersCommand c => c with { Blockers = c.Blockers.Select((b, i) => b with
                { BlockerInstanceId = map(b.BlockerInstanceId, nameof(b.BlockerInstanceId), i),
                  AttackerInstanceId = map(b.AttackerInstanceId, nameof(b.AttackerInstanceId), i) }).ToArray() },
            ChooseDamageDivisionCommand c => c with { Allocations = c.Allocations.Select((a, i) => a with
                { TargetId = map(a.TargetId, nameof(c.Allocations), i) }).ToArray() },
            _ => command,
        };
    }
}
