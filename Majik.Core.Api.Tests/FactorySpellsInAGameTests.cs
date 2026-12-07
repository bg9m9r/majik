using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 608.2 — an instant or sorcery resolves by following its instructions.
/// These spells resolve through their card factory's spell definition (no
/// oracle template binds them), a path that never ran in a real game before
/// issue 3617. Each test builds the cards the production way (deck shells
/// bound by the facade), drives a full game through <see cref="GameFacade"/>,
/// answers every prompt of both seats, and checks what the oracle text says
/// happened.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>What one seat starts with. Real cards are built from the
    /// embedded repository; the rest of the library is filler.</summary>
    private sealed class Seat
    {
        public string[] Hand { get; init; } = [];
        public string[] Battlefield { get; init; } = [];
        public string[] Graveyard { get; init; } = [];
        public string[] Library { get; init; } = [];
        /// <summary>Put on top of the library (first name on top) once the
        /// opening hands are drawn.</summary>
        public string[] LibraryTop { get; init; } = [];
        public string[] Sideboard { get; init; } = [];
        public CardSubtype[] Lands { get; init; } = [];
        public Func<ICard>? Filler { get; init; }
        /// <summary>Creatures this seat attacks with when asked.</summary>
        public string[] Attackers { get; init; } = [];
        /// <summary>When set, attackers attack this planeswalker (by name) instead of the player.</summary>
        public string? AttackPlaneswalker { get; init; }
        /// <summary>Blocks by name: (this seat's blocker, the opponent's attacker).</summary>
        public (string Blocker, string Attacker)[] Blocks { get; init; } = [];
        /// <summary>Cards this seat picks on a library search or a choice.</summary>
        public string[] Picks { get; init; } = [];
        /// <summary>Answer no to the cascade "cast it?" question.</summary>
        public bool DeclineCascade { get; init; }
        /// <summary>Yes/no questions containing any of these are answered no.</summary>
        public string[] No { get; init; } = [];
        /// <summary>Find nothing when this seat searches a library ("may search", CR 701.19a).</summary>
        public bool DeclineSearch { get; init; }
        /// <summary>Answer card choices with no card (a "you may choose" decline).</summary>
        public bool DeclineChoices { get; init; }
        /// <summary>Cards this seat discards at cleanup (CR 514.1); the rest of
        /// the excess is filler first, so the script's own cards stay in hand.</summary>
        public string[] Discard { get; init; } = [];
        /// <summary>Answer the first mana prompt with one source only (an
        /// underpayment: the cast is reversed, CR 732.1).</summary>
        public bool UnderpayFirstMana { get; init; }
        /// <summary>Answer mana prompts with auto-pay (no sources) when it is
        /// available, so only the lands the cost needs are tapped.</summary>
        public bool AutoPay { get; init; }
        /// <summary>Cancel the cast at the first mana prompt (CR 732.1: the
        /// cast is reversed and nothing is paid).</summary>
        public bool CancelFirstMana { get; init; }
        /// <summary>Cancel the cast at the first target prompt (#4416).</summary>
        public bool CancelFirstTargets { get; init; }
        /// <summary>Answer a mana prompt with no source, whatever is untapped:
        /// a cost nothing can pay then fails (CR 601.2h, #4416).</summary>
        public bool AutoPayNothing { get; init; }
        /// <summary>CR 107.4f — answer mana prompts with auto-pay naming these
        /// Phyrexian pips (indexes into the prompt's pips) to pay with life.</summary>
        public int[]? PhyrexianLifePips { get; init; }
    }

    /// <summary>A cast the script makes when its seat has priority, the
    /// condition holds and the card is castable from <see cref="From"/>.</summary>
    private sealed record Step(bool Alice, string Card, Func<bool> When)
    {
        public ZoneType From { get; init; } = ZoneType.Hand;
        /// <summary>The cast option kind to use (CR 601.2b), e.g. "Flashback"; null = normal cast.</summary>
        public string? OptionKind { get; init; }
        /// <summary>The cast option id, when the kind has more than one option (a split card's halves).</summary>
        public string? OptionId { get; init; }
        /// <summary>The spell's name on the stack when it differs from the card's (a back face, an adventure, a split half).</summary>
        public string? CastName { get; init; }
        /// <summary>Targets by name, in prompt order: "Alice"/"Bob" for a player, else a card name;
        /// "A+B" answers one prompt with both.</summary>
        public string[] Targets { get; init; } = [];
        /// <summary>Answers to the choose-X prompts that follow the cast (cast X, then resolution amounts).</summary>
        public int[] Xs { get; init; } = [];
        /// <summary>False when the script checks the cast never becomes possible.</summary>
        public bool Expected { get; init; } = true;
        /// <summary>The mode chosen for a modal spell (CR 700.2).</summary>
        public int Mode { get; init; }
        /// <summary>Play the card as the turn's land instead of casting it.</summary>
        public bool PlayLand { get; init; }
        /// <summary>Activate one of the permanent's abilities instead of
        /// casting it (CR 602, 606); set <see cref="From"/> to the battlefield.
        /// The step's <see cref="Targets"/>, <see cref="Xs"/> and
        /// <see cref="Mode"/> answer the activation's prompts, as they do a
        /// cast's.</summary>
        public bool Activate { get; init; }
        /// <summary>With <see cref="Activate"/>: which ability, from 0 in the
        /// order the permanent has them: its activated abilities that are not
        /// mana abilities, or its loyalty abilities with <see cref="Loyalty"/>.</summary>
        public int Ability { get; init; }
        /// <summary>With <see cref="Activate"/>: a planeswalker's loyalty
        /// ability (CR 606), activated with <see cref="ActivateLoyaltyAbilityCommand"/>.</summary>
        public bool Loyalty { get; init; }
        /// <summary>Activate the permanent's mana ability that adds this
        /// colour ("B"), with priority (CR 605.3a), instead of casting it; set
        /// <see cref="From"/> to the battlefield.</summary>
        public string? ManaColor { get; init; }
    }

    private sealed class Table
    {
        public required GameFacade Facade { get; init; }
        public List<string> Cast { get; } = new();
        /// <summary>Every yes/no question asked, as "A:question" or "B:question".</summary>
        public List<string> Questions { get; } = new();
        /// <summary>Every prompt kind asked, as "A:kind" or "B:kind".</summary>
        public List<string> Kinds { get; } = new();
        /// <summary>Every prompt in order, as "A:first kind" plus " notice: ..." when it carries one.</summary>
        public List<string> Prompts { get; } = new();
        /// <summary>Sees every prompt before the script answers it.</summary>
        public Action<PromptDto>? Observe { get; set; }
        /// <summary>Cards (by instance) picked first at a choice, before the seat's
        /// picks by name: two legends with one name (CR 704.5j).</summary>
        public List<Guid> PickIds { get; } = new();
        public Player Alice => Facade.Alice;
        public Player Bob => Facade.Bob;
        public Player Of(bool alice) => alice ? Alice : Bob;

        public ICard? Find(Player p, string name, ZoneType zone) =>
            p.Zones.GetZone(zone).GetCards().FirstOrDefault(c => (c.Name == name || Majik.Core.Game.SplitCards.PrintedName(c) == name));

        public IEnumerable<ICard> All(Player p, string name) =>
            new[] { ZoneType.Hand, ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Stack }
                .SelectMany(z => p.Zones.GetZone(z).GetCards())
                .Concat(Facade.Alice.Zones.Battlefield.GetCards().Concat(Facade.Bob.Zones.Battlefield.GetCards())
                    .Where(c => ReferenceEquals(c.Owner, p)))
                .Where(c => (c.Name == name || Majik.Core.Game.SplitCards.PrintedName(c) == name))
                .Distinct();
    }

    private static Table Build(Seat alice, Seat bob)
    {
        List<ICard> Deck(Seat s) => Enumerable.Range(0, 20).Select(_ => (s.Filler ?? Wastes)())
            .Concat(s.Hand.Concat(s.Battlefield).Concat(s.Graveyard).Concat(s.Library).Concat(s.LibraryTop)
                .Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)
                    ?? throw new InvalidOperationException($"no card named {n}"))))
            .ToList();
        // Wastes is a basic land (it has the Basic supertype): a search for a
        // basic land finds it, as Settle the Wreckage's does.
        static ICard Wastes() => new Land("Wastes", supertypes: new[] { CardSupertype.Basic });
        var facade = GameFacade.Create("Alice", "Bob", Deck(alice), Deck(bob), cardRepo: Repo);
        void Place(Player p, Seat s)
        {
            ICard Take(string name)
            {
                var built = p.Zones.Library.GetCards().First(c => c.Name == name || Majik.Core.Game.SplitCards.PrintedName(c) == name);
                p.Zones.Library.RemoveCard(built);
                return built;
            }
            // #3887 / #3909 — one way to place a card, so a placed permanent is
            // the same as one that entered (triggers bound, timestamp set).
            foreach (var name in s.Hand) StartingPosition.Put(facade, p, Take(name), ZoneType.Hand);
            foreach (var name in s.Graveyard) StartingPosition.Put(facade, p, Take(name), ZoneType.Graveyard);
            foreach (var name in s.Battlefield) StartingPosition.Put(facade, p, Take(name), ZoneType.Battlefield);
            foreach (var sub in s.Lands)
            {
                var land = new Land(sub.ToString(), supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { sub });
                land.SetOwner(p);
                OracleManaBinder.BindBasicLandMana(land, p);
                StartingPosition.Put(facade, p, land, ZoneType.Battlefield);
            }
            if (s.Sideboard.Length > 0)
                facade.PopulateSideboard(p, s.Sideboard.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList());
        }
        Place(facade.Alice, alice);
        Place(facade.Bob, bob);
        var t = new Table { Facade = facade };
        facade.EventBus.Subscribe<SpellCastEvent>(e => { lock (t.Cast) t.Cast.Add(e.Spell.Card.Name); });
        return t;
    }

    /// <summary>Puts each seat's <see cref="Seat.LibraryTop"/> cards on top of
    /// its library (first name on top), taking them from the library or hand.</summary>
    private static void StackLibraries(Table t, Seat alice, Seat bob)
    {
        foreach (var (p, s) in new[] { (t.Alice, alice), (t.Bob, bob) })
        {
            var library = (Zone)p.Zones.Library;
            var placed = new HashSet<ICard>();
            foreach (var name in s.LibraryTop.Reverse())
            {
                // A name given twice is two cards: skip one already placed.
                var c = p.Zones.Library.GetCards().FirstOrDefault(x => (x.Name == name || Majik.Core.Game.SplitCards.PrintedName(x) == name) && !placed.Contains(x))
                    ?? p.Zones.Hand.GetCards().First(x => (x.Name == name || Majik.Core.Game.SplitCards.PrintedName(x) == name));
                p.Zones.GetZone(c.Zone).RemoveCard(c);
                library.InsertCardAt(0, c);
                placed.Add(c);
            }
        }
    }

    /// <summary>
    /// Plays the game. Each step's card is cast when its seat has priority,
    /// the condition holds and the cast is legal; every other decision is
    /// answered deterministically (targets by the step's names, X from the
    /// step, yes to every yes/no, library picks by the seat's picks).
    /// Returns the steps that were cast.
    /// </summary>
    private static async Task<HashSet<Step>> Play(Table t, Seat alice, Seat bob, int maxTurns, int firstSlot, params Step[] steps)
    {
        var f = t.Facade;
        var done = new HashSet<Step>();
        var problems = new List<string>();
        var seen = new List<string>();
        var targets = new Dictionary<Guid, Queue<string>> { [f.Alice.Id] = new(), [f.Bob.Id] = new() };
        var xs = new Dictionary<Guid, Queue<int>> { [f.Alice.Id] = new(), [f.Bob.Id] = new() };
        var modes = new Dictionary<Guid, Queue<int>> { [f.Alice.Id] = new(), [f.Bob.Id] = new() };
        var stacked = false;
        var underpaid = new HashSet<Guid>();
        var cancelledTargets = new HashSet<Guid>();
        void Queue(Step s)
        {
            var id = s.Alice ? f.Alice.Id : f.Bob.Id;
            lock (targets) foreach (var n in s.Targets) targets[id].Enqueue(n);
            lock (xs) foreach (var x in s.Xs) xs[id].Enqueue(x);
            if (s.Mode != 0) lock (modes) modes[id].Enqueue(s.Mode);
        }
        using var sub = f.SubscribePrompts(p =>
        {
            try { Answer(p); }
            catch (Exception ex) { lock (problems) problems.Add($"script threw on {string.Join("/", p.ExpectedKinds)}: {ex.Message}"); }
        });
        void Answer(PromptDto p)
        {
            t.Observe?.Invoke(p);
            var isAlice = p.PlayerId == f.Alice.Id;
            lock (seen) seen.Add($"{(isAlice ? "A" : "B")}:{string.Join("/", p.ExpectedKinds)}:{p.Label}");
            lock (t.Kinds) foreach (var k in p.ExpectedKinds) t.Kinds.Add($"{(isAlice ? "A" : "B")}:{k}");
            lock (t.Prompts) t.Prompts.Add($"{(isAlice ? "A" : "B")}:{p.ExpectedKinds.FirstOrDefault()}" + (p.Notice is { } n ? $" notice: {n}" : ""));
            if (p.YesNoView is { } yn) lock (t.Questions) t.Questions.Add($"{(isAlice ? "A" : "B")}:{yn.Question}");
            var me = isAlice ? f.Alice : f.Bob;
            var them = isAlice ? f.Bob : f.Alice;
            var seat = isAlice ? alice : bob;
            bool Expects(string kind) => p.ExpectedKinds.Contains(kind);
            Guid? Named(string name)
            {
                if (name == "Alice" || name == "Bob")
                    return p.PlayerCandidates?.FirstOrDefault(c => c.Id == (name == "Alice" ? f.Alice.Id : f.Bob.Id))?.Id;
                return p.StackCandidates?.FirstOrDefault(c => c.CardName == name)?.Id
                    ?? p.Candidates?.FirstOrDefault(c => c.Name == name)?.InstanceId;
            }
            GameCommand? answer = null;
            if (Expects(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (Expects(nameof(ChooseTargetsCommand)) && seat.CancelFirstTargets && cancelledTargets.Add(me.Id))
            {
                lock (targets) targets[me.Id].Clear();
                answer = new CancelCastCommand { PlayerId = me.Id };
            }
            else if (Expects(nameof(ChooseTargetsCommand)))
            {
                var picks = new List<Guid>();
                var named = false;
                lock (targets) if (targets[me.Id].Count > 0)
                {
                    named = true;
                    foreach (var n in targets[me.Id].Dequeue().Split('+'))
                    {
                        if (n == "none") continue; // "up to one": no target
                        if (Named(n) is { } id) picks.Add(id);
                        // A named target the prompt does not offer is a script
                        // error, not a cue to take the first candidate (#3909).
                        else lock (problems) problems.Add($"target {n} is not offered by \"{p.Label}\"");
                    }
                }
                if (picks.Count == 0 && !named)
                    picks.Add(p.StackCandidates is { Count: > 0 } s ? s[0].Id
                        : p.PlayerCandidates is { Count: > 0 } pl ? pl.First(c => c.Id == them.Id).Id
                        : p.Candidates![0].InstanceId);
                answer = new ChooseTargetsCommand(picks);
            }
            else if (Expects(nameof(ChooseManaCommand)))
            {
                var untapped = me.Zones.Battlefield.GetCards().OfType<Land>().Where(l => !l.IsTapped).Select(l => l.InstanceId).ToList();
                bool underpay;
                lock (underpaid) underpay = seat.UnderpayFirstMana && underpaid.Add(me.Id);
                if (underpay) untapped = untapped.Take(1).ToList();
                else if (seat.AutoPayNothing || seat.AutoPay && p.ManaPayment is { AutoPayAvailable: true }) untapped = [];
                // #3916: name the sources the prompt lists (a land whose mana pays
                // no part of the cost is refused).
                else if (p.ManaPayment?.PayableSources is { Count: > 0 } listed) untapped = listed.Select(s => s.PermanentId).ToList();
                bool cancel;
                lock (underpaid) cancel = seat.CancelFirstMana && underpaid.Add(me.Id);
                answer = cancel ? new CancelCastCommand { PlayerId = me.Id }
                    : seat.PhyrexianLifePips is { } lifePips ? new ChooseManaCommand([], lifePips)
                    : new ChooseManaCommand(untapped);
            }
            else if (Expects(nameof(ChooseXCommand)))
            {
                var x = 0;
                lock (xs) if (xs[me.Id].Count > 0) x = xs[me.Id].Dequeue();
                answer = new ChooseXCommand(x);
            }
            else if (Expects(nameof(ChooseModeCommand)))
            {
                var mode = 0;
                lock (modes) if (modes[me.Id].Count > 0) mode = modes[me.Id].Dequeue();
                answer = new ChooseModeCommand(mode);
            }
            else if (Expects(nameof(ChooseYesNoCommand)))
                answer = new ChooseYesNoCommand(!(seat.DeclineCascade && p.YesNoView?.Question.StartsWith("Cascade") == true)
                    && !seat.No.Any(n => (p.YesNoView?.Question ?? p.Label ?? "").Contains(n)));
            else if (Expects(nameof(ChoiceCommand)))
            {
                var view = p.ChoiceView!;
                if (view.Kind == "YesNo")
                    answer = new ChoiceCommand(view.Kind, Array.Empty<Guid>(), YesNo: !seat.No.Any(n => (p.Label ?? "").Contains(n)));
                else if (p.Candidates is not { Count: > 0 } && p.ChoiceOptions is { Count: > 0 } options)
                {
                    // Options that are not cards (an MDFC face): by the seat's picks, else the first.
                    var chosen = options.Where(o => seat.Picks.Contains(o.Label)).Take(view.Max).Select(o => o.Id).ToList();
                    chosen.AddRange(options.Where(o => !chosen.Contains(o.Id)).Take(Math.Max(0, view.Min - chosen.Count)).Select(o => o.Id));
                    answer = new ChoiceCommand(view.Kind, chosen);
                }
                else if (p.Label?.StartsWith("Discard ") == true && p.Candidates is { } hand)
                {
                    // CR 514.1 — the cleanup discard: the seat's discards, then filler.
                    var ordered = hand.OrderBy(c => seat.Discard.Contains(c.Name) ? 0 : c.Name == "Wastes" ? 1 : 2).ToList();
                    answer = new ChoiceCommand(view.Kind, ordered.Take(view.Min).Select(c => c.InstanceId).ToList());
                }
                else if (seat.DeclineChoices)
                    // A choice made while paying a cost offers Cancel (CR 732.1).
                    answer = Expects(nameof(CancelCastCommand))
                        ? new CancelCastCommand { PlayerId = me.Id }
                        : new ChoiceCommand(view.Kind, Array.Empty<Guid>());
                else
                {
                    var pool = p.Candidates ?? Array.Empty<CardSnapshotDto>();
                    var chosen = pool.Where(c => t.PickIds.Contains(c.InstanceId)).Concat(pool.Where(c => seat.Picks.Contains(c.Name)))
                        .Select(c => c.InstanceId).Distinct().Take(view.Max).ToList();
                    chosen.AddRange(pool.Where(c => !chosen.Contains(c.InstanceId)).Take(Math.Max(0, view.Min - chosen.Count)).Select(c => c.InstanceId));
                    answer = new ChoiceCommand(view.Kind, chosen);
                }
            }
            else if (Expects(nameof(ChooseScryCommand)))
                // CR 701.22 — scry: keep every card on top.
                answer = new ChooseScryCommand((p.ScryView ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList(), Array.Empty<Guid>());
            else if (Expects(nameof(ChooseLibraryPickCommand)))
            {
                var pool = p.Candidates ?? p.LibraryView ?? Array.Empty<CardSnapshotDto>();
                var pick = seat.DeclineSearch ? null : pool.FirstOrDefault(c => seat.Picks.Contains(c.Name)) ?? pool.FirstOrDefault();
                answer = new ChooseLibraryPickCommand(pick?.InstanceId);
            }
            else if (Expects(nameof(ChooseCardNameCommand)))
            {
                // #3983 — the seat's pick that is a name the prompt allows, else a name it has seen, else any card.
                var view = p.CardNameView!;
                answer = new ChooseCardNameCommand(
                    seat.Picks.FirstOrDefault(n => Majik.Core.CardData.CardNameChoice.IsNameable(n, view.NonlandOnly))
                    ?? view.Suggested.FirstOrDefault() ?? "Lightning Bolt");
            }
            else if (Expects(nameof(ChooseFromRevealedCommand)))
            {
                // The seat's pick among the eligible revealed cards, else the first eligible one.
                var view = p.RevealView;
                Guid? pick = view?.Revealed.FirstOrDefault(c => view.EligibleInstanceIds.Contains(c.InstanceId) && seat.Picks.Contains(c.Name))?.InstanceId
                    ?? view?.Revealed.FirstOrDefault(c => view.EligibleInstanceIds.Contains(c.InstanceId))?.InstanceId;
                answer = new ChooseFromRevealedCommand(seat.DeclineChoices ? null : pick);
            }
            else if (Expects(nameof(ChooseScryCommand)))
                answer = new ChooseScryCommand(Array.Empty<Guid>(), (p.ScryView ?? Array.Empty<Majik.Core.Api.Dtos.CardSnapshotDto>()).Select(c => c.InstanceId).ToList());
            else if (Expects(nameof(OrderTriggersCommand)))
                answer = new OrderTriggersCommand(p.TriggerOptions!.Select(o => o.TriggerId).ToList());
            // #4125 — a combat damage division: the engine's suggestion.
            else if (Expects(nameof(ChooseDamageDivisionCommand)) && p.DamageDivisionView is { Combat: true } division)
                answer = new ChooseDamageDivisionCommand(division.Targets
                    .Select(r => new DamageDivisionAllocationDto(r.TargetId, r.SuggestedAmount ?? 0)).ToList());
            else if (Expects(nameof(PassPriorityCommand)))
            {
                lock (done)
                {
                    if (!stacked)
                    {
                        stacked = true;
                        StackLibraries(t, alice, bob);
                    }
                }
                Step? step = null;
                string? optionId = null;
                lock (done)
                {
                    foreach (var s in steps.Where(s => s.Alice == isAlice && !done.Contains(s)))
                    {
                        if (!s.When()) continue;
                        if (t.Find(me, s.Card, s.From) is not { } card) continue;
                        if (s.PlayLand)
                        {
                            if (p.LegalActions?.PlayableLandIds.Contains(card.InstanceId) != true) continue;
                            step = s;
                            done.Add(s);
                            answer = new PlayLandCommand(card.InstanceId);
                            break;
                        }
                        if (s.ManaColor is { } manaColor)
                        {
                            step = s;
                            done.Add(s);
                            answer = new ActivateManaAbilityCommand(card.InstanceId, manaColor);
                            break;
                        }
                        if (s.Activate)
                        {
                            var abilityId = AbilityIdOf(card, s);
                            var kind = s.Loyalty ? "Loyalty" : "Activated";
                            if (p.LegalActions?.ActivatableAbilities?.Any(a => a.PermanentInstanceId == card.InstanceId
                                    && a.Kind == kind && a.AbilityId == abilityId) != true) continue;
                            step = s;
                            done.Add(s);
                            Queue(s);
                            answer = s.Loyalty
                                ? new ActivateLoyaltyAbilityCommand(card.InstanceId, abilityId)
                                : new ActivateAbilityCommand(card.InstanceId, abilityId);
                            break;
                        }
                        if (s.OptionKind is null)
                        {
                            if (p.LegalActions?.CastableCardIds.Contains(card.InstanceId) != true) continue;
                        }
                        else
                        {
                            var option = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == s.OptionKind && (s.OptionId is null || o.Id == s.OptionId));
                            if (option is null) continue;
                            optionId = option.Id;
                        }
                        step = s;
                        done.Add(s);
                        Queue(s);
                        answer = new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, optionId);
                        break;
                    }
                }
                answer ??= new PassPriorityCommand();
            }
            else if (Expects(nameof(DeclareAttackersCommand)))
            {
                var defender = seat.AttackPlaneswalker is { } pw
                    ? them.Zones.Battlefield.GetCards().First(c => c.Name == pw).InstanceId
                    : them.Id;
                answer = new DeclareAttackersCommand(me.Zones.Battlefield.GetCards()
                    .Where(c => seat.Attackers.Contains(c.Name) && p.EligibleAttackerIds?.Contains(c.InstanceId) == true)
                    .Select(c => new AttackerDeclarationDto(c.InstanceId, defender)).ToList());
            }
            else if (Expects(nameof(DeclareBlockersCommand)))
                answer = new DeclareBlockersCommand(seat.Blocks
                    .Select(b => (blocker: me.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == b.Blocker),
                                  attacker: them.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == b.Attacker)))
                    .Where(b => b.blocker is not null && b.attacker is not null
                        && p.EligibleBlockerIds?.Contains(b.blocker.InstanceId) == true
                        // A block the prompt does not offer (flying, fear, landwalk, shadow) is not declared.
                        && (p.BlockOptions is null || p.BlockOptions.Any(o => o.BlockerId == b.blocker.InstanceId && o.AttackerIds.Contains(b.attacker.InstanceId))))
                    .Select(b => new BlockerDeclarationDto(b.blocker!.InstanceId, b.attacker!.InstanceId)).ToList());
            else lock (problems) problems.Add("unanswered " + string.Join("/", p.ExpectedKinds));
            if (answer != null)
            {
                var sent = answer with { PlayerId = p.PlayerId };
                _ = f.SubmitAsync(sent).ContinueWith(r =>
                {
                    var why = r.Exception!.InnerException!.Message;
                    if (sent is ChooseManaCommand)
                    {
                        // A refused mana answer keeps the prompt open (CR 601.2g):
                        // log it with the prompts and cancel the cast.
                        lock (t.Prompts) t.Prompts.Add($"{(sent.PlayerId == t.Alice.Id ? "A" : "B")}:refused: {why}");
                        _ = f.SubmitAsync(new CancelCastCommand { PlayerId = sent.PlayerId });
                        return;
                    }
                    lock (problems) problems.Add($"{sent.GetType().Name} rejected: {why}");
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        await f.StartFullGameAsync(firstPlayerSlot: firstSlot, maxTurns: maxTurns, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        var finished = await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(30))) == game;
        problems.Should().BeEmpty("the script answers every prompt and nothing is rejected");
        finished.Should().BeTrue($"the game reaches its turn limit (last prompts: {string.Join(" | ", seen.TakeLast(10))})");
        await game;
        foreach (var s in steps.Where(s => s.Expected))
        {
            done.Should().Contain(s, $"the script cast {s.Card} (prompts: {string.Join(" | ", seen.TakeLast(10))})");
            if (!s.PlayLand && !s.Activate && s.ManaColor is null) t.Cast.Should().Contain(s.CastName ?? s.Card, $"{s.CastName ?? s.Card} was cast (SpellCastEvent)");
        }
        return done;
    }

    /// <summary>The id of the ability a <see cref="Step.Activate"/> step names.</summary>
    private static Guid AbilityIdOf(ICard card, Step s)
    {
        var perm = (Permanent)card;
        var ids = s.Loyalty
            ? perm.EffectiveAbilities.OfType<LoyaltyAbility>().Select(a => a.Id).ToList()
            : perm.EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).Select(a => a.Id).ToList();
        if (s.Ability >= ids.Count)
            throw new InvalidOperationException($"{card.Name} has no {(s.Loyalty ? "loyalty" : "activated")} ability {s.Ability}");
        return ids[s.Ability];
    }

    private static Func<ICard> Real(string name) => () => DeckCardShellBuilder.Build(Repo.GetByName(name)!);

    private static CardSubtype[] Lands(CardSubtype sub, int n) => Enumerable.Repeat(sub, n).ToArray();

    [Fact]
    public Task ConsignToMemory_CountersAColorlessSpell() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Consign to Memory", ConsignToMemory_CountersAColorlessSpell_WhenCast);

    private async Task ConsignToMemory_CountersAColorlessSpell_WhenCast()
    {
        var alice = new Seat { Hand = ["Consign to Memory"], Lands = [CardSubtype.Island] };
        var bob = new Seat { Hand = ["Mind Stone"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var stone = t.Find(t.Bob, "Mind Stone", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 1,
            new Step(false, "Mind Stone", () => true),
            new Step(true, "Consign to Memory", () => stone.Zone == ZoneType.Stack) { Targets = ["Mind Stone"] });

        stone.Zone.Should().Be(ZoneType.Graveyard, "CR 701.6a — the countered spell goes to its owner's graveyard");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(stone);
    }

    [Fact]
    public async Task EchoingTruth_ReturnsTheTargetAndEveryPermanentWithItsName()
    {
        var alice = new Seat { Hand = ["Echoing Truth"], Lands = Lands(CardSubtype.Island, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Grizzly Bears", "Centaur Courser"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Echoing Truth", () => true) { Targets = ["Grizzly Bears"] });

        t.Bob.Zones.Hand.GetCards().Count(c => c.Name == "Grizzly Bears").Should().Be(2, "both Bears return to their owner's hand");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Grizzly Bears");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Centaur Courser", "a permanent with another name stays");
    }

    [Fact]
    public async Task Flashback_GivesAnInstantInTheGraveyardFlashback_ForItsManaCost()
    {
        var alice = new Seat { Hand = ["Flashback"], Graveyard = ["Lightning Bolt"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var flashback = t.Find(t.Alice, "Flashback", ZoneType.Hand)!;
        var bolt = t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Flashback", () => true) { Targets = ["Lightning Bolt"] },
            new Step(true, "Lightning Bolt", () => flashback.Zone == ZoneType.Graveyard)
                { From = ZoneType.Graveyard, OptionKind = "Flashback", Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17, "the flashed-back Bolt resolves");
        bolt.Zone.Should().Be(ZoneType.Exile, "CR 702.34a — a card cast with flashback is exiled as it leaves the stack");
    }

    [Fact]
    public async Task GalvanicDischarge_GetsThreeEnergy_AndDealsTheEnergyPaidToTheTarget()
    {
        var alice = new Seat { Hand = ["Galvanic Discharge"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Galvanic Discharge", () => true) { Targets = ["Grizzly Bears"], Xs = [2] });

        bears.Zone.Should().Be(ZoneType.Graveyard, "2 energy paid deals 2 damage to the 2/2");
        t.Alice.EnergyCounters.Should().Be(1, "three energy gained, two paid");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task HurkylsRecall_ReturnsAllArtifactsTheTargetPlayerOwns()
    {
        var alice = new Seat { Hand = ["Hurkyl's Recall"], Battlefield = ["Ornithopter"], Lands = Lands(CardSubtype.Island, 2) };
        var bob = new Seat { Battlefield = ["Mind Stone", "Memnite", "Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Hurkyl's Recall", () => true) { Targets = ["Bob"] });

        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain(new[] { "Mind Stone", "Memnite" });
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.HasType(CardType.Artifact));
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "a nonartifact stays");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Ornithopter", "only the target player's artifacts return");
    }

    [Fact]
    public async Task MarchOfRecklessJoy_ExilesTheTopX_AndLetsYouPlayOneOfThem()
    {
        var alice = new Seat
        {
            Hand = ["March of Reckless Joy"],
            LibraryTop = ["Lightning Bolt", "Grizzly Bears"],
            Lands = Lands(CardSubtype.Mountain, 4),
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var march = t.Find(t.Alice, "March of Reckless Joy", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "March of Reckless Joy", () => true) { Xs = [2] },
            new Step(true, "Lightning Bolt", () => march.Zone == ZoneType.Graveyard)
                { From = ZoneType.Exile, OptionKind = "FromExile", Targets = ["Bob"] });

        t.Alice.Zones.Exile.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "the top two cards were exiled");
        t.Bob.LifeTotal.Should().Be(17, "the exiled Bolt was cast from exile");
    }

    [Fact]
    public Task NourishingShoal_GainsXLife() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Nourishing Shoal", NourishingShoal_GainsXLife_WhenCast);

    private async Task NourishingShoal_GainsXLife_WhenCast()
    {
        var alice = new Seat { Hand = ["Nourishing Shoal"], Lands = Lands(CardSubtype.Forest, 5) };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Nourishing Shoal", () => true) { Xs = [3] });

        t.Alice.LifeTotal.Should().Be(23);
    }

    [Fact]
    public async Task OrimsChant_TargetPlayerCantCastSpellsThisTurn()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, bob);
        var chant = t.Find(t.Alice, "Orim's Chant", ZoneType.Hand)!;
        var bolt = t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand)!;
        var offeredBefore = false;
        var offeredAfter = false;
        var bobPrioritiesAfter = 0;
        t.Observe = p =>
        {
            if (p.PlayerId != t.Bob.Id || p.LegalActions is not { } legal) return;
            var offered = legal.CastableCardIds.Contains(bolt.InstanceId);
            if (chant.Zone == ZoneType.Graveyard) { bobPrioritiesAfter++; offeredAfter |= offered; }
            else offeredBefore |= offered;
        };

        // Bob's turn: Alice casts the Chant in his upkeep; Bob would Bolt her
        // as soon as he could after it resolves.
        var done = await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { Targets = ["Bob"] },
            new Step(false, "Lightning Bolt", () => chant.Zone == ZoneType.Graveyard) { Expected = false });

        offeredBefore.Should().BeTrue("Bob could cast the Bolt before the Chant resolved");
        bobPrioritiesAfter.Should().BePositive();
        offeredAfter.Should().BeFalse("Bob can't cast spells for the rest of the turn");
        done.Should().NotContain(s => s.Card == "Lightning Bolt");
        t.Cast.Should().NotContain("Lightning Bolt");
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task Persist_ReturnsANonlegendaryCreatureCard_WithAMinusOneCounter()
    {
        var alice = new Seat { Hand = ["Persist"], Graveyard = ["Craw Wurm"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var wurm = t.Find(t.Alice, "Craw Wurm", ZoneType.Graveyard)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Persist", () => true) { Targets = ["Craw Wurm"] });

        wurm.Zone.Should().Be(ZoneType.Battlefield, "Persist returns any nonlegendary creature card, whatever its mana value");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(wurm);
        ((Permanent)wurm).Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1);
        ((Creature)wurm).GetPower().Should().Be(5);
    }

    [Fact]
    public async Task SettleTheWreckage_ExilesTheAttackers_AndTheirControllerFetchesThatManyBasics()
    {
        var alice = new Seat { Hand = ["Settle the Wreckage"], Lands = Lands(CardSubtype.Plains, 4) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Centaur Courser"], Attackers = ["Grizzly Bears", "Centaur Courser"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        var courser = t.Find(t.Bob, "Centaur Courser", ZoneType.Battlefield)!;
        var blocksDeclared = false;
        t.Observe = p => blocksDeclared |= p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand));

        // Cast in the declare blockers step (no blocks), while both attack.
        await Play(t, alice, bob, 1, 1,
            new Step(true, "Settle the Wreckage", () => blocksDeclared) { Targets = ["Bob"] });

        AssertSettled(t, bears, courser);
    }

    [Fact(Skip = "#3627: CombatFlow grants the declare-attackers priority window before it records the attackers in CombatMembershipRegistry, so a spell cast in that step sees no attacking creatures")]
    public async Task SettleTheWreckage_InTheDeclareAttackersStep_ExilesTheAttackers()
    {
        var alice = new Seat { Hand = ["Settle the Wreckage"], Lands = Lands(CardSubtype.Plains, 4) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Centaur Courser"], Attackers = ["Grizzly Bears", "Centaur Courser"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        var courser = t.Find(t.Bob, "Centaur Courser", ZoneType.Battlefield)!;

        // The attackers are tapped as they are declared (CR 508.1f); Alice's
        // first priority after that is the declare attackers step.
        await Play(t, alice, bob, 1, 1,
            new Step(true, "Settle the Wreckage", () => ((Permanent)bears).IsTapped) { Targets = ["Bob"] });

        AssertSettled(t, bears, courser);
    }

    private static void AssertSettled(Table t, ICard bears, ICard courser)
    {
        bears.Zone.Should().Be(ZoneType.Exile);
        courser.Zone.Should().Be(ZoneType.Exile);
        t.Alice.LifeTotal.Should().Be(20, "the attackers were exiled before damage");
        var lands = t.Bob.Zones.Battlefield.GetCards().Where(c => c.HasType(CardType.Land)).ToList();
        lands.Should().HaveCount(2, "Bob searched for one basic land per exiled attacker");
        lands.Should().OnlyContain(l => ((Permanent)l).IsTapped, "the lands enter tapped");
    }

    [Fact]
    public async Task SurgicalExtraction_ExilesEveryCardWithTheTargetsName_FromItsOwnersZones()
    {
        var alice = new Seat { Hand = ["Surgical Extraction"], Lands = [CardSubtype.Swamp] };
        var bob = new Seat { Graveyard = ["Lightning Bolt"], Hand = ["Lightning Bolt"], Library = ["Lightning Bolt", "Lightning Bolt"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Surgical Extraction", () => true) { Targets = ["Lightning Bolt"] });

        var bolts = t.All(t.Bob, "Lightning Bolt").ToList();
        bolts.Should().HaveCount(4);
        bolts.Should().OnlyContain(c => c.Zone == ZoneType.Exile, "every Bolt in Bob's graveyard, hand and library is exiled");
        t.Bob.Zones.Exile.GetCards().Count(c => c.Name == "Lightning Bolt").Should().Be(4);
    }

    [Fact]
    public async Task WhirOfInvention_PutsAnArtifactWithManaValueUpToXOntoTheBattlefield()
    {
        var alice = new Seat { Hand = ["Whir of Invention"], Library = ["Mind Stone"], Lands = Lands(CardSubtype.Island, 5), Picks = ["Mind Stone"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var stone = t.All(t.Alice, "Mind Stone").Single();

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Whir of Invention", () => stone.Zone == ZoneType.Library) { Xs = [2] });

        stone.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(stone);
    }

    [Fact]
    public async Task Wish_LetsYouPlayACardFromOutsideTheGame()
    {
        var alice = new Seat { Hand = ["Wish"], Sideboard = ["Lightning Bolt"], Lands = Lands(CardSubtype.Mountain, 4), Picks = ["Lightning Bolt"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var wish = t.Find(t.Alice, "Wish", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Wish", () => true),
            new Step(true, "Lightning Bolt", () => wish.Zone == ZoneType.Graveyard) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17, "the wished-for Bolt was cast");
        t.Alice.Zones.Sideboard.GetCards().Should().NotContain(c => c.Name == "Lightning Bolt");
    }

    [Fact]
    public async Task WrathOfTheSkies_DestroysArtifactsCreaturesAndEnchantments_UpToTheEnergyPaid()
    {
        var alice = new Seat { Hand = ["Wrath of the Skies"], Lands = Lands(CardSubtype.Plains, 5) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Mind Stone", "Memnite", "Centaur Courser"] };
        var t = Build(alice, bob);

        // X = 3: three energy; pay two of it.
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Wrath of the Skies", () => true) { Xs = [3, 2] });

        var left = t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).ToList();
        left.Should().NotContain(new[] { "Grizzly Bears", "Mind Stone", "Memnite" }, "mana value 2 or less is destroyed");
        left.Should().Contain("Centaur Courser", "mana value 3 is above the two energy paid");
        t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain(new[] { "Grizzly Bears", "Mind Stone", "Memnite" });
        t.Alice.EnergyCounters.Should().Be(1, "X energy gained, two paid");
    }

    [Fact]
    public async Task LivingEnd_CascadedInto_SwapsGraveyardCreaturesAndBattlefieldCreatures()
    {
        var alice = new Seat
        {
            Hand = ["Violent Outburst"],
            Graveyard = ["Craw Wurm"],
            LibraryTop = ["Living End"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain],
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var wurm = t.Find(t.Alice, "Craw Wurm", ZoneType.Graveyard)!;
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Violent Outburst", () => true));

        var livingEnd = t.All(t.Alice, "Living End").Single();
        t.Cast.Should().Contain("Living End", $"cascade casts Living End (CR 702.85a); it is in {livingEnd.Zone}");
        wurm.Zone.Should().Be(ZoneType.Battlefield);
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>
    /// Issue 3611 follow-up. With the payment search budget lowered so the
    /// check cannot finish, a card is offered although the lands cannot pay
    /// it ({W}{W}{U}{U} from three W/U lands and a G land). The answer naming
    /// those lands is refused with the reason, naming the G land (CR 601.2g,
    /// #3708, #3916); the player
    /// cancels, no mana is spent, and they keep priority (CR 732.1).
    /// </summary>
    [Fact]
    [ExpectsContainedFault]
    public async Task OfferedOnAnUnfinishedPaymentSearch_ButUnpayable_IsReversed_NoManaSpent_PriorityKept()
    {
        var alice = new Seat();
        var bob = new Seat();
        var t = Build(alice, bob);
        var lands = new[] { "WU", "WU", "WU", "G" }.Select(colours =>
        {
            var land = new Land("Land " + colours);
            land.SetOwner(t.Alice);
            foreach (var c in colours)
                land.AddAbility(new Majik.Core.Abilities.ManaAbility(land, t.Alice, Majik.Core.ValueObjects.ManaCost.Parse(c.ToString())));
            StartingPosition.Put(t.Facade, t.Alice, land, ZoneType.Battlefield);
            return land;
        }).ToList();
        var sphinx = new Creature("Quad Pip Sphinx", "{W}{W}{U}{U}", 4, 4);
        sphinx.SetOwner(t.Alice); sphinx.SetController(t.Alice);
        t.Facade.Place(t.Alice, sphinx, ZoneType.Hand);

        var cast = new Step(true, "Quad Pip Sphinx", () => true) { Expected = false };
        HashSet<Step> done;
        using (Majik.Core.Costs.ManaPaymentResolver.WithSearchBudget(1))
        {
            done = await Play(t, alice, bob, 1, 0, cast);
        }

        done.Should().Contain(cast, "the card is offered although the search did not finish (issue 3611)");
        sphinx.Zone.Should().Be(ZoneType.Hand, "the cast is reversed");
        lands.Should().OnlyContain(l => !l.IsTapped, "no mana is spent on a reversed cast");
        t.Alice.ManaPool.IsEmpty.Should().BeTrue();
        t.Cast.Should().NotContain("Quad Pip Sphinx");
        var refused = t.Prompts.FindIndex(p => p.StartsWith("A:refused:") && p.Contains("Land G makes no mana that {W}{W}{U}{U} still needs"));
        refused.Should().BeGreaterThan(-1, $"the player is told why the answer cannot pay (prompts: {string.Join(" | ", t.Prompts.Take(20))})");
        t.Prompts.Skip(refused + 1).First(p => p.StartsWith("A:") && !p.StartsWith("A:refused:"))
            .Should().StartWith("A:" + nameof(PassPriorityCommand), "the caster keeps priority (CR 732.1)");
    }

    // -----------------------------------------------------------------------
    // Cascade (CR 702.85a): "exile cards from the top of your library until
    // you exile a nonland card whose mana value is less than this spell's
    // mana value. You may cast that card without paying its mana cost if the
    // resulting spell's mana value is less than this spell's mana value.
    // Then put all cards exiled this way that weren't cast on the bottom of
    // your library in a random order."
    // -----------------------------------------------------------------------

    private static string[] Bottom(Player p, int n) =>
        p.Zones.Library.GetCards().TakeLast(n).Select(c => c.Name).OrderBy(x => x).ToArray();

    [Fact]
    public async Task Cascade_TheRemoteSeatIsAsked_CastsTheCardFree_ChoosesItsTarget_AndBottomsTheRest()
    {
        var alice = new Seat
        {
            Hand = ["Violent Outburst"],
            LibraryTop = ["Mountain", "Forest", "Lightning Bolt"],
            Library = ["Mountain", "Forest"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = t.Find(t.Alice, "Lightning Bolt", ZoneType.Library)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Violent Outburst", () => true) { Targets = ["Bob"] });

        t.Questions.Should().ContainSingle(q => q.StartsWith("A:Cascade") && q.Contains("Lightning Bolt"),
            "the remote seat chooses whether to cast the card cascade found");
        t.Cast.Should().Contain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(17, "Lightning Bolt was cast with its target chosen");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Exile.Count.Should().Be(0, "nothing stays in exile");
        Bottom(t.Alice, 2).Should().Equal("Forest", "Mountain");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped,
            "the three lands paid for Violent Outburst; Lightning Bolt cost nothing");
    }

    [Fact]
    public async Task Cascade_Declined_PutsTheCardOnTheBottomWithTheRest()
    {
        var alice = new Seat
        {
            Hand = ["Violent Outburst"],
            LibraryTop = ["Mountain", "Lightning Bolt"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain],
            DeclineCascade = true,
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Violent Outburst", () => true));

        t.Questions.Should().Contain(q => q.StartsWith("A:Cascade"));
        t.Cast.Should().NotContain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.Zones.Exile.Count.Should().Be(0);
        Bottom(t.Alice, 2).Should().Equal("Lightning Bolt", "Mountain");
    }

    [Fact]
    public async Task Cascade_PassesOverACardWithEqualManaValue()
    {
        var alice = new Seat
        {
            Hand = ["Violent Outburst"],
            LibraryTop = ["Stone Rain", "Lightning Bolt"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Violent Outburst", () => true) { Targets = ["Bob"] });

        t.Cast.Should().NotContain("Stone Rain", "mana value 3 is not less than 3");
        t.Cast.Should().Contain("Lightning Bolt");
        Bottom(t.Alice, 1).Should().Equal("Stone Rain");
    }

    [Fact]
    public async Task Cascade_IntoAnXSpell_CastsItWithXZero_WithoutAskingForX()
    {
        var alice = new Seat
        {
            Hand = ["Violent Outburst"],
            Battlefield = ["Grizzly Bears"],
            LibraryTop = ["Blaze"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Violent Outburst", () => true) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Blaze");
        t.Kinds.Should().NotContain("A:" + nameof(ChooseXCommand), "X is 0 for a spell cast without paying its mana cost (CR 107.3b)");
        t.Bob.LifeTotal.Should().Be(20);
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    public async Task Cascade_FromACreatureSpell_CastsAPermanentSpell()
    {
        var alice = new Seat
        {
            Hand = ["Shardless Agent"],
            LibraryTop = ["Island", "Grizzly Bears"],
            Lands = [CardSubtype.Island, CardSubtype.Forest, CardSubtype.Forest],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Shardless Agent", () => true));

        t.Cast.Should().Contain("Grizzly Bears");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Shardless Agent", ZoneType.Battlefield).Should().NotBeNull();
        Bottom(t.Alice, 1).Should().Equal("Island");
    }

    [Fact]
    public async Task BloodbraidElf_CascadesIntoATargetedSpell()
    {
        var alice = new Seat
        {
            Hand = ["Bloodbraid Elf"],
            LibraryTop = ["Lightning Bolt"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain, CardSubtype.Forest],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Bloodbraid Elf", () => true) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(17);
        t.Find(t.Alice, "Bloodbraid Elf", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Theory]
    [InlineData("Demonic Dread", new[] { CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Mountain })]
    [InlineData("Ardent Plea", new[] { CardSubtype.Plains, CardSubtype.Island, CardSubtype.Mountain })]
    [InlineData("Bituminous Blast", new[] { CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Swamp, CardSubtype.Mountain })]
    public async Task EveryCascadeCard_CastsTheCardItFinds(string cascader, CardSubtype[] lands)
    {
        var alice = new Seat { Hand = [cascader], LibraryTop = ["Lightning Bolt"], Lands = lands };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, cascader, () => true)
        {
            // Demonic Dread and Bituminous Blast target a creature themselves.
            Targets = cascader is "Bituminous Blast" or "Demonic Dread" ? ["Grizzly Bears", "Bob"] : ["Bob"],
        });

        t.Cast.Should().Contain("Lightning Bolt", $"{cascader} cascades into Lightning Bolt and casts it");
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull("the free Lightning Bolt resolved");
        t.Alice.Zones.Exile.Count.Should().Be(0);
    }

    [Fact]
    public async Task CrashingFootfalls_CastByCascade_DoesNotCascadeItself()
    {
        var alice = new Seat
        {
            Hand = ["Violent Outburst"],
            LibraryTop = ["Crashing Footfalls", "Lightning Bolt"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Mountain],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Violent Outburst", () => true));

        t.Cast.Should().Contain("Crashing Footfalls");
        t.Cast.Should().NotContain("Lightning Bolt", "Crashing Footfalls has no cascade");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Rhino").Should().Be(2);
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Library).Should().NotBeNull();
    }

    [Fact]
    public async Task GlimpseOfTomorrow_IsSuspended_AndResolvesWhenTheLastTimeCounterIsRemoved()
    {
        var alice = new Seat { Hand = ["Glimpse of Tomorrow"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var glimpse = t.Find(t.Alice, "Glimpse of Tomorrow", ZoneType.Hand)!;

        // Suspend 3—{R}{R}: exiled on turn 1 with 3 time counters; one is removed
        // at each of Alice's upkeeps (turns 3, 5, 7) and the last removal casts it
        // (CR 702.62a).
        await Play(t, alice, bob, 7, 0,
            new Step(true, "Glimpse of Tomorrow", () => true) { OptionKind = "Suspend" });

        t.Cast.Should().Contain("Glimpse of Tomorrow");
        glimpse.Zone.Should().Be(ZoneType.Graveyard);
    }
}
