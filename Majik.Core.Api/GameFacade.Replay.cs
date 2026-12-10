using Majik.Core.Abilities;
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
    private IReadOnlyList<ReplayOperand> BindOperands(GameCommand command, RemoteAgent agent, IReadOnlyList<object>? selected)
    {
        var bindings = new List<ReplayOperand>();
        RewriteOperands(command, (id, field, index) =>
        {
            // Target and choice answers already carry the exact objects the prompt judge accepted.
            var source = selected is null ? agent.ReplayCard(id) : selected.ElementAtOrDefault(index) as ICard;
            if (source is Card card && _game.ReplayInstances.For(card) is { } key)
            {
                int? abilityIndex = command switch
                {
                    ActivateAbilityCommand a => AbilityIds(card, command).IndexOf(a.AbilityId),
                    ActivateLoyaltyAbilityCommand a => AbilityIds(card, command).IndexOf(a.LoyaltyAbilityId),
                    _ => null,
                };
                bindings.Add(new(field, index, key, card.Ref.Incarnation, abilityIndex));
            }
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
            ChooseManaCommand { Plan.Assignments: { } assignments } c => c with { Plan = c.Plan with
                { Assignments = assignments.Select((a,i) => a with { Unit = map(a.Unit, "Plan.Assignments", i) }).ToArray() } },
            _ => command,
        };
    }

    private IEnumerable<(Guid Id, ReplayTriggerEntry Entry)> ReplayTriggerOptions(RemoteAgent agent)
    {
        var occurrences = new Dictionary<ITriggeredAbility, int>(ReferenceEqualityComparer.Instance);
        foreach (var (id, trigger) in agent.ReplayTriggerOptions())
        {
            if (trigger is TriggeredAbility { Source: Card card, ReplayTriggerSlot: int slot }
                && _game.ReplayInstances.For(card) is { } source)
            {
                var occurrence = occurrences.GetValueOrDefault(trigger);
                occurrences[trigger] = occurrence + 1;
                yield return (id, new ReplayTriggerEntry(source, card.Ref.Incarnation, slot, occurrence));
            }
            else yield return (id, new ReplayTriggerEntry(null, null, null, 0, id));
        }
    }

    // CR 603.3b — translate the saved permutation into a bijection over the rebuilt prompt.
    private OrderTriggersCommand RebindTriggerOrder(LoggedCommand action, OrderTriggersCommand order,
        PromptDto prompt, RemoteAgent agent)
    {
        var offered = (prompt.TriggerOptions ?? []).Select(option => option.TriggerId).ToHashSet();
        var savedIds = order.StackObjectIdsInOrder;
        var bindings = action.TriggerEntries;
        var rebuilt = bindings is null ? null : ReplayTriggerOptions(agent)
            .GroupBy(option => option.Entry).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Id);
        var seenSaved = new HashSet<Guid>();
        var rebound = new Guid[savedIds.Count];
        for (var i = 0; i < savedIds.Count; i++)
        {
            var savedId = savedIds[i];
            var id = savedId;
            if ((bindings is not null && (i >= bindings.Count || bindings[i] is not { } binding
                    || !rebuilt!.TryGetValue(binding, out id))) || !seenSaved.Add(savedId) || !offered.Remove(id))
            {
                throw new InvalidOperationException(
                    $"Cannot match {nameof(order.StackObjectIdsInOrder)}[{i}] ({savedId}) to a unique rebuilt trigger entry.");
            }
            rebound[i] = id;
        }

        if (offered.Count != 0 || (bindings is not null && bindings.Count != savedIds.Count))
            throw new InvalidOperationException($"{nameof(order.StackObjectIdsInOrder)} does not match the rebuilt prompt size.");
        return order with { PlayerId = prompt.PlayerId, StackObjectIdsInOrder = rebound };
    }

    private GameCommand RebindForReplay(LoggedCommand action, PromptDto prompt,
        IReadOnlyDictionary<Guid, Player> seats, IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, ReplayInstanceKey>? keys, Dictionary<Guid, Guid> legacyBindings)
    {
        var seat = _seatsById[prompt.PlayerId];
        if (seats.TryGetValue(action.Command.PlayerId, out var expected) && expected != seat.Player)
            throw new InvalidOperationException("The next prompt belongs to another seat.");
        if (action.Command is OrderTriggersCommand order)
            return RebindTriggerOrder(action, order, prompt, seat.Remote);

        Guid? abilityId = null;
        Guid? relatedCard = null;
        Guid Bind(Guid original, string field, int position)
        {
            if (seats.TryGetValue(original, out var player)) return player.Id;
            var binding = keys is null ? null : action.Operands?.SingleOrDefault(b => b.Field == field && b.Position == position);
            // The damage judge ignores extraneous rows. Preserve its answer even if an unused ID
            // also occurs in the host's physical-ID map.
            if (keys is not null && binding is null && action.Command is ChooseDamageDivisionCommand) return original;
            var key = binding?.Key ?? keys?.GetValueOrDefault(original);
            var name = names.GetValueOrDefault(original);
            if (key is null && name is null) return original; // seat, stack entry, or ID-identical replay
            var offered = Offered(field)?.ToHashSet();
            List<Card> candidates;
            if (binding is not null)
                candidates = _game.ReplayInstances.Resolve(_game, binding.Key, binding.ZoneChangeCount)
                    .Where(c => offered is null || offered.Contains(StateSnapshotter.IdFor(c, seat.Player))).ToList();
            else
            {
                if (keys is not null) throw new InvalidOperationException($"Missing accepted binding for {field}[{position}].");
                IEnumerable<Card> choices = offered is null
                    ? Seats.SelectMany(p => Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None)
                        .SelectMany(z => p.Zones.GetZone(z).GetCards())).OfType<Card>()
                    : offered.Select(seat.Remote.ReplayCard).OfType<Card>();
                candidates = choices.Distinct().ToList();
                if (legacyBindings.TryGetValue(original, out var prior))
                    candidates = candidates.Where(c => c.InstanceId == prior).ToList();
                else if (candidates.FirstOrDefault(c => c.InstanceId == original) is { } exact)
                    candidates = [exact];
                else
                    candidates = candidates.Where(c => Named(c, name!)).ToList();
            }
            if (candidates.Count != 1)
                throw new InvalidOperationException($"{field}[{position}] ({name ?? key?.ToString()}) has {candidates.Count} legal matches.");
            var match = candidates[0];
            if (keys is null) legacyBindings[original] = match.InstanceId;
            if (binding?.AbilityIndex is int slot)
            {
                var abilities = AbilityIds(match, action.Command);
                if (slot < 0 || slot >= abilities.Count)
                    throw new InvalidOperationException($"Ability index {slot} is missing from {field}[{position}].");
                abilityId = abilities[slot];
            }
            var id = StateSnapshotter.IdFor(match, seat.Player);
            if (field is "CardInstanceId" or "AttackerInstanceId" or "BlockerInstanceId") relatedCard = id;
            return id;
        }

        IEnumerable<Guid>? Offered(string field) => field switch
        {
            "LandInstanceId" => prompt.LegalActions?.PlayableLandIds,
            "CardInstanceId" => prompt.LegalActions?.CastableCardIds,
            "CastOptionId" when action.Command is CastSpellCommand cast && CardOption(cast.CastOptionId) is { } originalOption =>
                prompt.LegalActions?.CastOptions?.Where(o => o.CardInstanceId == relatedCard)
                    .Select(o => CardOption(o.Id)).Where(o => o?.Prefix == originalOption.Prefix).Select(o => o!.Value.Id),
            "TargetInstanceIds" when action.Command is ChooseTargetsCommand => (prompt.Candidates ?? []).Select(c => c.InstanceId),
            "SelectedInstanceIds" => prompt.Candidates?.Select(c => c.InstanceId),
            "PermanentInstanceId" when action.Command is UnlockDoorCommand =>
                prompt.LegalActions?.UnlockDoorOptions?.Select(o => o.PermanentInstanceId),
            "PermanentInstanceId" => prompt.LegalActions?.ActivatableAbilities.Select(a => a.PermanentInstanceId),
            "SourceInstanceIds" => prompt.ManaPayment?.PayableSources?.Select(s => s.PermanentId),
            "Plan.Activations" => prompt.ManaPayment?.Abilities?.Select(a => a.PermanentId),
            "SelectedInstanceId" => prompt.LibraryView?.Select(c => c.InstanceId),
            "InstanceId" => prompt.RevealView?.EligibleInstanceIds,
            "AttackerInstanceId" when action.Command is DeclareBlockersCommand =>
                prompt.BlockOptions?.FirstOrDefault(b => b.BlockerId == relatedCard)?.AttackerIds ?? prompt.AttackerIds,
            "AttackerInstanceId" => prompt.EligibleAttackerIds,
            "DefenderId" => prompt.AttackOptions?.FirstOrDefault(a => a.AttackerId == relatedCard)?.DefenderIds,
            "BlockerInstanceId" => prompt.EligibleBlockerIds,
            "ToBottomInstanceIds" => prompt.ScryView?.Select(c => c.InstanceId),
            "ToGraveyardInstanceIds" => prompt.SurveilView?.Select(c => c.InstanceId),
            "TopOrderInstanceIds" => (prompt.ScryView ?? prompt.SurveilView)?.Select(c => c.InstanceId),
            "Allocations" => prompt.DamageDivisionView?.Targets.Select(t => t.TargetId),
            "CardInstanceIds" when action.Command is ChooseCardsToBottomCommand => seat.Player.Zones.Hand.GetCards().Select(c => c.InstanceId),
            _ => null,
        };

        var rebound = RewriteOperands(action.Command with { PlayerId = prompt.PlayerId }, Bind);
        rebound = rebound switch
        {
            ActivateAbilityCommand a when abilityId is Guid id => a with { AbilityId = id },
            ActivateLoyaltyAbilityCommand a when abilityId is Guid id => a with { LoyaltyAbilityId = id },
            _ => rebound,
        };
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

    // The source's abilities keep their printed/granted order across a rebuild. Submit validates
    // the recovered ability against the current offer, including timing and cost (CR 602.2, 606.3).
    private static List<Guid> AbilityIds(ICard source, GameCommand command) => command is ActivateLoyaltyAbilityCommand
        ? source.Abilities.OfType<LoyaltyAbility>().Select(a => a.Id).ToList()
        : source.Abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).Select(a => a.Id).ToList();

    private static bool Named(Card card, string saved)
    {
        string canonical = CardNameAliases.Resolve(saved);
        bool Matches(string? name) => name is not null && CardNameAliases.Resolve(name) == canonical;
        return Matches(card.Name) || Matches(card.MdfcState?.FrontFaceName) || Matches(card.MdfcState?.BackFaceName)
            || card.PrintedDefinition?.Faces.Any(f => Matches(f.Printed.Name)) == true;
    }

    private static (string Prefix, Guid Id)? CardOption(string? option)
    {
        foreach (var prefix in new[] { CastOptions.PitchIdPrefix, CastOptions.EvokeIdPrefix })
            if (option?.StartsWith(prefix, StringComparison.Ordinal) == true && Guid.TryParse(option[prefix.Length..], out var card))
                return (prefix, card);
        return null;
    }

    // The trusted log and the reader walk exactly the same field paths, including repeated operands.
    private static GameCommand RewriteOperands(GameCommand command, Func<Guid, string, int, Guid> map)
    {
        Guid One(Guid id, string field) => map(id, field, 0);
        Guid? Optional(Guid? id, string field) => id is { } value ? One(value, field) : null;
        Guid[] Many(IReadOnlyList<Guid> ids, string field) => ids.Select((id, i) => map(id, field, i)).ToArray();
        string? Option(string? id) => CardOption(id) is { } option ? option.Prefix + One(option.Id, "CastOptionId") : id;
        return command switch
        {
            UnlockDoorCommand c => c with { PermanentInstanceId = One(c.PermanentInstanceId, nameof(c.PermanentInstanceId)) },
            PlayLandCommand c => c with { LandInstanceId = One(c.LandInstanceId, nameof(c.LandInstanceId)) },
            CastSpellCommand c => c with { CardInstanceId = One(c.CardInstanceId, nameof(c.CardInstanceId)),
                TargetInstanceIds = Many(c.TargetInstanceIds, nameof(c.TargetInstanceIds)), CastOptionId = Option(c.CastOptionId) },
            ChooseTargetsCommand c => c with { TargetInstanceIds = Many(c.TargetInstanceIds, nameof(c.TargetInstanceIds)) },
            ChooseManaCommand c => c with { SourceInstanceIds = c.Plan is null ? Many(c.SourceInstanceIds, nameof(c.SourceInstanceIds)) : [],
                Plan = c.Plan is { } p ? p with { Activations = (p.Activations ?? []).Select((a, i) =>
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
            ChoiceCommand c when !c.Kind.Equals("YesNo", StringComparison.OrdinalIgnoreCase) =>
                c with { SelectedInstanceIds = Many(c.SelectedInstanceIds, nameof(c.SelectedInstanceIds)) },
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
