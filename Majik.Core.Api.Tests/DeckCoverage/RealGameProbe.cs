using System.Collections;
using System.Reflection;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;

using Majik.Core.Api.Tests.DeckCardBehaviour;

namespace Majik.Core.Api.Tests.DeckCoverage;

/// <summary>
/// Plays one card in a real game: <see cref="GameFacade"/>, cards built by
/// the dispatcher from deck shells, both seats answered as a remote client
/// answers them (commands only, nothing called on the engine directly).
/// Alice holds the card on a prepared board with mana of every colour,
/// creatures, artifacts, an enchantment, cards in every zone and an
/// opponent with the same. See <see cref="Observation"/> for what is recorded.
/// </summary>
public static class RealGameProbe
{
    /// <summary>Where Alice tries to cast the card.</summary>
    public enum Window
    {
        /// <summary>Alice's first main phase, empty stack (CR 307.1 / 505.6).</summary>
        OwnMainPhase,
        /// <summary>Bob's main phase with three of his spells on the stack: a
        /// creature, a noncreature artifact and an instant (for counterspells
        /// and other responses, CR 117.1a).</summary>
        InResponse,
        /// <summary>Alice's first main phase, empty stack, with the card in her
        /// hand (or graveyard): one of its abilities that work from there
        /// (CR 113.6: cycling, channel) is activated instead of casting it.</summary>
        OffBattlefield,
    }

    /// <summary>The card's non-mana activated abilities that are activated
    /// from the hand or a graveyard (CR 113.6), in the order the card lists them.</summary>
    public static IReadOnlyList<IActivatedAbility> OffBattlefieldAbilities(IEnumerable<Majik.Core.Abilities.IAbility> abilities) =>
        abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility && ActivationZone.IsOffBattlefield(a)).ToList();

    public sealed class Observation
    {
        public required ICard Subject { get; init; }
        public required Window Window { get; init; }
        /// <summary>Listed in the prompt's legal actions (cast or land play).</summary>
        public bool Offered { get; set; }
        /// <summary>The cast or land play was sent.</summary>
        public bool Submitted { get; set; }
        /// <summary>The command was rejected; the message.</summary>
        public string? Rejected { get; set; }
        /// <summary>A <see cref="SpellCastEvent"/> for the card (CR 601.2i).</summary>
        public bool ReachedStack { get; set; }
        /// <summary>The spell left the stack after it was cast.</summary>
        public bool LeftStack { get; set; }
        /// <summary>What differed between "cast" and "resolved", by fingerprint key.</summary>
        public List<string> Changes { get; } = new();
        /// <summary>The card is on Alice's battlefield after resolution (or after the land play).</summary>
        public bool OnBattlefield { get; set; }
        /// <summary>Way-to-cast kinds offered for the card on any prompt (CR 601.2b).</summary>
        public SortedSet<string> CastOptionKinds { get; } = new(StringComparer.Ordinal);
        /// <summary>Harness problems: a prompt it could not answer, a timeout.</summary>
        public List<string> Problems { get; } = new();
        /// <summary>Contained engine faults and handler exceptions in this game.</summary>
        public SortedSet<string> Faults { get; } = new(StringComparer.Ordinal);
        /// <summary>What changed between sending the cast and the spell becoming cast (its non-mana costs).</summary>
        public List<string> CostChanges { get; } = new();
        /// <summary>Power, toughness and keywords of the creature on the battlefield (CR 613), taken during the game.</summary>
        public (int Power, int Toughness, HashSet<string> Keywords)? Live { get; set; }
        /// <summary>Tapped as it entered the battlefield.</summary>
        public bool? EnteredTapped { get; set; }
        /// <summary>Every yes/no question asked of either seat.</summary>
        public List<string> Questions { get; } = new();
        /// <summary>The permanent began the game on the battlefield (CR 103.6).</summary>
        public bool BeganOnBattlefield { get; set; }
        /// <summary>Every prompt, as "A:kind label" (for diagnosis).</summary>
        public List<string> Prompts { get; } = new();
        /// <summary>The facade, for the structural ability check afterwards.</summary>
        public required GameFacade Facade { get; init; }
        /// <summary>Each non-mana activated ability of the permanent, activated in
        /// turn once it was on Alice's battlefield (CR 602), in the order the
        /// permanent lists them.</summary>
        public List<Activation> Activations { get; } = new();
        /// <summary>The abilities that work from the hand or a graveyard, each
        /// activated from there in a game of its own (<see cref="Window.OffBattlefield"/>),
        /// by their position among <see cref="OffBattlefieldAbilities"/>.</summary>
        public List<Activation> OffBattlefieldActivations { get; } = new();
    }

    /// <summary>One activated ability of the subject, activated through the
    /// remote seat (<see cref="ActivateAbilityCommand"/>).</summary>
    public sealed class Activation
    {
        public required IActivatedAbility Ability { get; init; }
        /// <summary>Listed in a priority prompt's activatable abilities.</summary>
        public bool Offered { get; set; }
        /// <summary>The activation was sent.</summary>
        public bool Submitted { get; set; }
        /// <summary>Alice tapped lands for its mana cost first (CR 605.3a), as a
        /// client does: the seat is offered an ability with a mana cost only
        /// when the mana is in the pool.</summary>
        public bool ManaFloated { get; set; }
        /// <summary>The command was rejected; the message.</summary>
        public string? Rejected { get; set; }
        /// <summary>An <see cref="AbilityActivatedEvent"/> for it: costs paid, on the stack (CR 602.2).</summary>
        public bool ReachedStack { get; set; }
        /// <summary>It left the stack (and anything it put above itself resolved).</summary>
        public bool LeftStack { get; set; }
        /// <summary>What differed between "activated" and "resolved", by fingerprint key.</summary>
        public List<string> Changes { get; } = new();
        /// <summary>Harness problems while it was being activated or resolved.</summary>
        public List<string> Problems { get; } = new();
        /// <summary>When it never went on the stack: what differed between
        /// sending it and the next empty-stack prompt (its costs included).</summary>
        public List<string> ChangesWithoutStack { get; } = new();
        internal Dictionary<string, string>? Before { get; set; }
        internal Dictionary<string, string>? Sent { get; set; }
    }

    private static readonly EmbeddedCardRepository Repo = new();

    // Contained faults and handler exceptions are process-wide events; each
    // probe game marks its async flow so they are attributed to it.
    private static readonly AsyncLocal<Observation?> Current = new();
    private static int _subscribed;

    private static void EnsureSubscribed()
    {
        if (Interlocked.Exchange(ref _subscribed, 1) == 1) return;
        GameFacade.ContainedFaultReported += (ex, ctx) =>
        {
            if (Current.Value is { } o) lock (o.Faults) o.Faults.Add($"contained fault {Unwrap(ex).GetType().Name} ({Short(ctx)})");
        };
    }

    /// <summary>Routes event-handler exceptions of probe games to their
    /// observation (instead of the Debug fail-fast); others go to the hook
    /// that was there before. Dispose to restore.</summary>
    public static IDisposable CaptureHandlerFaults()
    {
        var previous = GameFacade.OnEventHandlerError;
        GameFacade.OnEventHandlerError = (ex, e) =>
        {
            if (Current.Value is { } o) { lock (o.Faults) o.Faults.Add($"event handler threw {Unwrap(ex).GetType().Name} on {e.GetType().Name}"); return; }
            previous?.Invoke(ex, e);
        };
        return new Restore(() => GameFacade.OnEventHandlerError = previous);
    }

    private sealed class Restore(Action a) : IDisposable { public void Dispose() => a(); }

    private static Exception Unwrap(Exception ex)
    {
        while (ex is AggregateException { InnerException: { } i }) ex = i;
        while (ex is TargetInvocationException { InnerException: { } j }) ex = j;
        return ex;
    }

    private static string Short(string s)
    {
        var colon = s.IndexOf(':');
        return colon > 0 ? s[..colon] : s;
    }

    private static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)
        ?? throw new InvalidOperationException($"not in the card data: {name}"));

    private static readonly string[] Basics = { "Plains", "Island", "Swamp", "Mountain", "Forest" };
    private static readonly string[] LibraryCards =
        { "Plains", "Island", "Swamp", "Mountain", "Forest", "Grizzly Bears", "Craw Wurm", "Mind Stone", "Lightning Bolt", "Memnite", "Ornithopter", "Giant Growth" };

    private sealed record SeatSetup(string[] Hand, string[] Battlefield, string[] Graveyard, string[] Library, string[] Sideboard);

    private static readonly SeatSetup AliceSetup = new(
        Hand: new[] { "Lightning Bolt", "Opt", "Duress", "Giant Growth", "Raise the Alarm", "Island" },
        Battlefield: Basics.Concat(Basics).Concat(Basics).Concat(Basics).Concat(new[] { "Wastes", "Wastes", "Grizzly Bears", "Memnite" }).ToArray(),
        Graveyard: new[] { "Craw Wurm", "Grizzly Bears", "Lightning Bolt", "Mountain", "Mind Stone" },
        Library: LibraryCards.Concat(LibraryCards).ToArray(),
        Sideboard: new[] { "Lightning Bolt", "Grizzly Bears" });

    private static readonly SeatSetup BobSetup = new(
        Hand: new[] { "Mind Stone", "Ambush Viper", "Lightning Bolt", "Grizzly Bears", "Mountain" },
        Battlefield: new[] { "Grizzly Bears", "Centaur Courser", "Ornithopter", "Bonesplitter", "Glorious Anthem", "Island", "Island", "Forest", "Forest", "Mountain" },
        Graveyard: new[] { "Craw Wurm", "Lightning Bolt", "Island" },
        Library: LibraryCards.Concat(LibraryCards).ToArray(),
        Sideboard: Array.Empty<string>());

    /// <summary>The spells Bob casts, in order, in <see cref="Window.InResponse"/>:
    /// a noncreature artifact (sorcery speed, so first), a creature with flash
    /// and an instant. They use all his mana, so he cannot pay for a
    /// "counter it unless its controller pays" spell.</summary>
    private static readonly string[] BobResponsePile = { "Mind Stone", "Ambush Viper", "Lightning Bolt" };

    public static async Task<Observation> RunAsync(string cardName, Window window, int seed = 1, int offBattlefieldAbility = 0)
    {
        EnsureSubscribed();
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var subjectShell = Shell(cardName);

        List<ICard> Deck(SeatSetup s, ICard? subject) =>
            Enumerable.Range(0, 12).Select(_ => Shell("Wastes"))
                .Concat(s.Hand.Concat(s.Battlefield).Concat(s.Graveyard).Concat(s.Library).Select(Shell))
                .Concat(subject is null ? Array.Empty<ICard>() : new[] { subject })
                .ToList();

        var facade = GameFacade.Create("Alice", "Bob", Deck(AliceSetup, subjectShell), Deck(BobSetup, null), cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;

        // The live card: the last card of Alice's library is the subject's.
        var subject = alice.Zones.Library.GetCards().Last();
        alice.Zones.Library.RemoveCard(subject);
        alice.Zones.Hand.AddCard(subject);
        subject.SetZone(ZoneType.Hand);

        Place(facade, alice, AliceSetup);
        Place(facade, bob, BobSetup);

        // CR 113.6 — an ability that works from the graveyard is tried there.
        IActivatedAbility? offAbility = null;
        if (window == Window.OffBattlefield)
        {
            offAbility = OffBattlefieldAbilities(subject.Abilities)[offBattlefieldAbility];
            if (ActivationZone.Of(offAbility) == ZoneType.Graveyard)
            {
                alice.Zones.Hand.RemoveCard(subject);
                alice.Zones.Graveyard.AddCard(subject);
                subject.SetZone(ZoneType.Graveyard);
            }
        }

        var o = new Observation { Subject = subject, Window = window, Facade = facade };
        Current.Value = o;
        try
        {
            await PlayAsync(facade, o, window, seed, offAbility);
        }
        finally
        {
            Current.Value = null;
        }
        return o;
    }

    private static void Place(GameFacade facade, Player p, SeatSetup s)
    {
        ICard Take(string name)
        {
            var built = p.Zones.Library.GetCards().First(c => c.Name == name);
            p.Zones.Library.RemoveCard(built);
            return built;
        }
        foreach (var name in s.Hand) StartingPosition.Put(facade, p, Take(name), ZoneType.Hand);
        foreach (var name in s.Graveyard) StartingPosition.Put(facade, p, Take(name), ZoneType.Graveyard);
        foreach (var name in s.Battlefield) StartingPosition.Put(facade, p, Take(name), ZoneType.Battlefield);
        if (s.Sideboard.Length > 0)
            facade.PopulateSideboard(p, s.Sideboard.Select(Shell).ToList());
    }

    private static async Task PlayAsync(GameFacade f, Observation o, Window window, int seed, IActivatedAbility? offAbility)
    {
        var subject = o.Subject;
        var isLand = subject.HasType(CardType.Land);
        var gate = new object();
        Dictionary<string, string>? before = null;
        Dictionary<string, string>? precast = null;
        var gameOver = false;
        var stackAtCast = 0;
        var bobCast = new HashSet<string>();
        var done = false;

        f.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (!ReferenceEquals(e.Spell.Card, subject)) return;
            lock (gate)
            {
                if (o.ReachedStack) return;
                o.ReachedStack = true;
                // CR 601.2i — the spell is cast once its costs are paid: the
                // "before" picture is taken here, so mana spent and the card
                // moving are not counted as the spell's effect.
                before = Fingerprint.Take(f, subject);
                stackAtCast = f.LiveStack.Count;
            }
        });

        // ---- activated abilities (CR 602) -------------------------------
        // Once the permanent is on Alice's battlefield and the cast is judged,
        // each non-mana activated ability it has (CR 605: mana abilities are
        // judged as present by shape) is activated once, in order, whenever it
        // is offered at one of Alice's priority prompts with an empty stack.
        Activation? activating = null;
        var activationTasks = new List<Task>();
        var activationsListed = false;
        var floating = new Queue<(Guid Land, string Colour)>();

        f.EventBus.Subscribe<AbilityActivatedEvent>(e =>
        {
            if (!ReferenceEquals(e.Ability.Source, subject)) return;
            lock (gate)
            {
                if (activating is not { ReachedStack: false } a) return;
                a.ReachedStack = true;
                // CR 602.2h — costs are paid by now: "before" is taken here so
                // a tap, a sacrifice or mana spent is not counted as the effect.
                a.Before = Fingerprint.Take(f, subject, includeSubject: true);
            }
        });

        void Problem(string s)
        {
            lock (gate)
            {
                var into = activating?.Problems ?? o.Problems;
                lock (into) into.Add(s);
            }
        }

        // Called under the gate at Alice's priority after the cast was judged.
        GameCommand? Activate(LegalActionsDto legal)
        {
            if (f.LiveStack.Count > 0) return null; // it, or what it caused, is still resolving
            if (activating is { } cur) Settle(cur);
            // A cost or effect can take it off the battlefield (Mishra's Bauble).
            if (!done || !o.OnBattlefield || subject is not Permanent perm || !f.Alice.Zones.Battlefield.GetCards().Contains(subject))
                return null;
            if (!activationsListed)
            {
                activationsListed = true;
                foreach (var a in perm.EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility && !ActivationZone.IsOffBattlefield(a)))
                    o.Activations.Add(new Activation { Ability = a });
                // CR 302.6 — the probe treats the permanent as under Alice's
                // control since her turn began, as it does the permanents it
                // places, so {T} abilities of a creature can be activated.
                if (o.Activations.Count > 0) perm.HasSummoningSickness = false;
            }
            foreach (var a in o.Activations)
            {
                if (a.Submitted) continue;
                if (!legal.ActivatableAbilities.Any(r => r.Kind == "Activated" && r.PermanentInstanceId == subject.InstanceId && r.AbilityId == a.Ability.Id)) continue;
                a.Offered = a.Submitted = true;
                a.Sent = Fingerprint.Take(f, subject, includeSubject: true);
                activating = a;
                return new ActivateAbilityCommand(subject.InstanceId, a.Ability.Id);
            }
            // None is offered: float the mana of the first one with a mana cost,
            // one land per prompt (the seat keeps priority, CR 605.3a).
            if (floating.Count == 0
                && o.Activations.FirstOrDefault(a => !a.Submitted && !a.ManaFloated && ManaOf(a.Ability) is not null) is { } next)
            {
                next.ManaFloated = true;
                foreach (var s in FloatFor(f.Alice, ManaOf(next.Ability)!, subject)) floating.Enqueue(s);
            }
            if (floating.TryDequeue(out var tap)) return new ActivateManaAbilityCommand(tap.Land, tap.Colour);
            return null;
        }

        // Called under the gate at Alice's priority in the OffBattlefield
        // window: the card stays in her hand (or graveyard) and the one
        // ability is activated from there once it is offered, after its
        // mana is floated as for an ability of a permanent.
        GameCommand? ActivateOff(LegalActionsDto legal)
        {
            if (f.LiveStack.Count > 0) return null;
            if (activating is { } cur) { Settle(cur); return null; }
            if (offAbility is null || f.ActivePlayerId != f.Alice.Id || !IsMain(f)) return null;
            if (o.OffBattlefieldActivations.Count == 0) o.OffBattlefieldActivations.Add(new Activation { Ability = offAbility });
            var a = o.OffBattlefieldActivations[0];
            if (a.Submitted) return null;
            if (legal.ActivatableAbilities.Any(r => r.Kind == "Activated" && r.PermanentInstanceId == subject.InstanceId && r.AbilityId == offAbility.Id))
            {
                a.Offered = a.Submitted = true;
                a.Sent = Fingerprint.Take(f, subject, includeSubject: true);
                activating = a;
                return new ActivateAbilityCommand(subject.InstanceId, offAbility.Id);
            }
            if (floating.Count == 0 && !a.ManaFloated && ManaOf(offAbility) is { } mana)
            {
                a.ManaFloated = true;
                foreach (var s in FloatFor(f.Alice, mana, subject)) floating.Enqueue(s);
            }
            return floating.TryDequeue(out var tap) ? new ActivateManaAbilityCommand(tap.Land, tap.Colour) : null;
        }

        void Settle(Activation a)
        {
            if (a.ReachedStack && a.Before is not null && !a.LeftStack)
            {
                a.LeftStack = true;
                a.Changes.AddRange(Fingerprint.Diff(a.Before, Fingerprint.Take(f, subject, includeSubject: true)));
            }
            else if (!a.ReachedStack && a.Sent is not null && a.ChangesWithoutStack.Count == 0)
                a.ChangesWithoutStack.AddRange(Fingerprint.Diff(a.Sent, Fingerprint.Take(f, subject, includeSubject: true)));
            if (ReferenceEquals(activating, a)) activating = null;
        }

        void Finish()
        {
            lock (gate)
            {
                if (done) return;
                if (isLand)
                {
                    if (!o.Submitted || subject.Zone == ZoneType.Hand && !gameOver) return;
                    if (precast is not null) o.Changes.AddRange(Fingerprint.Diff(precast, Fingerprint.Take(f, subject)));
                }
                else if (!o.BeganOnBattlefield)
                {
                    if (!o.ReachedStack || subject.Zone == ZoneType.Stack) return;
                    if (f.LiveStack.Count >= stackAtCast) return; // its own triggers are still resolving
                    o.LeftStack = true;
                    var after = Fingerprint.Take(f, subject);
                    o.Changes.AddRange(Fingerprint.Diff(before!, after));
                    // What casting it cost besides mana (CR 601.2h): the
                    // difference between the moment it was sent and the
                    // moment it became cast.
                    if (precast is not null)
                        o.CostChanges.AddRange(Fingerprint.Diff(precast, before!).Where(k => !k.EndsWith(" mana pool", StringComparison.Ordinal)));
                }
                o.OnBattlefield = subject.Zone == ZoneType.Battlefield && f.Alice.Zones.Battlefield.GetCards().Contains(subject);
                if (o.OnBattlefield && subject is Permanent pm) o.EnteredTapped = pm.IsTapped;
                if (o.OnBattlefield && subject is Creature live)
                {
                    // CR 613 — the characteristics as the game sees them now.
                    var cc = f.ContinuousEffects.Compute(live);
                    o.Live = (cc.Power, cc.Toughness, f.ContinuousEffects.EffectiveKeywords(live).ToHashSet(StringComparer.OrdinalIgnoreCase));
                }
                done = true;
            }
        }

        using var sub = f.SubscribePrompts(p =>
        {
            try { Answer(p); }
            catch (Exception ex) { Problem($"harness threw on {string.Join("/", p.ExpectedKinds)}: {ex.GetType().Name}"); }
        });

        void Answer(PromptDto p)
        {
            var isAlice = p.PlayerId == f.Alice.Id;
            var me = isAlice ? f.Alice : f.Bob;
            var them = isAlice ? f.Bob : f.Alice;
            bool Expects(string kind) => p.ExpectedKinds.Contains(kind);
            lock (o.Prompts) o.Prompts.Add($"{(isAlice ? "A" : "B")}:{p.ExpectedKinds.FirstOrDefault()} {p.Label} cands={string.Join("+", (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.Name))}/{p.PlayerCandidates?.Count}/{string.Join("+", (p.StackCandidates ?? Array.Empty<StackCandidateDto>()).Select(c => c.CardName))} stack={f.LiveStack.Count} subj={subject.Zone} phase={f.CurrentPhase} castable={p.LegalActions?.CastableCardIds.Contains(subject.InstanceId)}");
            if (p.LegalActions?.CastOptions is { } opts)
                lock (o.CastOptionKinds)
                    foreach (var opt in opts.Where(x => x.CardInstanceId == subject.InstanceId)) o.CastOptionKinds.Add(opt.Kind);

            GameCommand? answer = null;
            if (Expects(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (Expects(nameof(PassPriorityCommand)))
            {
                Finish();
                answer = Priority(p, isAlice);
            }
            else if (Expects(nameof(ChooseTargetsCommand)))
            {
                // The top spell of the stack (the last one cast); a player:
                // the opponent; a card: one of the kind the label names, on
                // the side the label names ("you control", "your"), else
                // the opponent's, cheapest first (a "mana value N or less"
                // limit is then met).
                var label = p.Label ?? "";
                var mine = System.Text.RegularExpressions.Regex.IsMatch(label, @"\byou control\b|\byour\b|\byou own\b");
                Guid? pick = p.StackCandidates is { Count: > 0 } s ? StackPick(s, subject).Id
                    : p.PlayerCandidates is { Count: > 0 } pl ? (pl.FirstOrDefault(c => c.Id == (mine ? me.Id : them.Id)) ?? pl[0]).Id
                    : p.Candidates is { Count: > 0 } cs
                        ? cs.OrderBy(c => NamedKind(label, c) ? 0 : 1)
                            .ThenBy(c => Controller(f, c.InstanceId) == (mine ? me.Id : them.Id) ? 0 : 1)
                            .ThenBy(c => ManaValue(c.ManaCost)).First().InstanceId
                        : null;
                answer = pick is { } id ? new ChooseTargetsCommand(new[] { id }) : new ChooseTargetsCommand(Array.Empty<Guid>());
            }
            else if (Expects(nameof(ChooseManaCommand)))
                answer = new ChooseManaCommand(p.ManaPayment is { AutoPayAvailable: false } mp
                    ? ManualSources(me, mp.RemainingCost)
                    : Array.Empty<Guid>()); // auto-pay
            else if (Expects(nameof(ChooseXCommand)))
            {
                var x = Math.Clamp(2, p.MinX ?? 0, p.MaxX ?? 2);
                answer = new ChooseXCommand(x);
            }
            else if (Expects(nameof(ChooseModeCommand)))
                answer = new ChooseModeCommand(p.ModeOptions?.FirstOrDefault(m => m.IsChoosable)?.Index ?? 0);
            else if (Expects(nameof(ChooseYesNoCommand)))
            {
                if (p.YesNoView is { } yn) lock (o.Questions) o.Questions.Add(yn.Question);
                answer = new ChooseYesNoCommand(true);
            }
            else if (Expects(nameof(ChoiceCommand)))
            {
                var view = p.ChoiceView!;
                if (view.Kind == "YesNo") answer = new ChoiceCommand(view.Kind, Array.Empty<Guid>(), YesNo: true);
                else
                {
                    var pool = p.ChoiceOptions is { Count: > 0 } co ? co.Select(c => c.Id).ToList()
                        : (p.Candidates ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList();
                    var n = Math.Min(view.Max, Math.Max(view.Min, 1));
                    answer = new ChoiceCommand(view.Kind, pool.Take(n).ToList());
                }
            }
            else if (Expects(nameof(ChooseLibraryPickCommand)))
            {
                var pool = p.Candidates ?? p.LibraryView ?? Array.Empty<CardSnapshotDto>();
                answer = new ChooseLibraryPickCommand(pool.FirstOrDefault()?.InstanceId);
            }
            else if (Expects(nameof(ChooseFromRevealedCommand)))
                answer = new ChooseFromRevealedCommand(p.RevealView?.EligibleInstanceIds.FirstOrDefault() is { } rid && rid != Guid.Empty ? rid : null);
            else if (Expects(nameof(ChooseScryCommand)))
                answer = new ChooseScryCommand(Array.Empty<Guid>(), (p.ScryView ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList());
            else if (Expects(nameof(ChooseSurveilCommand)))
                answer = new ChooseSurveilCommand(Array.Empty<Guid>(), (p.SurveilView ?? Array.Empty<CardSnapshotDto>()).Select(c => c.InstanceId).ToList());
            else if (Expects(nameof(ChooseCardsToBottomCommand)))
                answer = new ChooseCardsToBottomCommand(me.Zones.Hand.GetCards().Where(c => !ReferenceEquals(c, subject))
                    .Take(p.BottomCount ?? 0).Select(c => c.InstanceId).ToList());
            else if (Expects(nameof(ChooseCardNameCommand)))
                // #3983 — a name the seat has seen, else any card.
                answer = new ChooseCardNameCommand(p.CardNameView?.Suggested.FirstOrDefault() ?? "Lightning Bolt");
            else if (Expects(nameof(ChooseDamageDivisionCommand)))
            {
                var view = p.DamageDivisionView!;
                var targets = view.Targets;
                var alloc = targets.Select((t, i) => new DamageDivisionAllocationDto(t.TargetId,
                    view.Combat ? t.SuggestedAmount ?? 0 : i == 0 ? view.TotalDamage - (targets.Count - 1) : 1)).ToList();
                answer = new ChooseDamageDivisionCommand(alloc);
            }
            else if (Expects(nameof(OrderTriggersCommand)))
                answer = new OrderTriggersCommand(p.TriggerOptions!.Select(t => t.TriggerId).ToList());
            else if (Expects(nameof(DeclareAttackersCommand))) answer = new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>());
            else if (Expects(nameof(DeclareBlockersCommand))) answer = new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>());
            else Problem("a prompt the harness cannot answer: " + string.Join("/", p.ExpectedKinds));

            if (answer is null) return;
            var sent = answer with { PlayerId = p.PlayerId };
            Activation? activation;
            lock (gate) activation = sent is ActivateAbilityCommand ? activating : null;
            var task = f.SubmitAsync(sent);
            var isSubjectCommand = sent is CastSpellCommand cs0 && cs0.CardInstanceId == subject.InstanceId
                || sent is PlayLandCommand pl0 && pl0.LandInstanceId == subject.InstanceId;
            if (activation is not null)
            {
                lock (activationTasks) activationTasks.Add(task.ContinueWith(_ => { }));
                // A refused activation leaves the priority prompt open: pass it.
                if (task.IsFaulted)
                {
                    lock (gate)
                    {
                        activation.Rejected = Unwrap(task.Exception!).Message;
                        if (ReferenceEquals(activating, activation)) activating = null;
                    }
                    _ = f.SubmitAsync(new PassPriorityCommand { PlayerId = p.PlayerId }).ContinueWith(_ => { });
                    return;
                }
            }
            if (sent is ActivateManaAbilityCommand && task.IsFaulted)
            {
                // A refused mana activation also leaves the prompt open.
                Activation? floatedFor;
                lock (gate)
                {
                    floating.Clear();
                    floatedFor = o.Activations.Concat(o.OffBattlefieldActivations).LastOrDefault(a => a.ManaFloated);
                }
                if (floatedFor is not null) lock (floatedFor.Problems) floatedFor.Problems.Add("tapping a land for its mana was rejected");
                _ = f.SubmitAsync(new PassPriorityCommand { PlayerId = p.PlayerId }).ContinueWith(_ => { });
                return;
            }
            _ = task.ContinueWith(r =>
            {
                var msg = Unwrap(r.Exception!).Message;
                if (isSubjectCommand) lock (gate) o.Rejected = msg;
                else if (activation is not null) lock (gate) activation.Rejected = msg;
                else Problem($"{sent.GetType().Name} rejected");
            }, TaskContinuationOptions.OnlyOnFaulted);
            if (isSubjectCommand && isLand)
            {
                _ = task.ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnRanToCompletion);
            }
        }

        GameCommand Priority(PromptDto p, bool isAlice)
        {
            var legal = p.LegalActions;
            if (!isAlice)
            {
                // Bob builds the response pile in his own main phase.
                if (window == Window.InResponse && f.ActivePlayerId == f.Bob.Id && IsMain(f) && legal is not null)
                {
                    foreach (var name in BobResponsePile)
                    {
                        if (bobCast.Contains(name)) continue;
                        var card = f.Bob.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == name);
                        if (card is null || !legal.CastableCardIds.Contains(card.InstanceId)) continue;
                        bobCast.Add(name);
                        return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
                    }
                }
                return new PassPriorityCommand();
            }
            lock (gate)
            {
                // A card that began the game on the battlefield (CR 103.6,
                // Leyline of the Void) is already where it is used.
                if (!o.Submitted && !isLand && subject.Zone == ZoneType.Battlefield && subject is Permanent)
                {
                    o.Offered = o.Submitted = o.BeganOnBattlefield = true;
                }
            }
            if (window == Window.OffBattlefield)
                lock (gate) return legal is null ? new PassPriorityCommand() : ActivateOff(legal) ?? new PassPriorityCommand();
            lock (gate)
            {
                if (o.Submitted && legal is not null) return Activate(legal) ?? new PassPriorityCommand();
                if (o.Submitted || legal is null) return new PassPriorityCommand();
                var inWindow = window == Window.OwnMainPhase
                    ? f.ActivePlayerId == f.Alice.Id && IsMain(f) && f.LiveStack.Count == 0
                    : f.ActivePlayerId == f.Bob.Id && f.LiveStack.Count > 0;
                if (!inWindow) return new PassPriorityCommand();
                if (isLand)
                {
                    if (!legal.PlayableLandIds.Contains(subject.InstanceId)) return new PassPriorityCommand();
                    o.Offered = true;
                    o.Submitted = true;
                    precast = Fingerprint.Take(f, subject);
                    return new PlayLandCommand(subject.InstanceId);
                }
                if (!legal.CastableCardIds.Contains(subject.InstanceId)) return new PassPriorityCommand();
                o.Offered = true;
                o.Submitted = true;
                precast = Fingerprint.Take(f, subject);
                // CR 107.3 — the caster announces X; the client sends it with the cast.
                int? x = (subject.ManaCost ?? "").Contains("{X}") ? 2 : null;
                // A card whose normal cast is not offered (no mana cost, CR
                // 118.6) uses the first way that is (suspend, CR 702.62a).
                var mine = legal.CastOptions?.Where(c => c.CardInstanceId == subject.InstanceId).ToList();
                var optionId = mine is { Count: > 0 } && mine.All(c => c.Kind != "Normal") ? mine[0].Id : null;
                return new CastSpellCommand(subject.InstanceId, Array.Empty<Guid>(), x, null, optionId);
            }
        }

        await f.StartFullGameAsync(firstPlayerSlot: window == Window.InResponse ? 1 : 0, maxTurns: 1, rng: new GameRandom(seed), logicalClock: StartingPosition.ClockFor(f));
        var game = f.FullGameTask!;
        if (await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(20))) != game)
        {
            lock (o.Problems) o.Problems.Add("the game did not finish in 20 seconds");
            return;
        }
        try { await game; }
        catch (Exception ex) { lock (o.Faults) o.Faults.Add($"game faulted {Unwrap(ex).GetType().Name}"); }
        lock (gate) gameOver = true;
        if (isLand || o.BeganOnBattlefield) Finish();
        else
        {
            lock (gate)
            {
                // The game ended: whatever state it is in is "after".
                if (!done && o.ReachedStack && before is not null)
                {
                    stackAtCast = int.MaxValue;
                }
            }
            Finish();
        }
        lock (gate)
            if (activating is { } last) Settle(last);
        Task[] pending;
        lock (activationTasks) pending = activationTasks.ToArray();
        await Task.WhenAny(Task.WhenAll(pending), Task.Delay(TimeSpan.FromSeconds(5)));
    }

    /// <summary>The mana part of an ability's cost (CR 602.2b), if it has one.</summary>
    private static Majik.Core.ValueObjects.ManaCost? ManaOf(IActivatedAbility a)
    {
        var mana = a.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Select(c => c.Cost).FirstOrDefault();
        return mana is { Generic: 0, White: 0, Blue: 0, Black: 0, Red: 0, Green: 0, Colorless: 0, HasX: false } ? null : mana;
    }

    /// <summary>Untapped lands of Alice (not the subject) to tap for the cost:
    /// one per coloured or colourless pip, then any for the generic part, and
    /// two more for an X (the probe answers X = 2).</summary>
    private static IEnumerable<(Guid Land, string Colour)> FloatFor(Player alice, Majik.Core.ValueObjects.ManaCost cost, ICard subject)
    {
        var lands = alice.Zones.Battlefield.GetCards().OfType<Land>().Where(l => !l.IsTapped && !ReferenceEquals(l, subject)).ToList();
        var chosen = new List<(Guid, string)>();
        void Pick(char colour)
        {
            var l = lands.FirstOrDefault(x => colour == '*' || Produces(x, colour));
            if (l is null) return;
            lands.Remove(l);
            chosen.Add((l.InstanceId, ColourOf(l)));
        }
        foreach (var (n, c) in new[] { (cost.Colorless, 'C'), (cost.White, 'W'), (cost.Blue, 'U'), (cost.Black, 'B'), (cost.Red, 'R'), (cost.Green, 'G') })
            for (var i = 0; i < n; i++) Pick(c);
        for (var i = 0; i < cost.Generic - cost.Colorless + (cost.HasX ? 2 : 0); i++) Pick('*');
        return chosen;
    }

    private static string ColourOf(Land l) =>
        new[] { 'W', 'U', 'B', 'R', 'G' }.FirstOrDefault(c => Produces(l, c)) is var c and not '\0' ? c.ToString() : "C";

    /// <summary>The mana value of a brace cost ("{2}{W}" is 3; hybrid counts 1).</summary>
    private static int ManaValue(string cost)
    {
        var mv = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(cost ?? "", @"\{([^}]+)\}"))
            mv += int.TryParse(m.Groups[1].Value, out var n) ? n : m.Groups[1].Value == "X" ? 0 : 1;
        return mv;
    }

    /// <summary>
    /// When auto-pay cannot pay (the prompt says so), choose lands by hand
    /// as a player would: one land per coloured or hybrid symbol of the
    /// remaining cost, then any lands for the generic part (CR 601.2g-h).
    /// </summary>
    private static IReadOnlyList<Guid> ManualSources(Player me, string remaining)
    {
        var lands = me.Zones.Battlefield.GetCards().OfType<Land>().Where(l => !l.IsTapped).ToList();
        var chosen = new List<Land>();
        Land? Pick(Func<Land, bool> ok)
        {
            var l = lands.FirstOrDefault(x => !chosen.Contains(x) && ok(x));
            if (l is not null) chosen.Add(l);
            return l;
        }
        var symbols = System.Text.RegularExpressions.Regex.Matches(remaining ?? "", @"\{([^}]+)\}").Select(m => m.Groups[1].Value).ToList();
        var generic = 0;
        foreach (var s in symbols)
        {
            if (int.TryParse(s, out var n)) { generic += n; continue; }
            var colours = s.Split('/').Where(c => c.Length == 1 && "WUBRGC".Contains(c[0])).ToList();
            if (colours.Count == 0) { generic++; continue; }
            if (colours.Select(c => Pick(l => Produces(l, c[0]))).FirstOrDefault(x => x is not null) is null) generic++;
        }
        for (var i = 0; i < generic; i++) Pick(_ => true);
        return chosen.Select(l => l.InstanceId).ToList();
    }

    private static bool Produces(Land l, char colour) => colour switch
    {
        'W' => l.HasSubtype(CardSubtype.Plains),
        'U' => l.HasSubtype(CardSubtype.Island),
        'B' => l.HasSubtype(CardSubtype.Swamp),
        'R' => l.HasSubtype(CardSubtype.Mountain),
        'G' => l.HasSubtype(CardSubtype.Forest),
        _ => l.Name == "Wastes",
    };

    /// <summary>The spell to target on the stack: the kind the subject's
    /// oracle text names ("creature spell", "noncreature spell", "artifact
    /// spell"), else the top of the stack. Bob's pile is a known artifact,
    /// creature and instant.</summary>
    private static StackCandidateDto StackPick(IReadOnlyList<StackCandidateDto> s, ICard subject)
    {
        var oracle = Repo.GetByName(subject.Name)?.OracleText ?? "";
        string? want = null;
        if (System.Text.RegularExpressions.Regex.IsMatch(oracle, @"\bcreature spell", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            && !oracle.Contains("noncreature spell", StringComparison.OrdinalIgnoreCase)) want = "Ambush Viper";
        else if (System.Text.RegularExpressions.Regex.IsMatch(oracle, @"\bartifact (or enchantment )?spell|\bcolorless spell", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) want = "Mind Stone";
        return s.LastOrDefault(c => c.CardName == want) ?? s[^1];
    }

    private static readonly (string Word, string Type)[] KindWords =
    {
        ("creature", "Creature"), ("artifact", "Artifact"), ("enchantment", "Enchantment"), ("land", "Land"),
        ("planeswalker", "Planeswalker"), ("instant", "Instant"), ("sorcery", "Sorcery"),
    };

    /// <summary>The candidate is of a card type the prompt's label names.</summary>
    private static bool NamedKind(string label, CardSnapshotDto c)
    {
        var named = KindWords.Where(k => System.Text.RegularExpressions.Regex.IsMatch(label, $@"\b{k.Word}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            && !System.Text.RegularExpressions.Regex.IsMatch(label, $@"\bnon{k.Word}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        return named.Count == 0 || named.Any(k => c.Types.Contains(k.Type));
    }

    private static bool IsMain(GameFacade f) =>
        f.CurrentPhase is Majik.Core.StateMachine.StepStateType.PreCombatMain or Majik.Core.StateMachine.StepStateType.PostCombatMain;

    private static Guid? Controller(GameFacade f, Guid instanceId)
    {
        foreach (var p in new[] { f.Alice, f.Bob })
            foreach (var z in new[] { ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Hand, ZoneType.Exile })
                if (p.Zones.GetZone(z).GetCards().FirstOrDefault(c => c.InstanceId == instanceId) is { } c)
                    return (c.Controller ?? c.Owner ?? p).Id;
        return null;
    }
}

/// <summary>
/// The parts of a game a resolving spell can change, as text keyed by what
/// they are. Leaves out the spell itself (it moves zones) and the tapped
/// state of lands (they paid for it).
/// </summary>
public static class Fingerprint
{
    private static readonly ZoneType[] Zones =
        { ZoneType.Hand, ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Sideboard, ZoneType.Command };

    private static readonly CounterType[] CounterTypes = typeof(CounterType)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(fi => fi.FieldType == typeof(CounterType)).Select(fi => (CounterType)fi.GetValue(null)!).ToArray();

    /// <param name="includeSubject">Keep the subject's own zone place and
    /// permanent state (an activated ability can change its own source:
    /// "becomes a creature", "+1/+1 counter on this"). Its spells and
    /// abilities on the stack are left out either way.</param>
    public static Dictionary<string, string> Take(GameFacade f, ICard subject, bool includeSubject = false)
    {
        var fp = new Dictionary<string, string>(StringComparer.Ordinal);
        var exclude = includeSubject ? null : subject;
        foreach (var p in new[] { f.Alice, f.Bob })
        {
            var who = p.Name;
            fp[$"{who} life"] = p.LifeTotal.ToString();
            fp[$"{who} lost"] = p.HasLost.ToString();
            fp[$"{who} mana pool"] = p.ManaPool.ToString() ?? "";
            foreach (var t in CounterTypes)
            {
                var n = p.GetCounters(t);
                if (n != 0) fp[$"{who} {t.Name} counters"] = n.ToString();
            }
            foreach (var z in Zones)
            {
                IReadOnlyList<ICard> cards;
                try { cards = p.Zones.GetZone(z).GetCards().ToList(); } catch (KeyNotFoundException) { continue; }
                fp[$"{who} {z}"] = string.Join(",", cards.Where(c => !ReferenceEquals(c, exclude)).Select(c => c.InstanceId.ToString("N")[..8]));
                foreach (var c in cards.Where(c => !ReferenceEquals(c, exclude)).OfType<Card>())
                    if (RuntimeGrants(c) is { Length: > 0 } g) fp[$"{who} {z} grants {c.Name}#{c.InstanceId.ToString("N")[..6]}"] = g;
                if (z != ZoneType.Battlefield) continue;
                foreach (var c in cards.Where(c => !ReferenceEquals(c, exclude)).OfType<Permanent>())
                    fp[$"{who} permanent {c.Name}#{c.InstanceId.ToString("N")[..6]}"] = Describe(f, c);
            }
        }
        fp["stack"] = string.Join(",", f.LiveStack.GetAll().Where(s => !ReferenceEquals(SourceCard(s), subject)).Select(s => s.GetType().Name));
        foreach (var (k, v) in Registries.Counts(f)) fp["engine " + k] = v.ToString();
        return fp;
    }

    private static object? SourceCard(object stackObject) => stackObject switch
    {
        Majik.Core.Spells.ISpell s => s.Card,
        IActivatedAbility a => a.Source,
        _ => null,
    };

    private static string Describe(GameFacade f, Permanent c)
    {
        var parts = new List<string>();
        // Alice's lands pay for her spells; Bob's only tap when he pays for something.
        if (!c.HasType(CardType.Land) || ReferenceEquals(c.Controller, f.Bob)) parts.Add(c.IsTapped ? "tapped" : "untapped");
        parts.Add("ctl " + (c.Controller?.Name ?? "-"));
        // CR 400.7: a permanent that left and came back (a flicker) is a new object.
        parts.Add("zc " + c.ZoneChangeCount);
        foreach (var (t, n) in c.Counters.All.OrderBy(x => x.Key.Name, StringComparer.Ordinal))
            if (n != 0) parts.Add($"{t.Name}={n}");
        if (c is Creature cr)
        {
            parts.Add($"{cr.GetPower()}/{cr.GetToughness()} dmg {cr.Damage}");
            try { parts.Add("kw " + string.Join("+", f.ContinuousEffects.EffectiveKeywords(cr).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))); }
            catch (Exception) { /* keyword view not available for this creature */ }
        }
        if (c.AttachedTo is { } a) parts.Add("on " + a.InstanceId.ToString("N")[..6]);
        parts.Add("types " + string.Join("+", c.CardTypes));
        return string.Join(" ", parts);
    }

    private static readonly PropertyInfo[] Runtime = typeof(Card).GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.Name.StartsWith("Runtime", StringComparison.Ordinal) && p.GetIndexParameters().Length == 0).ToArray();

    /// <summary>Permissions and grants an effect can put on a card in any zone
    /// ("it gains flashback", "you may cast it from exile").</summary>
    private static string RuntimeGrants(Card c)
    {
        var parts = new List<string>();
        foreach (var p in Runtime)
        {
            object? v;
            try { v = p.GetValue(c); } catch (TargetInvocationException) { continue; }
            if (v is null || v is false || v is 0) continue;
            parts.Add($"{p.Name}={(v is Player pl ? pl.Name : v.ToString())}");
        }
        return string.Join(" ", parts);
    }

    public static IEnumerable<string> Diff(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        foreach (var k in before.Keys.Union(after.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            before.TryGetValue(k, out var b);
            after.TryGetValue(k, out var a);
            if (b != a) yield return k;
        }
    }
}

/// <summary>
/// Sizes of the engine's per-game registries (continuous effects, replacement
/// effects, triggered abilities, casting and other restrictions): a spell
/// that only sets up "this turn, …" changes one of these. Counters the act
/// of casting moves on its own (spells cast this turn) are left out.
/// </summary>
public static class Registries
{
    private static readonly string[] CastingCounters = { "SpellsCastThisTurn", "NonartifactSpellsCastThisTurn" };

    private static readonly Dictionary<string, object> _stores = new();

    private static readonly Lazy<IReadOnlyList<(string Name, PropertyInfo Current)>> Ambient = new(() =>
    {
        var list = new List<(string, PropertyInfo)>();
        foreach (var t in typeof(Card).Assembly.GetTypes())
        {
            var field = t.GetField("_ambient", BindingFlags.Static | BindingFlags.NonPublic);
            if (field?.FieldType is not { IsGenericType: true } ft || ft.GetGenericTypeDefinition().Name != "AmbientRegistryStore`1") continue;
            var store = field.GetValue(null);
            var current = ft.GetProperty("Current", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (store is null || current is null) continue;
            list.Add((t.Name, current));
            _stores[t.Name] = store;
        }
        return list;
    });

    public static IEnumerable<(string Key, int Count)> Counts(GameFacade f)
    {
        foreach (var (name, current) in Ambient.Value)
        {
            object? store;
            try { store = current.GetValue(_stores[name]); } catch (TargetInvocationException) { continue; }
            if (store is null) continue;
            foreach (var (field, count) in CollectionCounts(store))
                if (!CastingCounters.Contains(field)) yield return ($"{name}.{field}", count);
        }
        foreach (var (field, count) in CollectionCounts(f.ContinuousEffects).Where(x => !x.Field.Contains("cache", StringComparison.OrdinalIgnoreCase)))
            yield return ($"ContinuousEffects.{field}", count);
        foreach (var (field, count) in CollectionCounts(f.Replacements)) yield return ($"Replacements.{field}", count);
        foreach (var (field, count) in CollectionCounts(f.Triggers).Where(x => x.Field is "_abilities" or "_pending"))
            yield return ($"Triggers.{field}", count);
    }

    private static IEnumerable<(string Field, int Count)> CollectionCounts(object o)
    {
        foreach (var field in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (field.FieldType == typeof(string)) continue;
            if (field.GetValue(o) is ICollection c) yield return (field.Name, c.Count);
        }
    }
}
